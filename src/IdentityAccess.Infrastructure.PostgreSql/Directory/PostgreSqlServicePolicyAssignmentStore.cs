using IdentityAccess.Application.Routing;
using IdentityAccess.Application.Storage;
using IdentityAccess.Domain;
using Npgsql;
using NpgsqlTypes;

namespace IdentityAccess.Infrastructure.PostgreSql.Directory
{
    /// <summary>
    /// Isolated assignment persistence. Database lifecycle/parent guards and the existing
    /// transactional security ledger are authoritative for writes. Not registered in production DI.
    /// </summary>
    internal sealed class PostgreSqlServicePolicyAssignmentStore(IIdentityDatabaseConnectionFactory connectionFactory)
        : IServicePolicyAssignmentStore
    {
        public async Task<VersionedRecord<ServicePolicyAssignmentRegistration>?> GetAsync(
            ResolvedDatabaseRoute route, ServicePolicyAssignment assignment, CancellationToken cancellationToken)
        {
            Validate(route, assignment);
            cancellationToken.ThrowIfCancellationRequested();
            await using var connection = (NpgsqlConnection)await connectionFactory.OpenAsync(route, cancellationToken)
                .ConfigureAwait(false);
            await using var command = new NpgsqlCommand("""
                SELECT status, row_version FROM identity_access.service_policy_assignments
                WHERE identity_scope_id = @scope AND application_key = @application
                  AND assignment_id = @assignment AND service_principal_id = @principal AND tenant_id = @tenant
                  AND policy_id = @policy AND policy_version = @policy_version AND model_version = @model
                  AND resource_scope_id IS NOT DISTINCT FROM @resource;
                """, connection);
            Bind(command, assignment);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                return null;
            return new VersionedRecord<ServicePolicyAssignmentRegistration>(
                new ServicePolicyAssignmentRegistration(assignment, (ServicePolicyAssignmentStatus)reader.GetInt16(0)),
                reader.GetInt64(1));
        }

        public async Task<long> CreateAsync(ResolvedDatabaseRoute route, ServicePolicyAssignment assignment,
            CancellationToken cancellationToken)
        {
            Validate(route, assignment);
            cancellationToken.ThrowIfCancellationRequested();
            await using var connection = (NpgsqlConnection)await connectionFactory.OpenAsync(route, cancellationToken)
                .ConfigureAwait(false);
            await using var command = new NpgsqlCommand("""
                INSERT INTO identity_access.service_policy_assignments
                    (identity_scope_id, application_key, assignment_id, service_principal_id, tenant_id,
                     policy_id, policy_version, model_version, resource_scope_id)
                VALUES (@scope, @application, @assignment, @principal, @tenant,
                        @policy, @policy_version, @model, @resource)
                ON CONFLICT DO NOTHING
                RETURNING row_version;
                """, connection);
            Bind(command, assignment);
            return await ReadVersionAsync(command, cancellationToken).ConfigureAwait(false);
        }

        public async Task<long> TransitionAsync(ResolvedDatabaseRoute route, ServicePolicyAssignment assignment,
            ServicePolicyAssignmentStatus expectedStatus, ServicePolicyAssignmentStatus nextStatus,
            long expectedVersion, CancellationToken cancellationToken)
        {
            Validate(route, assignment);
            PostgreSqlDirectoryGuard.EnsureVersion(expectedVersion);
            if (!ServicePolicyAssignmentRegistration.CanTransition(expectedStatus, nextStatus))
                throw new InvalidOperationException("Invalid service policy assignment lifecycle transition.");
            cancellationToken.ThrowIfCancellationRequested();

            await using var connection = (NpgsqlConnection)await connectionFactory.OpenAsync(route, cancellationToken)
                .ConfigureAwait(false);
            await using var command = new NpgsqlCommand("""
                UPDATE identity_access.service_policy_assignments
                SET status = @next_status, row_version = row_version + 1, updated_at = transaction_timestamp()
                WHERE identity_scope_id = @scope AND application_key = @application
                  AND assignment_id = @assignment AND service_principal_id = @principal AND tenant_id = @tenant
                  AND policy_id = @policy AND policy_version = @policy_version AND model_version = @model
                  AND resource_scope_id IS NOT DISTINCT FROM @resource
                  AND status = @expected_status AND row_version = @expected_version
                RETURNING row_version;
                """, connection);
            Bind(command, assignment);
            command.Parameters.AddWithValue("expected_status", (short)expectedStatus);
            command.Parameters.AddWithValue("next_status", (short)nextStatus);
            command.Parameters.AddWithValue("expected_version", expectedVersion);
            return await ReadVersionAsync(command, cancellationToken).ConfigureAwait(false);
        }

        private static void Validate(ResolvedDatabaseRoute route, ServicePolicyAssignment assignment)
        {
            ArgumentNullException.ThrowIfNull(assignment);
            PostgreSqlDirectoryGuard.EnsureScope(route, assignment.Principal.IdentityScopeId);
            if (route.Request.Application != assignment.Application)
                throw new InvalidOperationException("The assignment application does not match the resolved route.");
        }

        private static async Task<long> ReadVersionAsync(NpgsqlCommand command, CancellationToken cancellationToken)
        {
            var result = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
            if (result is not long version || version <= 0)
                throw new IdentityConcurrencyException();
            return version;
        }

        private static void Bind(NpgsqlCommand command, ServicePolicyAssignment assignment)
        {
            command.Parameters.AddWithValue("scope", assignment.Principal.IdentityScopeId);
            command.Parameters.AddWithValue("application", assignment.Application.Value);
            command.Parameters.AddWithValue("assignment", assignment.AssignmentId);
            command.Parameters.AddWithValue("principal", assignment.Principal.ServicePrincipalId);
            command.Parameters.AddWithValue("tenant", assignment.Tenant.TenantId);
            command.Parameters.AddWithValue("policy", assignment.PolicyVersion.Policy.PolicyId);
            command.Parameters.AddWithValue("policy_version", assignment.PolicyVersion.Version);
            command.Parameters.AddWithValue("model", assignment.Model.Version);
            command.Parameters.Add("resource", NpgsqlDbType.Uuid).Value =
                (object?)assignment.TargetScope?.ResourceScopeId ?? DBNull.Value;
        }
    }
}
