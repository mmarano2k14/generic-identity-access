using IdentityAccess.Application.Administration;
using IdentityAccess.Application.Authentication;
using IdentityAccess.Application.Routing;
using IdentityAccess.Application.Security;
using IdentityAccess.Application.Storage;
using Npgsql;

namespace IdentityAccess.Infrastructure.PostgreSql.Directory
{
    /// <summary>
    /// Isolated token administration metadata and terminal revocation.
    /// A governed mutation commits only after verifying its exact human actor ledger row
    /// in the same transaction. No credential material is selected or returned.
    /// </summary>
    internal sealed class PostgreSqlServiceAccessTokenAdministrationStore(IIdentityDatabaseConnectionFactory connectionFactory)
        : IServiceAccessTokenAdministrationStore
    {
        private const string MetadataColumns = """
            token_id, key_id, issued_at, expires_at, revoked_at,
            identity_scope_id, application_key, service_principal_id, client_registration_id
            """;

        public async Task<ServiceAccessTokenAdministrationRecord?> GetAsync(ResolvedDatabaseRoute route,
            ServiceClientPlacement placement, Guid tokenId, CancellationToken cancellationToken)
        {
            Validate(route, placement);
            ValidateTokenId(tokenId);
            cancellationToken.ThrowIfCancellationRequested();
            await using var connection = (NpgsqlConnection)await connectionFactory.OpenAsync(route, cancellationToken)
                .ConfigureAwait(false);
            await using var command = new NpgsqlCommand("SELECT " + MetadataColumns + """
                 FROM identity_access.service_access_tokens
                 WHERE identity_scope_id = @scope AND application_key = @application
                   AND service_principal_id = @principal AND client_registration_id = @client
                   AND token_id = @token;
                """, connection);
            BindPlacement(command, placement);
            command.Parameters.AddWithValue("token", tokenId);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            return await reader.ReadAsync(cancellationToken).ConfigureAwait(false)
                ? Read(reader, placement, tokenId) : null;
        }

        public async Task<IReadOnlyList<ServiceAccessTokenAdministrationRecord>> ListAsync(ResolvedDatabaseRoute route,
            ServiceClientPlacement placement, int offset, int limit, CancellationToken cancellationToken)
        {
            Validate(route, placement);
            AdministrationPaging.EnsureValid(offset, limit);
            cancellationToken.ThrowIfCancellationRequested();
            await using var connection = (NpgsqlConnection)await connectionFactory.OpenAsync(route, cancellationToken)
                .ConfigureAwait(false);
            await using var command = new NpgsqlCommand("SELECT " + MetadataColumns + """
                 FROM identity_access.service_access_tokens
                 WHERE identity_scope_id = @scope AND application_key = @application
                   AND service_principal_id = @principal AND client_registration_id = @client
                 ORDER BY issued_at DESC, token_id
                 OFFSET @offset LIMIT @limit;
                """, connection);
            BindPlacement(command, placement);
            command.Parameters.AddWithValue("offset", offset);
            command.Parameters.AddWithValue("limit", limit);
            var records = new List<ServiceAccessTokenAdministrationRecord>();
            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                records.Add(Read(reader, placement, null));
            return records.AsReadOnly();
        }

        public async Task<ServiceAccessTokenAdministrationRecord?> TryRevokeGovernedAsync(ResolvedDatabaseRoute route,
            ServiceClientPlacement placement, Guid tokenId, ServiceTokenRevocationActor actor,
            CancellationToken cancellationToken)
        {
            Validate(route, placement);
            ValidateTokenId(tokenId);
            ArgumentNullException.ThrowIfNull(actor);
            if (actor.Subject.IdentityScopeId != placement.Principal.IdentityScopeId ||
                actor.Application != placement.Application)
                throw new InvalidOperationException("The human revocation actor must match the resolved route.");

            cancellationToken.ThrowIfCancellationRequested();
            await using var connection = (NpgsqlConnection)await connectionFactory.OpenAsync(route, cancellationToken)
                .ConfigureAwait(false);
            await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
            ServiceAccessTokenAdministrationRecord? revoked;
            // Same terminal transition and exact placement as the internal token authority.
            // Deliberately no current-state filter: expired or suspended-parent tokens remain revocable.
            await using (var update = new NpgsqlCommand("""
                UPDATE identity_access.service_access_tokens
                SET revoked_at = GREATEST(clock_timestamp(), registered_at)
                WHERE identity_scope_id = @scope AND application_key = @application
                  AND service_principal_id = @principal AND client_registration_id = @client
                  AND token_id = @token AND revoked_at IS NULL
                RETURNING
                """ + " " + MetadataColumns + ";", connection, transaction))
            {
                BindPlacement(update, placement);
                update.Parameters.AddWithValue("token", tokenId);
                await using var reader = await update.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
                revoked = await reader.ReadAsync(cancellationToken).ConfigureAwait(false)
                    ? Read(reader, placement, tokenId) : null;
            }
            if (revoked is null)
                return null;
            if (revoked.RevokedAt is null)
                throw new InvalidOperationException("Service token revocation returned invalid lifecycle metadata.");

            // Verify the existing ledger trigger's actual output, not just ambient Activity tags.
            // Missing migration, absent attribution, mismatched actor or duplicate evidence
            // aborts the transaction. The connection factory projects the trusted request context.
            await using (var evidence = new NpgsqlCommand("""
                SELECT count(*) FROM identity_access.security_mutation_events
                WHERE transaction_id = pg_current_xact_id()::text
                  AND table_name = 'service_access_tokens' AND operation = 'UPDATE'
                  AND identity_scope_id = @scope AND application_key = @application
                  AND record_key = jsonb_build_object(
                      'identity_scope_id', @scope, 'application_key', @application,
                      'service_principal_id', @principal, 'client_registration_id', @client,
                      'token_id', @token)
                  AND actor_identity_scope_id = @scope AND actor_user_id = @actor_user
                  AND actor_session_id = @actor_session AND actor_client_id = @actor_client
                  AND actor_application_key = @application
                  AND authentication_context_key = @auth_context AND correlation_id = @correlation;
                """, connection, transaction))
            {
                BindPlacement(evidence, placement);
                evidence.Parameters.AddWithValue("token", tokenId);
                evidence.Parameters.AddWithValue("actor_user", actor.Subject.UserId);
                evidence.Parameters.AddWithValue("actor_session", actor.SessionId);
                evidence.Parameters.AddWithValue("actor_client", actor.ClientId);
                evidence.Parameters.AddWithValue("auth_context", actor.AuthenticationContextKey);
                evidence.Parameters.AddWithValue("correlation", actor.CorrelationId);
                if (await evidence.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is not long count || count != 1)
                    throw new InvalidOperationException("Required service token revocation audit evidence is missing or inconsistent.");
            }

            cancellationToken.ThrowIfCancellationRequested();
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return revoked;
        }

        private static ServiceAccessTokenAdministrationRecord Read(NpgsqlDataReader reader,
            ServiceClientPlacement expected, Guid? expectedTokenId)
        {
            var observed = new ServiceClientPlacement(reader.GetGuid(8),
                new IdentityAccess.Domain.ServicePrincipalReference(reader.GetGuid(5), reader.GetGuid(7)),
                new IdentityAccess.Domain.ApplicationKey(reader.GetString(6)));
            var tokenId = reader.GetGuid(0);
            if (observed != expected || (expectedTokenId.HasValue && tokenId != expectedTokenId.Value))
                throw new InvalidOperationException("Service token administration provenance mismatch.");
            return new ServiceAccessTokenAdministrationRecord(tokenId, observed, reader.GetGuid(1),
                reader.GetFieldValue<DateTimeOffset>(2), reader.GetFieldValue<DateTimeOffset>(3),
                reader.IsDBNull(4) ? null : reader.GetFieldValue<DateTimeOffset>(4));
        }

        private static void Validate(ResolvedDatabaseRoute route, ServiceClientPlacement placement)
        {
            ArgumentNullException.ThrowIfNull(placement);
            PostgreSqlDirectoryGuard.EnsureScope(route, placement.Principal.IdentityScopeId);
            if (route.Request.Application != placement.Application)
                throw new InvalidOperationException("The token administration application does not match the resolved route.");
        }

        private static void ValidateTokenId(Guid tokenId)
        {
            if (tokenId == Guid.Empty)
                throw new ArgumentException("A token registration identifier is required.", nameof(tokenId));
        }

        private static void BindPlacement(NpgsqlCommand command, ServiceClientPlacement placement)
        {
            command.Parameters.AddWithValue("scope", placement.Principal.IdentityScopeId);
            command.Parameters.AddWithValue("application", placement.Application.Value);
            command.Parameters.AddWithValue("principal", placement.Principal.ServicePrincipalId);
            command.Parameters.AddWithValue("client", placement.RegistrationId);
        }
    }
}
