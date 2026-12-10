using System.Data;
using IdentityAccess.Application.Authentication;
using IdentityAccess.Application.Routing;
using IdentityAccess.Application.Storage;
using Npgsql;

namespace IdentityAccess.Infrastructure.PostgreSql.Directory
{
    /// <summary>
    /// Isolated durable replay consumption candidate. This store does not verify signatures,
    /// select routes, establish an authenticated actor or issue tokens. No production DI.
    /// </summary>
    internal sealed class PostgreSqlServiceAssertionReplayStore(IIdentityDatabaseConnectionFactory connectionFactory)
        : IServiceAssertionReplayStore
    {
        /// <summary>
        /// True means the exact reservation committed after current-state checks.
        /// False means no admission. Technical failure, cancellation or uncertain commit
        /// must propagate; a caller must never infer success or retry with a new identifier.
        /// </summary>
        public async Task<bool> TryConsumeAsync(ResolvedDatabaseRoute route,
            ServiceAssertionReplayReservation reservation, CancellationToken cancellationToken)
        {
            Validate(route, reservation);
            cancellationToken.ThrowIfCancellationRequested();

            await using var connection = (NpgsqlConnection)await connectionFactory.OpenAsync(route, cancellationToken)
                .ConfigureAwait(false);
            await using var transaction = await connection.BeginTransactionAsync(IsolationLevel.ReadCommitted,
                cancellationToken).ConfigureAwait(false);

            // Lock in the existing principal -> client -> key hierarchy. Serialize consumption
            // for one client, while unrelated clients can share the principal read lock.
            // FOR SHARE conflicts with non-key status/version updates as well as deletions.
            if (!await ExistsLockedAsync(connection, transaction, reservation, """
                SELECT 1 FROM identity_access.service_principals
                WHERE identity_scope_id = @scope AND application_key = @application
                  AND service_principal_id = @principal AND status = 2
                  AND row_version = @principal_version
                FOR SHARE;
                """, cancellationToken).ConfigureAwait(false))
                return false;

            if (!await ExistsLockedAsync(connection, transaction, reservation, """
                SELECT 1 FROM identity_access.service_client_registrations
                WHERE identity_scope_id = @scope AND application_key = @application
                  AND service_principal_id = @principal AND client_registration_id = @client
                  AND status = 2 AND row_version = @client_version
                FOR UPDATE;
                """, cancellationToken).ConfigureAwait(false))
                return false;

            if (!await ExistsLockedAsync(connection, transaction, reservation, """
                SELECT 1 FROM identity_access.service_client_keys
                WHERE identity_scope_id = @scope AND application_key = @application
                  AND service_principal_id = @principal AND client_registration_id = @client
                  AND key_id = @key AND status = 2 AND row_version = @key_version
                  AND public_key_sha256 = @fingerprint
                  AND not_before <= @issued AND expires_at >= @expires
                FOR SHARE;
                """, cancellationToken).ConfigureAwait(false))
                return false;

            // Use the database wall clock after acquiring the locks, not the transaction
            // start time or a caller-supplied current instant. An expired assertion cannot
            // be consumed merely because it entered a lock queue before expiry.
            await using var command = new NpgsqlCommand("""
                WITH admission_clock AS MATERIALIZED (SELECT clock_timestamp() AS instant)
                INSERT INTO identity_access.service_assertion_replay_receipts
                    (client_registration_id, assertion_id, identity_scope_id, application_key,
                     service_principal_id, key_id, principal_version, client_version, key_version,
                     issued_at, expires_at, consumed_at)
                SELECT @client, @assertion, @scope, @application, @principal, @key,
                       @principal_version, @client_version, @key_version, @issued, @expires, instant
                FROM admission_clock
                WHERE @not_before <= instant AND instant < @expires
                ON CONFLICT (client_registration_id, assertion_id) DO NOTHING
                RETURNING 1;
                """, connection, transaction);
            Bind(command, reservation);
            if (await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is not int)
                return false;

            // Guard against elapsed validity while the insert was waiting. The subsequent
            // token-issuance/use gate must also revalidate time and lifecycle independently.
            await using var fresh = new NpgsqlCommand("""
                WITH admission_clock AS MATERIALIZED (SELECT clock_timestamp() AS instant)
                SELECT @not_before <= instant AND instant < @expires FROM admission_clock;
                """, connection, transaction);
            fresh.Parameters.AddWithValue("not_before", reservation.EffectiveNotBefore);
            fresh.Parameters.AddWithValue("expires", reservation.ExpiresAt);
            if (await fresh.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is not true)
                return false;

            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return true;
        }

        private static async Task<bool> ExistsLockedAsync(NpgsqlConnection connection,
            NpgsqlTransaction transaction, ServiceAssertionReplayReservation reservation, string sql,
            CancellationToken cancellationToken)
        {
            await using var command = new NpgsqlCommand(sql, connection, transaction);
            Bind(command, reservation);
            return await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is int;
        }

        private static void Validate(ResolvedDatabaseRoute route, ServiceAssertionReplayReservation reservation)
        {
            ArgumentNullException.ThrowIfNull(reservation);
            ArgumentNullException.ThrowIfNull(reservation.Placement);
            PostgreSqlDirectoryGuard.EnsureScope(route, reservation.Placement.Principal.IdentityScopeId);
            if (route.Request.Application != reservation.Placement.Application)
                throw new InvalidOperationException("The replay reservation application does not match the resolved route.");

            PostgreSqlDirectoryGuard.EnsureVersion(reservation.PrincipalVersion);
            PostgreSqlDirectoryGuard.EnsureVersion(reservation.ClientVersion);
            PostgreSqlDirectoryGuard.EnsureVersion(reservation.KeyVersion);
            if (reservation.KeyId == Guid.Empty || reservation.AssertionId == Guid.Empty)
                throw new ArgumentException("Nonempty key and assertion identifiers are required.", nameof(reservation));
            var pin = reservation.PublicKeySha256;
            if (pin is null || pin.Length != 64 ||
                pin.Any(c => !((c >= '0' && c <= '9') || (c >= 'a' && c <= 'f'))))
                throw new ArgumentException("A canonical public-key fingerprint is required.", nameof(reservation));

            var issued = reservation.IssuedAt;
            var expires = reservation.ExpiresAt;
            var notBefore = reservation.EffectiveNotBefore;
            if (issued.Offset != TimeSpan.Zero || expires.Offset != TimeSpan.Zero || notBefore.Offset != TimeSpan.Zero ||
                issued == DateTimeOffset.MinValue || expires == DateTimeOffset.MaxValue ||
                issued.Ticks % TimeSpan.TicksPerSecond != 0 || expires.Ticks % TimeSpan.TicksPerSecond != 0 ||
                notBefore.Ticks % TimeSpan.TicksPerSecond != 0 || notBefore < issued || notBefore >= expires ||
                expires <= issued || expires - issued > TimeSpan.FromSeconds(120))
                throw new ArgumentException("A bounded UTC assertion interval is required.", nameof(reservation));
        }

        private static void Bind(NpgsqlCommand command, ServiceAssertionReplayReservation reservation)
        {
            var placement = reservation.Placement;
            command.Parameters.AddWithValue("scope", placement.Principal.IdentityScopeId);
            command.Parameters.AddWithValue("application", placement.Application.Value);
            command.Parameters.AddWithValue("principal", placement.Principal.ServicePrincipalId);
            command.Parameters.AddWithValue("client", placement.RegistrationId);
            command.Parameters.AddWithValue("key", reservation.KeyId);
            command.Parameters.AddWithValue("assertion", reservation.AssertionId);
            command.Parameters.AddWithValue("fingerprint", reservation.PublicKeySha256);
            command.Parameters.AddWithValue("issued", reservation.IssuedAt);
            command.Parameters.AddWithValue("not_before", reservation.EffectiveNotBefore);
            command.Parameters.AddWithValue("expires", reservation.ExpiresAt);
            command.Parameters.AddWithValue("principal_version", reservation.PrincipalVersion);
            command.Parameters.AddWithValue("client_version", reservation.ClientVersion);
            command.Parameters.AddWithValue("key_version", reservation.KeyVersion);
        }
    }
}
