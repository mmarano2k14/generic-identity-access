using IdentityAccess.Application.Routing;
using IdentityAccess.Application.Storage;
using IdentityAccess.Domain;
using Npgsql;

namespace IdentityAccess.Infrastructure.PostgreSql.Directory
{
    /// <summary>Candidate internal service directory storage. Not registered in production DI.</summary>
    internal sealed class PostgreSqlServicePrincipalDirectoryStore(
        IIdentityDatabaseConnectionFactory connectionFactory) : IServicePrincipalDirectoryStore
    {
        /// <inheritdoc />
        public async Task<VersionedRecord<ServicePrincipal>?> GetAsync(ResolvedDatabaseRoute route,
            ServicePrincipalReference reference, CancellationToken cancellationToken)
        {
            EnsureRoute(route, reference);
            await using var connection = (NpgsqlConnection)await connectionFactory
                .OpenAsync(route, cancellationToken).ConfigureAwait(false);
            await using var command = new NpgsqlCommand("""
                SELECT display_name, status, row_version
                FROM identity_access.service_principals
                WHERE identity_scope_id = @scope
                  AND application_key = @application
                  AND service_principal_id = @principal;
                """, connection);
            BindReference(command, route, reference);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                return null;
            return new VersionedRecord<ServicePrincipal>(
                new ServicePrincipal(reference, route.Request.Application, reader.GetString(0),
                    (ServicePrincipalStatus)reader.GetInt16(1)), reader.GetInt64(2));
        }

        /// <inheritdoc />
        public async Task<IReadOnlyList<VersionedRecord<ServicePrincipal>>> ListAsync(
            ResolvedDatabaseRoute route, int offset, int limit, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(route);
            PostgreSqlDirectoryGuard.EnsureScope(route, route.Request.IdentityScopeId);
            if (offset < 0)
                throw new ArgumentOutOfRangeException(nameof(offset));
            if (limit is < 1 or > 100)
                throw new ArgumentOutOfRangeException(nameof(limit));

            await using var connection = (NpgsqlConnection)await connectionFactory
                .OpenAsync(route, cancellationToken).ConfigureAwait(false);
            await using var command = new NpgsqlCommand("""
                SELECT service_principal_id, display_name, status, row_version
                FROM identity_access.service_principals
                WHERE identity_scope_id = @scope
                  AND application_key = @application
                ORDER BY service_principal_id
                LIMIT @limit OFFSET @offset;
                """, connection);
            command.Parameters.AddWithValue("scope", route.Request.IdentityScopeId);
            command.Parameters.AddWithValue("application", route.Request.Application.Value);
            command.Parameters.AddWithValue("limit", limit);
            command.Parameters.AddWithValue("offset", offset);
            var records = new List<VersionedRecord<ServicePrincipal>>();
            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                var reference = new ServicePrincipalReference(route.Request.IdentityScopeId, reader.GetGuid(0));
                records.Add(new VersionedRecord<ServicePrincipal>(
                    new ServicePrincipal(reference, route.Request.Application, reader.GetString(1),
                        (ServicePrincipalStatus)reader.GetInt16(2)), reader.GetInt64(3)));
            }
            return records.AsReadOnly();
        }

        /// <inheritdoc />
        public async Task<VersionedRecord<ServicePrincipal>> CreateAsync(ResolvedDatabaseRoute route,
            ServicePrincipal registration, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(registration);
            EnsureRoute(route, registration.Reference);
            if (registration.Application != route.Request.Application)
                throw new InvalidOperationException("The service application does not match the resolved database route.");
            if (registration.Status != ServicePrincipalStatus.Pending)
                throw new InvalidOperationException("A new service registration must be pending.");

            await using var connection = (NpgsqlConnection)await connectionFactory
                .OpenAsync(route, cancellationToken).ConfigureAwait(false);
            await using var command = new NpgsqlCommand("""
                INSERT INTO identity_access.service_principals
                    (identity_scope_id, application_key, service_principal_id, display_name, status)
                VALUES (@scope, @application, @principal, @display_name, @pending_status)
                RETURNING row_version;
                """, connection);
            BindReference(command, route, registration.Reference);
            command.Parameters.AddWithValue("display_name", registration.DisplayName);
            command.Parameters.AddWithValue("pending_status", (short)ServicePrincipalStatus.Pending);
            var version = (long)(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false)
                ?? throw new InvalidOperationException("The inserted service registration did not return a version."));
            return new VersionedRecord<ServicePrincipal>(registration, version);
        }

        /// <inheritdoc />
        public async Task<VersionedRecord<ServicePrincipal>> TransitionAsync(ResolvedDatabaseRoute route,
            ServicePrincipalReference reference, ServicePrincipalStatus expectedStatus, ServicePrincipalStatus nextStatus,
            long expectedVersion, CancellationToken cancellationToken)
        {
            EnsureRoute(route, reference);
            PostgreSqlDirectoryGuard.EnsureVersion(expectedVersion);
            if (!ServicePrincipalLifecycle.CanTransition(expectedStatus, nextStatus))
                throw new InvalidOperationException("The requested service registration transition is not permitted.");

            await using var connection = (NpgsqlConnection)await connectionFactory
                .OpenAsync(route, cancellationToken).ConfigureAwait(false);
            await using var command = new NpgsqlCommand("""
                UPDATE identity_access.service_principals
                SET status = @next_status,
                    row_version = row_version + 1,
                    updated_at = transaction_timestamp()
                WHERE identity_scope_id = @scope
                  AND application_key = @application
                  AND service_principal_id = @principal
                  AND status = @expected_status
                  AND row_version = @expected_version
                RETURNING display_name, status, row_version;
                """, connection);
            BindReference(command, route, reference);
            command.Parameters.AddWithValue("next_status", (short)nextStatus);
            command.Parameters.AddWithValue("expected_status", (short)expectedStatus);
            command.Parameters.AddWithValue("expected_version", expectedVersion);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                throw new IdentityConcurrencyException();
            return new VersionedRecord<ServicePrincipal>(
                new ServicePrincipal(reference, route.Request.Application, reader.GetString(0),
                    (ServicePrincipalStatus)reader.GetInt16(1)), reader.GetInt64(2));
        }

        private static void EnsureRoute(ResolvedDatabaseRoute route, ServicePrincipalReference reference)
        {
            ArgumentNullException.ThrowIfNull(reference);
            PostgreSqlDirectoryGuard.EnsureScope(route, reference.IdentityScopeId);
        }

        private static void BindReference(NpgsqlCommand command, ResolvedDatabaseRoute route,
            ServicePrincipalReference reference)
        {
            command.Parameters.AddWithValue("scope", reference.IdentityScopeId);
            command.Parameters.AddWithValue("application", route.Request.Application.Value);
            command.Parameters.AddWithValue("principal", reference.ServicePrincipalId);
        }
    }
}
