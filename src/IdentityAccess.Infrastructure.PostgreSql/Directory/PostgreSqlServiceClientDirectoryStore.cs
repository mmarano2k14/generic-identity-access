using IdentityAccess.Application.Authentication;
using IdentityAccess.Application.Routing;
using IdentityAccess.Application.Storage;
using IdentityAccess.Domain;
using Npgsql;

namespace IdentityAccess.Infrastructure.PostgreSql.Directory
{
    /// <summary>
    /// Candidate service client/key directory. Requires the reviewed schema and a trusted public-key validator.
    /// Not registered in production DI. No authentication or administration authority is established here.
    /// </summary>
    internal sealed class PostgreSqlServiceClientDirectoryStore(
        IIdentityDatabaseConnectionFactory connectionFactory,
        IServiceClientPublicKeyValidator publicKeys) : IServiceClientDirectoryStore
    {
        public async Task<VersionedRecord<ServiceClientRegistration>?> GetClientAsync(
            ResolvedDatabaseRoute route, ServiceClientPlacement placement, CancellationToken cancellationToken)
        {
            EnsurePlacement(route, placement);
            await using var connection = (NpgsqlConnection)await connectionFactory.OpenAsync(route, cancellationToken)
                .ConfigureAwait(false);
            await using var command = new NpgsqlCommand("""
                SELECT status, row_version
                FROM identity_access.service_client_registrations
                WHERE identity_scope_id = @scope AND application_key = @application
                  AND service_principal_id = @principal AND client_registration_id = @client;
                """, connection);
            BindPlacement(command, placement);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                return null;

            return new VersionedRecord<ServiceClientRegistration>(
                new ServiceClientRegistration(placement.RegistrationId, placement.Principal, placement.Application,
                    (ServiceClientStatus)reader.GetInt16(0)), reader.GetInt64(1));
        }

        public async Task<long> CreateClientAsync(ResolvedDatabaseRoute route, ServiceClientPlacement placement,
            CancellationToken cancellationToken)
        {
            EnsurePlacement(route, placement);
            await using var connection = (NpgsqlConnection)await connectionFactory.OpenAsync(route, cancellationToken)
                .ConfigureAwait(false);
            await using var command = new NpgsqlCommand("""
                INSERT INTO identity_access.service_client_registrations
                    (identity_scope_id, application_key, service_principal_id, client_registration_id, status)
                VALUES (@scope, @application, @principal, @client, 1)
                RETURNING row_version;
                """, connection);
            BindPlacement(command, placement);
            return await ReadVersionAsync(command, cancellationToken).ConfigureAwait(false);
        }

        public async Task<long> TransitionClientAsync(ResolvedDatabaseRoute route, ServiceClientPlacement placement,
            ServiceClientStatus expectedStatus, ServiceClientStatus nextStatus, long expectedVersion,
            CancellationToken cancellationToken)
        {
            EnsurePlacement(route, placement);
            PostgreSqlDirectoryGuard.EnsureVersion(expectedVersion);
            if (!ServiceClientLifecycle.CanTransition(expectedStatus, nextStatus))
                throw new InvalidOperationException("The requested service client transition is not permitted.");

            await using var connection = (NpgsqlConnection)await connectionFactory.OpenAsync(route, cancellationToken)
                .ConfigureAwait(false);
            await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
            if (nextStatus == ServiceClientStatus.Active)
            {
                await RequireActivePrincipalAsync(connection, transaction, placement, cancellationToken).ConfigureAwait(false);
            }

            await using var command = new NpgsqlCommand("""
                UPDATE identity_access.service_client_registrations
                SET status = @next_status, row_version = row_version + 1, updated_at = transaction_timestamp()
                WHERE identity_scope_id = @scope AND application_key = @application
                  AND service_principal_id = @principal AND client_registration_id = @client
                  AND status = @expected_status AND row_version = @expected_version
                RETURNING row_version;
                """, connection, transaction);
            BindPlacement(command, placement);
            BindTransition(command, (short)expectedStatus, (short)nextStatus, expectedVersion);
            var version = await ReadVersionAsync(command, cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return version;
        }

        public async Task<(VersionedRecord<ServiceClientKeyRegistration> Record, byte[] PublicKeyDer)?> GetKeyAsync(
            ResolvedDatabaseRoute route, ServiceClientPlacement placement, Guid keyId,
            CancellationToken cancellationToken)
        {
            EnsurePlacement(route, placement);
            EnsureKeyId(keyId);
            await using var connection = (NpgsqlConnection)await connectionFactory.OpenAsync(route, cancellationToken)
                .ConfigureAwait(false);
            await using var command = new NpgsqlCommand("""
                SELECT public_key_der, public_key_sha256, not_before, expires_at, status, row_version
                FROM identity_access.service_client_keys
                WHERE identity_scope_id = @scope AND application_key = @application
                  AND service_principal_id = @principal AND client_registration_id = @client
                  AND key_id = @key;
                """, connection);
            BindPlacement(command, placement);
            command.Parameters.AddWithValue("key", keyId);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                return null;

            var registration = new ServiceClientKeyRegistration(placement.RegistrationId, placement.Principal,
                placement.Application, keyId, reader.GetString(1), reader.GetFieldValue<DateTimeOffset>(2),
                reader.GetFieldValue<DateTimeOffset>(3), (ServiceClientKeyStatus)reader.GetInt16(4));
            var publicKeyDer = reader.GetFieldValue<byte[]>(0);
            ValidateMaterial(registration, publicKeyDer);

            return (new VersionedRecord<ServiceClientKeyRegistration>(registration, reader.GetInt64(5)),
                (byte[])publicKeyDer.Clone());
        }

        public async Task<long> CreateKeyAsync(ResolvedDatabaseRoute route, ServiceClientPlacement placement,
            ServiceClientKeyRegistration registration, byte[] publicKeyDer, CancellationToken cancellationToken)
        {
            EnsurePlacement(route, placement);
            ArgumentNullException.ThrowIfNull(registration);
            ArgumentNullException.ThrowIfNull(publicKeyDer);
            if (registration.ClientRegistrationId != placement.RegistrationId ||
                registration.Principal != placement.Principal || registration.Application != placement.Application)
                throw new InvalidOperationException("The key registration does not match the client placement.");
            if (registration.Status != ServiceClientKeyStatus.Pending)
                throw new InvalidOperationException("A new service client key must be pending.");

            EnsureTimestamp(registration.NotBefore, nameof(registration.NotBefore));
            EnsureTimestamp(registration.ExpiresAt, nameof(registration.ExpiresAt));
            if (publicKeyDer.Length is < 1 or > 1024)
                throw new ArgumentException("Invalid public verification material length.", nameof(publicKeyDer));

            // Snapshot the caller's public bytes before any asynchronous work. The platform validator
            // must reject private/noncanonical encodings and validate the supplied fingerprint.
            var material = (byte[])publicKeyDer.Clone();
            ValidateMaterial(registration, material);

            await using var connection = (NpgsqlConnection)await connectionFactory.OpenAsync(route, cancellationToken)
                .ConfigureAwait(false);
            await using var command = new NpgsqlCommand("""
                INSERT INTO identity_access.service_client_keys
                    (identity_scope_id, application_key, service_principal_id, client_registration_id,
                     key_id, public_key_der, public_key_sha256, not_before, expires_at, status)
                VALUES (@scope, @application, @principal, @client, @key, @public_der,
                        @fingerprint, @not_before, @expires_at, 1)
                RETURNING row_version;
                """, connection);
            BindPlacement(command, placement);
            command.Parameters.AddWithValue("key", registration.KeyId);
            command.Parameters.AddWithValue("public_der", material);
            command.Parameters.AddWithValue("fingerprint", registration.PublicKeySha256);
            command.Parameters.AddWithValue("not_before", registration.NotBefore);
            command.Parameters.AddWithValue("expires_at", registration.ExpiresAt);
            return await ReadVersionAsync(command, cancellationToken).ConfigureAwait(false);
        }

        public async Task<long> TransitionKeyAsync(ResolvedDatabaseRoute route, ServiceClientPlacement placement,
            Guid keyId, ServiceClientKeyStatus expectedStatus, ServiceClientKeyStatus nextStatus,
            long expectedVersion, CancellationToken cancellationToken)
        {
            EnsurePlacement(route, placement);
            EnsureKeyId(keyId);
            PostgreSqlDirectoryGuard.EnsureVersion(expectedVersion);
            if (!ServiceClientLifecycle.CanTransitionKey(expectedStatus, nextStatus))
                throw new InvalidOperationException("The requested service client key transition is not permitted.");

            await using var connection = (NpgsqlConnection)await connectionFactory.OpenAsync(route, cancellationToken)
                .ConfigureAwait(false);
            await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
            if (nextStatus == ServiceClientKeyStatus.Active)
            {
                await RequireActivePrincipalAsync(connection, transaction, placement, cancellationToken).ConfigureAwait(false);
                await RequireActiveClientAsync(connection, transaction, placement, cancellationToken).ConfigureAwait(false);
            }

            await using var command = new NpgsqlCommand("""
                UPDATE identity_access.service_client_keys
                SET status = @next_status, row_version = row_version + 1, updated_at = transaction_timestamp()
                WHERE identity_scope_id = @scope AND application_key = @application
                  AND service_principal_id = @principal AND client_registration_id = @client AND key_id = @key
                  AND status = @expected_status AND row_version = @expected_version
                RETURNING row_version;
                """, connection, transaction);
            BindPlacement(command, placement);
            command.Parameters.AddWithValue("key", keyId);
            BindTransition(command, (short)expectedStatus, (short)nextStatus, expectedVersion);
            var version = await ReadVersionAsync(command, cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return version;
        }

        // Lock parents in principal -> client order. A concurrent suspension or retirement must
        // either precede the check (and reject activation) or wait until this mutation commits.
        private static async Task RequireActivePrincipalAsync(NpgsqlConnection connection,
            NpgsqlTransaction transaction, ServiceClientPlacement placement, CancellationToken cancellationToken)
        {
            await using var command = new NpgsqlCommand("""
                SELECT 1
                FROM identity_access.service_principals
                WHERE identity_scope_id = @scope AND application_key = @application
                  AND service_principal_id = @principal AND status = 2
                FOR SHARE;
                """, connection, transaction);
            command.Parameters.AddWithValue("scope", placement.Principal.IdentityScopeId);
            command.Parameters.AddWithValue("application", placement.Application.Value);
            command.Parameters.AddWithValue("principal", placement.Principal.ServicePrincipalId);
            if (await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is not int)
                throw new IdentityConcurrencyException();
        }

        private static async Task RequireActiveClientAsync(NpgsqlConnection connection,
            NpgsqlTransaction transaction, ServiceClientPlacement placement, CancellationToken cancellationToken)
        {
            await using var command = new NpgsqlCommand("""
                SELECT 1
                FROM identity_access.service_client_registrations
                WHERE identity_scope_id = @scope AND application_key = @application
                  AND service_principal_id = @principal AND client_registration_id = @client AND status = 2
                FOR SHARE;
                """, connection, transaction);
            BindPlacement(command, placement);
            if (await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is not int)
                throw new IdentityConcurrencyException();
        }

        private void ValidateMaterial(ServiceClientKeyRegistration registration, byte[] material)
        {
            var fingerprint = publicKeys.ValidateAndGetFingerprint(material);
            if (!string.Equals(fingerprint, registration.PublicKeySha256, StringComparison.Ordinal))
                throw new ArgumentException("Public verification material does not match the registration fingerprint.");
        }

        private static void EnsurePlacement(ResolvedDatabaseRoute route, ServiceClientPlacement placement)
        {
            ArgumentNullException.ThrowIfNull(placement);
            PostgreSqlDirectoryGuard.EnsureScope(route, placement.Principal.IdentityScopeId);
            if (route.Request.Application != placement.Application)
                throw new InvalidOperationException("The client application does not match the resolved database route.");
        }

        private static void EnsureKeyId(Guid keyId)
        {
            if (keyId == Guid.Empty)
                throw new ArgumentException("A key identifier is required.", nameof(keyId));
        }

        private static void EnsureTimestamp(DateTimeOffset timestamp, string name)
        {
            // PostgreSQL timestamptz stores microseconds. Reject lossy round trips and infinities.
            if (timestamp == DateTimeOffset.MinValue || timestamp == DateTimeOffset.MaxValue ||
                timestamp.Ticks % 10 != 0)
                throw new ArgumentOutOfRangeException(name, "A finite microsecond-precision timestamp is required.");
        }

        private static void BindPlacement(NpgsqlCommand command, ServiceClientPlacement placement)
        {
            command.Parameters.AddWithValue("scope", placement.Principal.IdentityScopeId);
            command.Parameters.AddWithValue("application", placement.Application.Value);
            command.Parameters.AddWithValue("principal", placement.Principal.ServicePrincipalId);
            command.Parameters.AddWithValue("client", placement.RegistrationId);
        }

        private static void BindTransition(NpgsqlCommand command, short expectedStatus, short nextStatus,
            long expectedVersion)
        {
            command.Parameters.AddWithValue("expected_status", expectedStatus);
            command.Parameters.AddWithValue("next_status", nextStatus);
            command.Parameters.AddWithValue("expected_version", expectedVersion);
        }

        private static async Task<long> ReadVersionAsync(NpgsqlCommand command, CancellationToken cancellationToken)
        {
            var result = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
            if (result is not long version || version <= 0)
                throw new IdentityConcurrencyException();

            return version;
        }
    }
}
