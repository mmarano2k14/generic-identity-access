using System.Data;
using IdentityAccess.Application.Authentication;
using IdentityAccess.Application.Routing;
using IdentityAccess.Application.Storage;
using Npgsql;

namespace IdentityAccess.Infrastructure.PostgreSql.Directory
{
    /// <summary>
    /// Isolated storage candidate. Only digests are persisted. Issuance is tied to an
    /// existing exact replay receipt, with current lifecycle checks and one commit.
    /// No public endpoint, trusted authentication context or production DI.
    /// </summary>
    internal sealed class PostgreSqlServiceAccessTokenStore(IIdentityDatabaseConnectionFactory connectionFactory)
        : IServiceAccessTokenStore
    {
        public async Task<bool> TryIssueAsync(ResolvedDatabaseRoute route, ServiceAccessTokenProfile profile,
            ServiceAccessTokenRegistration registration, string tokenSha256, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(registration);
            ValidatePlacement(route, registration.Placement);
            ValidateProfile(profile);
            RequireDigest(tokenSha256);
            RequireDigest(registration.PublicKeySha256);
            RequireDigest(registration.InventorySha256);
            PostgreSqlDirectoryGuard.EnsureVersion(registration.PrincipalVersion);
            PostgreSqlDirectoryGuard.EnsureVersion(registration.ClientVersion);
            PostgreSqlDirectoryGuard.EnsureVersion(registration.KeyVersion);
            PostgreSqlDirectoryGuard.EnsureVersion(registration.InventoryRevision);
            if (registration.TokenId == Guid.Empty || registration.AssertionId == Guid.Empty ||
                registration.KeyId == Guid.Empty || registration.Issuer != profile.Issuer ||
                registration.Audience != profile.Audience ||
                !IsStorageTime(registration.IssuedAt) || !IsStorageTime(registration.ExpiresAt) ||
                registration.ExpiresAt <= registration.IssuedAt ||
                registration.ExpiresAt - registration.IssuedAt > TimeSpan.FromSeconds(profile.LifetimeSeconds))
                throw new ArgumentException("Invalid service access-token registration.", nameof(registration));

            cancellationToken.ThrowIfCancellationRequested();
            await using var connection = (NpgsqlConnection)await connectionFactory.OpenAsync(route, cancellationToken)
                .ConfigureAwait(false);
            await using var transaction = await connection.BeginTransactionAsync(IsolationLevel.ReadCommitted,
                cancellationToken).ConfigureAwait(false);

            // Use the same lock order as replay consumption and lifecycle activation.
            if (!await ExistsLockedAsync(connection, transaction, registration, """
                SELECT 1 FROM identity_access.service_principals
                WHERE identity_scope_id = @scope AND application_key = @application
                  AND service_principal_id = @principal AND status = 2 AND row_version = @principal_version
                FOR SHARE;
                """, cancellationToken).ConfigureAwait(false))
                return false;

            if (!await ExistsLockedAsync(connection, transaction, registration, """
                SELECT 1 FROM identity_access.service_client_registrations
                WHERE identity_scope_id = @scope AND application_key = @application
                  AND service_principal_id = @principal AND client_registration_id = @client
                  AND status = 2 AND row_version = @client_version
                FOR UPDATE;
                """, cancellationToken).ConfigureAwait(false))
                return false;

            if (!await ExistsLockedAsync(connection, transaction, registration, """
                SELECT 1 FROM identity_access.service_client_keys
                WHERE identity_scope_id = @scope AND application_key = @application
                  AND service_principal_id = @principal AND client_registration_id = @client
                  AND key_id = @key AND status = 2 AND row_version = @key_version
                  AND public_key_sha256 = @fingerprint
                  AND not_before <= @issued AND expires_at >= @expires
                FOR SHARE;
                """, cancellationToken).ConfigureAwait(false))
                return false;

            await using var insert = new NpgsqlCommand("""
                WITH issuance_clock AS MATERIALIZED (SELECT clock_timestamp() AS instant)
                INSERT INTO identity_access.service_access_tokens
                    (token_id, token_sha256, issuer, audience, client_registration_id, assertion_id,
                     identity_scope_id, application_key, service_principal_id, key_id, public_key_sha256,
                     inventory_revision, inventory_sha256, principal_version, client_version, key_version,
                     issued_at, expires_at, registered_at)
                SELECT @token, @digest, @issuer, @audience, @client, @assertion,
                       @scope, @application, @principal, @key, @fingerprint, @inventory_revision,
                       @inventory_pin, @principal_version, @client_version, @key_version,
                       @issued, @expires, instant
                FROM identity_access.service_assertion_replay_receipts AS r CROSS JOIN issuance_clock
                WHERE r.client_registration_id = @client AND r.assertion_id = @assertion
                  AND r.identity_scope_id = @scope AND r.application_key = @application
                  AND r.service_principal_id = @principal AND r.key_id = @key
                  AND r.principal_version = @principal_version AND r.client_version = @client_version
                  AND r.key_version = @key_version
                  AND r.consumed_at <= @issued AND @issued <= instant
                  AND instant < r.expires_at AND instant < @expires
                ON CONFLICT DO NOTHING
                RETURNING 1;
                """, connection, transaction);
            BindRegistration(insert, registration);
            insert.Parameters.AddWithValue("digest", tokenSha256);
            if (await insert.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is not int)
                return false;

            // A receipt or candidate may expire while a write is waiting. Check again before
            // committing. An ambiguous commit propagates; no caller may reveal a bearer then.
            await using var fresh = new NpgsqlCommand("""
                WITH issuance_clock AS MATERIALIZED (SELECT clock_timestamp() AS instant)
                SELECT EXISTS (
                    SELECT 1 FROM identity_access.service_assertion_replay_receipts AS r CROSS JOIN issuance_clock
                    WHERE r.client_registration_id = @client AND r.assertion_id = @assertion
                      AND @issued <= instant AND instant < r.expires_at AND instant < @expires);
                """, connection, transaction);
            BindRegistration(fresh, registration);
            if (await fresh.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is not true)
                return false;

            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return true;
        }

        public async Task<ServiceAccessTokenRegistration?> FindCurrentAsync(ResolvedDatabaseRoute route,
            ServiceAccessTokenProfile profile, ServiceClientPlacement placement, string tokenSha256,
            CancellationToken cancellationToken)
        {
            ValidatePlacement(route, placement);
            ValidateProfile(profile);
            RequireDigest(tokenSha256);
            cancellationToken.ThrowIfCancellationRequested();

            await using var connection = (NpgsqlConnection)await connectionFactory.OpenAsync(route, cancellationToken)
                .ConfigureAwait(false);
            // One statement snapshot: no positive cache and no separate stale directory reads.
            // This proves eligibility at the statement, not authorization for a later effect.
            await using var command = new NpgsqlCommand("""
                WITH validation_clock AS MATERIALIZED (SELECT clock_timestamp() AS instant)
                SELECT t.token_id, t.assertion_id, t.key_id, t.public_key_sha256,
                       t.inventory_revision, t.inventory_sha256, t.principal_version,
                       t.client_version, t.key_version, t.issued_at, t.expires_at
                FROM identity_access.service_access_tokens AS t
                JOIN identity_access.service_principals AS p
                  ON p.identity_scope_id = t.identity_scope_id AND p.application_key = t.application_key
                 AND p.service_principal_id = t.service_principal_id
                JOIN identity_access.service_client_registrations AS c
                  ON c.identity_scope_id = t.identity_scope_id AND c.application_key = t.application_key
                 AND c.service_principal_id = t.service_principal_id
                 AND c.client_registration_id = t.client_registration_id
                JOIN identity_access.service_client_keys AS k
                  ON k.identity_scope_id = t.identity_scope_id AND k.application_key = t.application_key
                 AND k.service_principal_id = t.service_principal_id
                 AND k.client_registration_id = t.client_registration_id AND k.key_id = t.key_id
                CROSS JOIN validation_clock
                WHERE t.identity_scope_id = @scope AND t.application_key = @application
                  AND t.service_principal_id = @principal AND t.client_registration_id = @client
                  AND t.token_sha256 = @digest AND t.issuer = @issuer AND t.audience = @audience
                  AND t.revoked_at IS NULL AND t.issued_at <= instant AND instant < t.expires_at
                  AND t.expires_at - t.issued_at <= @lifetime * interval '1 second'
                  AND p.status = 2 AND p.row_version = t.principal_version
                  AND c.status = 2 AND c.row_version = t.client_version
                  AND k.status = 2 AND k.row_version = t.key_version
                  AND k.public_key_sha256 = t.public_key_sha256
                  AND k.not_before <= t.issued_at AND k.expires_at >= t.expires_at;
                """, connection);
            BindPlacement(command, placement);
            command.Parameters.AddWithValue("digest", tokenSha256);
            command.Parameters.AddWithValue("issuer", profile.Issuer);
            command.Parameters.AddWithValue("audience", profile.Audience);
            command.Parameters.AddWithValue("lifetime", profile.LifetimeSeconds);

            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                return null;

            return new ServiceAccessTokenRegistration(reader.GetGuid(0), profile.Issuer, profile.Audience,
                placement, reader.GetGuid(1), reader.GetGuid(2), reader.GetString(3), reader.GetInt64(4),
                reader.GetString(5), reader.GetInt64(6), reader.GetInt64(7), reader.GetInt64(8),
                reader.GetFieldValue<DateTimeOffset>(9), reader.GetFieldValue<DateTimeOffset>(10));
        }

        public async Task<bool> TryRevokeAsync(ResolvedDatabaseRoute route, ServiceClientPlacement placement,
            Guid tokenId, CancellationToken cancellationToken)
        {
            ValidatePlacement(route, placement);
            if (tokenId == Guid.Empty)
                throw new ArgumentException("A token identifier is required.", nameof(tokenId));
            cancellationToken.ThrowIfCancellationRequested();

            await using var connection = (NpgsqlConnection)await connectionFactory.OpenAsync(route, cancellationToken)
                .ConfigureAwait(false);
            await using var command = new NpgsqlCommand("""
                UPDATE identity_access.service_access_tokens
                SET revoked_at = GREATEST(clock_timestamp(), registered_at)
                WHERE identity_scope_id = @scope AND application_key = @application
                  AND service_principal_id = @principal AND client_registration_id = @client
                  AND token_id = @token AND revoked_at IS NULL;
                """, connection);
            BindPlacement(command, placement);
            command.Parameters.AddWithValue("token", tokenId);
            return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) == 1;
        }

        private static async Task<bool> ExistsLockedAsync(NpgsqlConnection connection,
            NpgsqlTransaction transaction, ServiceAccessTokenRegistration registration, string sql,
            CancellationToken cancellationToken)
        {
            await using var command = new NpgsqlCommand(sql, connection, transaction);
            BindRegistration(command, registration);
            return await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is int;
        }

        private static void ValidatePlacement(ResolvedDatabaseRoute route, ServiceClientPlacement placement)
        {
            ArgumentNullException.ThrowIfNull(placement);
            PostgreSqlDirectoryGuard.EnsureScope(route, placement.Principal.IdentityScopeId);
            if (route.Request.Application != placement.Application)
                throw new InvalidOperationException("The service token application does not match the resolved route.");
        }

        private static void ValidateProfile(ServiceAccessTokenProfile profile)
        {
            ArgumentNullException.ThrowIfNull(profile);
            if (profile.Issuer.Length > 2048)
                throw new ArgumentException("Service token issuer exceeds the storage profile.", nameof(profile));
        }

        private static void RequireDigest(string? digest)
        {
            if (digest is not { Length: 64 } ||
                digest.Any(c => !((c >= '0' && c <= '9') || (c >= 'a' && c <= 'f'))))
                throw new ArgumentException("A canonical SHA-256 digest is required.", nameof(digest));
        }

        private static bool IsStorageTime(DateTimeOffset value) =>
            value.Offset == TimeSpan.Zero && value != DateTimeOffset.MinValue &&
            value != DateTimeOffset.MaxValue && value.Ticks % 10 == 0;

        private static void BindPlacement(NpgsqlCommand command, ServiceClientPlacement placement)
        {
            command.Parameters.AddWithValue("scope", placement.Principal.IdentityScopeId);
            command.Parameters.AddWithValue("application", placement.Application.Value);
            command.Parameters.AddWithValue("principal", placement.Principal.ServicePrincipalId);
            command.Parameters.AddWithValue("client", placement.RegistrationId);
        }

        private static void BindRegistration(NpgsqlCommand command, ServiceAccessTokenRegistration registration)
        {
            BindPlacement(command, registration.Placement);
            command.Parameters.AddWithValue("token", registration.TokenId);
            command.Parameters.AddWithValue("assertion", registration.AssertionId);
            command.Parameters.AddWithValue("key", registration.KeyId);
            command.Parameters.AddWithValue("fingerprint", registration.PublicKeySha256);
            command.Parameters.AddWithValue("issuer", registration.Issuer);
            command.Parameters.AddWithValue("audience", registration.Audience);
            command.Parameters.AddWithValue("inventory_revision", registration.InventoryRevision);
            command.Parameters.AddWithValue("inventory_pin", registration.InventorySha256);
            command.Parameters.AddWithValue("principal_version", registration.PrincipalVersion);
            command.Parameters.AddWithValue("client_version", registration.ClientVersion);
            command.Parameters.AddWithValue("key_version", registration.KeyVersion);
            command.Parameters.AddWithValue("issued", registration.IssuedAt);
            command.Parameters.AddWithValue("expires", registration.ExpiresAt);
        }
    }
}
