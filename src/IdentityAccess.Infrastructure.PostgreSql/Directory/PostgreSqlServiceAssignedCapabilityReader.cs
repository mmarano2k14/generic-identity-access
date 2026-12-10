using IdentityAccess.Application.Authorization;
using IdentityAccess.Application.Routing;
using IdentityAccess.Application.Storage;
using IdentityAccess.Domain;
using Npgsql;
using NpgsqlTypes;

namespace IdentityAccess.Infrastructure.PostgreSql.Directory
{
    /// <summary>
    /// Current explicit non-human projection from one PostgreSQL statement snapshot.
    /// No human membership, wildcard evaluation, recursive scope expansion or positive cache.
    /// This is not a bearer validation or a continuing authorization decision.
    /// </summary>
    internal sealed class PostgreSqlServiceAssignedCapabilityReader(IIdentityDatabaseConnectionFactory connectionFactory)
        : IServiceAssignedCapabilityReader
    {
        public async Task<IReadOnlyList<AssignedServiceCapabilityGrant>> ListAsync(ResolvedDatabaseRoute route,
            ServicePrincipalReference principal, TenantReference tenant, ApplicationKey application,
            ApplicationSecurityModelReference model, ResourceScopeReference? targetScope,
            CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(principal);
            ArgumentNullException.ThrowIfNull(tenant);
            ArgumentNullException.ThrowIfNull(application);
            ArgumentNullException.ThrowIfNull(model);
            PostgreSqlDirectoryGuard.EnsureScope(route, principal.IdentityScopeId);
            if (route.Request.Application != application || model.Application != application ||
                tenant.IdentityScopeId != principal.IdentityScopeId || model.IdentityScopeId != principal.IdentityScopeId ||
                (targetScope is not null && (targetScope.Tenant != tenant || targetScope.Application != application)))
                throw new InvalidOperationException("The service grant projection boundary does not match the resolved route.");

            cancellationToken.ThrowIfCancellationRequested();
            await using var connection = (NpgsqlConnection)await connectionFactory.OpenAsync(route, cancellationToken)
                .ConfigureAwait(false);
            await using var command = new NpgsqlCommand("""
                SELECT a.assignment_id, a.row_version, a.policy_id, a.policy_version,
                       a.model_version, pv.published_at, s.statement_id,
                       s.capability_resource, s.capability_feature, s.capability_action,
                       a.resource_scope_id, a.service_principal_id, a.tenant_id,
                       a.identity_scope_id, a.application_key
                FROM identity_access.service_policy_assignments AS a
                JOIN identity_access.service_principals AS p
                  ON p.identity_scope_id = a.identity_scope_id AND p.application_key = a.application_key
                 AND p.service_principal_id = a.service_principal_id
                JOIN identity_access.tenants AS t
                  ON t.identity_scope_id = a.identity_scope_id AND t.tenant_id = a.tenant_id
                JOIN identity_access.managed_policies AS mp
                  ON mp.identity_scope_id = a.identity_scope_id AND mp.application_key = a.application_key
                 AND mp.policy_id = a.policy_id
                JOIN identity_access.managed_policy_versions AS pv
                  ON pv.identity_scope_id = a.identity_scope_id AND pv.application_key = a.application_key
                 AND pv.policy_id = a.policy_id AND pv.policy_version = a.policy_version
                 AND pv.model_version = a.model_version
                JOIN identity_access.application_security_model_registrations AS m
                  ON m.identity_scope_id = a.identity_scope_id AND m.application_key = a.application_key
                 AND m.model_version = a.model_version
                JOIN identity_access.managed_policy_statements AS s
                  ON s.identity_scope_id = pv.identity_scope_id AND s.application_key = pv.application_key
                 AND s.policy_id = pv.policy_id AND s.policy_version = pv.policy_version
                 AND s.model_version = pv.model_version
                WHERE a.identity_scope_id = @scope AND a.application_key = @application
                  AND a.service_principal_id = @principal AND a.tenant_id = @tenant
                  AND a.model_version = @model AND a.resource_scope_id IS NOT DISTINCT FROM @resource
                  AND a.status = 2 AND p.status = 2 AND t.status = 1 AND mp.status = 1
                  AND pv.published_at IS NOT NULL
                  AND (a.resource_scope_id IS NULL OR EXISTS (
                      SELECT 1 FROM identity_access.resource_scopes AS r
                      WHERE r.identity_scope_id = a.identity_scope_id AND r.tenant_id = a.tenant_id
                        AND r.application_key = a.application_key AND r.resource_scope_id = a.resource_scope_id
                        AND r.scope_model_version = a.model_version AND r.status = 1))
                ORDER BY a.assignment_id, s.statement_id;
                """, connection);
            command.Parameters.AddWithValue("scope", principal.IdentityScopeId);
            command.Parameters.AddWithValue("application", application.Value);
            command.Parameters.AddWithValue("principal", principal.ServicePrincipalId);
            command.Parameters.AddWithValue("tenant", tenant.TenantId);
            command.Parameters.AddWithValue("model", model.Version);
            command.Parameters.Add("resource", NpgsqlDbType.Uuid).Value =
                (object?)targetScope?.ResourceScopeId ?? DBNull.Value;

            var grants = new List<AssignedServiceCapabilityGrant>();
            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                var observedScope = reader.GetGuid(13);
                var observedApplication = new ApplicationKey(reader.GetString(14));
                var observedPrincipal = new ServicePrincipalReference(observedScope, reader.GetGuid(11));
                var observedTenant = new TenantReference(observedScope, reader.GetGuid(12));
                var observedModel = new ApplicationSecurityModelReference(observedScope, observedApplication,
                    reader.GetInt32(4));
                var observedResource = reader.IsDBNull(10) ? null :
                    new ResourceScopeReference(observedTenant, observedApplication, reader.GetGuid(10));
                if (observedPrincipal != principal || observedTenant != tenant || observedApplication != application ||
                    observedModel != model || observedResource != targetScope)
                    throw new InvalidOperationException("Service assignment projection provenance mismatch.");

                var policy = new ManagedPolicyVersionReference(
                    new ManagedPolicyReference(observedScope, observedApplication, reader.GetGuid(2)), reader.GetInt32(3));
                var assignment = new ServicePolicyAssignment(reader.GetGuid(0), observedPrincipal, observedTenant,
                    observedApplication, policy, observedModel, observedResource);
                var version = new ManagedPolicyVersion(policy, observedModel, reader.GetFieldValue<DateTimeOffset>(5));
                var statement = new ManagedPolicyStatement(reader.GetGuid(6), policy, observedModel,
                    new CapabilityPattern(reader.GetString(7), reader.GetString(8), reader.GetString(9)));
                grants.Add(new AssignedServiceCapabilityGrant(assignment, reader.GetInt64(1), version, statement));
            }

            return grants.AsReadOnly();
        }
    }
}
