using IdentityAccess.Application.Routing;
using IdentityAccess.Application.Storage;
using IdentityAccess.Domain;
using Npgsql;

namespace IdentityAccess.Infrastructure.PostgreSql.Directory
{
    /// <summary>Exact scoped assignments on the routed Identity database. No legacy writes or policy changes.</summary>
    internal sealed class PostgreSqlScopedGroupMembershipStore(IIdentityDatabaseConnectionFactory connectionFactory)
        : IScopedGroupMembershipStore
    {
        public async Task<IReadOnlyList<ScopedGroupRecord>> ListGroupsAsync(ResolvedDatabaseRoute route,
            TenantReference tenant, ApplicationKey application, int offset, int limit, CancellationToken cancellationToken)
        {
            RequireRoute(route, tenant, application);
            RequirePage(offset, limit);
            await using var connection = (NpgsqlConnection)await connectionFactory.OpenAsync(route, cancellationToken);
            await using var command = new NpgsqlCommand("""
                SELECT g.group_id,g.display_name,g.row_version
                FROM identity_access.user_groups g
                JOIN identity_access.tenants t ON (t.identity_scope_id,t.tenant_id)=(g.identity_scope_id,g.tenant_id)
                WHERE g.identity_scope_id=@scope AND g.tenant_id=@tenant_id AND g.application_key=@app
                  AND g.membership_scope_mode=2 AND g.status=1 AND t.status=1
                ORDER BY g.display_name,g.group_id OFFSET @offset LIMIT @limit;
                """, connection);
            BindBoundary(command, tenant, application);
            BindPage(command, offset, limit);
            var result = new List<ScopedGroupRecord>();
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
                result.Add(new(reader.GetGuid(0), reader.GetString(1), reader.GetInt64(2)));
            return result.AsReadOnly();
        }

        public async Task<bool> IsScopedModeAsync(ResolvedDatabaseRoute route, GroupReference group, CancellationToken cancellationToken)
        {
            RequireRoute(route, group.Tenant, group.Application);
            await using var connection = (NpgsqlConnection)await connectionFactory.OpenAsync(route, cancellationToken);
            await using var command = new NpgsqlCommand("""
                SELECT membership_scope_mode=2 FROM identity_access.user_groups
                WHERE identity_scope_id=@scope AND tenant_id=@tenant_id AND application_key=@app AND group_id=@group_id;
                """, connection);
            BindGroup(command, group);
            return await command.ExecuteScalarAsync(cancellationToken) is true;
        }

        public async Task<bool> EnableScopedModeAsync(ResolvedDatabaseRoute route, GroupReference group,
            long expectedVersion, CancellationToken cancellationToken)
        {
            RequireRoute(route, group.Tenant, group.Application);
            PostgreSqlDirectoryGuard.EnsureVersion(expectedVersion);
            await using var connection = (NpgsqlConnection)await connectionFactory.OpenAsync(route, cancellationToken);
            await using var command = new NpgsqlCommand("""
                UPDATE identity_access.user_groups g
                SET membership_scope_mode=2,row_version=row_version+1,updated_at=transaction_timestamp()
                WHERE g.identity_scope_id=@scope AND g.tenant_id=@tenant_id AND g.application_key=@app
                  AND g.group_id=@group_id AND g.status=1 AND NOT g.is_template
                  AND g.membership_scope_mode=1 AND g.row_version=@expected
                  AND EXISTS (SELECT 1 FROM identity_access.tenants t
                      WHERE t.identity_scope_id=g.identity_scope_id AND t.tenant_id=g.tenant_id AND t.status=1)
                  AND NOT EXISTS (SELECT 1 FROM identity_access.group_memberships gm
                      WHERE (gm.identity_scope_id,gm.tenant_id,gm.application_key,gm.group_id)=
                            (g.identity_scope_id,g.tenant_id,g.application_key,g.group_id));
                """, connection);
            BindGroup(command, group);
            command.Parameters.AddWithValue("expected", expectedVersion);
            try { return await command.ExecuteNonQueryAsync(cancellationToken) == 1; }
            catch (PostgresException e) when (e.SqlState == "23503" && e.ConstraintName == "fk_group_memberships_legacy_mode")
            { return false; } // A concurrent legacy edge won. No mode conversion.
        }

        public async Task<IReadOnlyList<ScopedGroupMembershipRecord>> ListAsync(ResolvedDatabaseRoute route,
            ResourceScopeReference scope, int offset, int limit, CancellationToken cancellationToken)
        {
            RequireRoute(route, scope.Tenant, scope.Application);
            RequirePage(offset, limit);
            await using var connection = (NpgsqlConnection)await connectionFactory.OpenAsync(route, cancellationToken);
            await using var command = new NpgsqlCommand("""
                SELECT gm.group_id,gm.tenant_membership_id,tm.user_id,gm.resource_scope_id,gm.scope_model_version
                FROM identity_access.scoped_group_memberships gm
                JOIN identity_access.tenant_memberships tm ON
                    (tm.identity_scope_id,tm.tenant_id,tm.membership_id)=(gm.identity_scope_id,gm.tenant_id,gm.tenant_membership_id)
                WHERE gm.identity_scope_id=@scope AND gm.tenant_id=@tenant_id AND gm.application_key=@app
                  AND gm.resource_scope_id=@resource_id
                ORDER BY gm.group_id,gm.tenant_membership_id OFFSET @offset LIMIT @limit;
                """, connection);
            BindBoundary(command, scope.Tenant, scope.Application);
            command.Parameters.AddWithValue("resource_id", scope.ResourceScopeId);
            BindPage(command, offset, limit);
            var result = new List<ScopedGroupMembershipRecord>();
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
                result.Add(new(reader.GetGuid(0), reader.GetGuid(1), reader.GetGuid(2), reader.GetGuid(3), reader.GetInt32(4)));
            return result.AsReadOnly();
        }

        public async Task<bool> AddAsync(ResolvedDatabaseRoute route, GroupReference group, Guid tenantMembershipId,
            ResourceScopeReference scope, long expectedGroupVersion, long expectedScopeVersion,
            int expectedScopeModelVersion, CancellationToken cancellationToken)
        {
            RequireAssignment(route, group, tenantMembershipId, scope);
            PostgreSqlDirectoryGuard.EnsureVersion(expectedGroupVersion);
            PostgreSqlDirectoryGuard.EnsureVersion(expectedScopeVersion);
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(expectedScopeModelVersion);
            await using var connection = (NpgsqlConnection)await connectionFactory.OpenAsync(route, cancellationToken);
            await using var command = new NpgsqlCommand("""
                INSERT INTO identity_access.scoped_group_memberships
                    (identity_scope_id,tenant_id,application_key,group_id,tenant_membership_id,resource_scope_id,scope_model_version)
                SELECT g.identity_scope_id,g.tenant_id,g.application_key,g.group_id,tm.membership_id,rs.resource_scope_id,rs.scope_model_version
                FROM identity_access.user_groups g
                JOIN identity_access.tenants t ON (t.identity_scope_id,t.tenant_id)=(g.identity_scope_id,g.tenant_id)
                JOIN identity_access.tenant_memberships tm ON (tm.identity_scope_id,tm.tenant_id)=(g.identity_scope_id,g.tenant_id)
                JOIN identity_access.users u ON (u.identity_scope_id,u.user_id)=(tm.identity_scope_id,tm.user_id)
                JOIN identity_access.resource_scopes rs ON
                    (rs.identity_scope_id,rs.tenant_id,rs.application_key)=(g.identity_scope_id,g.tenant_id,g.application_key)
                WHERE g.identity_scope_id=@scope AND g.tenant_id=@tenant_id AND g.application_key=@app
                  AND g.group_id=@group_id AND g.status=1 AND g.membership_scope_mode=2 AND g.row_version=@group_version
                  AND tm.membership_id=@member_id AND tm.status=1 AND u.status=1 AND t.status=1
                  AND rs.resource_scope_id=@resource_id AND rs.status=1 AND rs.row_version=@scope_version
                  AND rs.scope_model_version=@model
                ON CONFLICT DO NOTHING;
                """, connection);
            BindAssignment(command, group, tenantMembershipId, scope);
            command.Parameters.AddWithValue("group_version", expectedGroupVersion);
            command.Parameters.AddWithValue("scope_version", expectedScopeVersion);
            command.Parameters.AddWithValue("model", expectedScopeModelVersion);
            return await command.ExecuteNonQueryAsync(cancellationToken) == 1;
        }

        public async Task<bool> RemoveAsync(ResolvedDatabaseRoute route, GroupReference group, Guid tenantMembershipId,
            ResourceScopeReference scope, CancellationToken cancellationToken)
        {
            RequireAssignment(route, group, tenantMembershipId, scope);
            await using var connection = (NpgsqlConnection)await connectionFactory.OpenAsync(route, cancellationToken);
            await using var command = new NpgsqlCommand("""
                DELETE FROM identity_access.scoped_group_memberships
                WHERE identity_scope_id=@scope AND tenant_id=@tenant_id AND application_key=@app
                  AND group_id=@group_id AND tenant_membership_id=@member_id AND resource_scope_id=@resource_id;
                """, connection);
            BindAssignment(command, group, tenantMembershipId, scope);
            return await command.ExecuteNonQueryAsync(cancellationToken) == 1;
        }

        private static void RequireRoute(ResolvedDatabaseRoute route, TenantReference tenant, ApplicationKey application)
        {
            ArgumentNullException.ThrowIfNull(tenant);
            ArgumentNullException.ThrowIfNull(application);
            PostgreSqlDirectoryGuard.EnsureScope(route, tenant.IdentityScopeId);
            if (route.Request.Application != application)
                throw new InvalidOperationException("The application must match the resolved database route.");
        }

        private static void RequireAssignment(ResolvedDatabaseRoute route, GroupReference group, Guid member, ResourceScopeReference scope)
        {
            ArgumentNullException.ThrowIfNull(group);
            ArgumentNullException.ThrowIfNull(scope);
            RequireRoute(route, group.Tenant, group.Application);
            if (scope.Tenant != group.Tenant || scope.Application != group.Application)
                throw new InvalidOperationException("The group and resource must share one tenant and application.");
            if (member == Guid.Empty) throw new ArgumentException("Tenant membership is required.", nameof(member));
        }

        private static void RequirePage(int offset, int limit)
        {
            if (offset < 0 || limit is < 1 or > 200) throw new ArgumentOutOfRangeException(nameof(limit));
        }

        private static void BindBoundary(NpgsqlCommand command, TenantReference tenant, ApplicationKey application)
        {
            command.Parameters.AddWithValue("scope", tenant.IdentityScopeId);
            command.Parameters.AddWithValue("tenant_id", tenant.TenantId);
            command.Parameters.AddWithValue("app", application.Value);
        }

        private static void BindGroup(NpgsqlCommand command, GroupReference group)
        {
            BindBoundary(command, group.Tenant, group.Application);
            command.Parameters.AddWithValue("group_id", group.GroupId);
        }

        private static void BindAssignment(NpgsqlCommand command, GroupReference group, Guid member, ResourceScopeReference scope)
        {
            BindGroup(command, group);
            command.Parameters.AddWithValue("member_id", member);
            command.Parameters.AddWithValue("resource_id", scope.ResourceScopeId);
        }

        private static void BindPage(NpgsqlCommand command, int offset, int limit)
        {
            command.Parameters.AddWithValue("offset", offset);
            command.Parameters.AddWithValue("limit", limit);
        }
    }
}
