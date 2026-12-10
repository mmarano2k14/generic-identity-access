#if SERVICE_IDENTITY_NATIVE_QUALIFICATION
using System.Security.Cryptography;
using IdentityAccess.Application.Authentication;
using IdentityAccess.Application.Routing;
using IdentityAccess.Domain;
using IdentityAccess.Infrastructure.Authentication;
using IdentityAccess.Infrastructure.PostgreSql;
using IdentityAccess.Infrastructure.PostgreSql.Directory;
using Npgsql;

namespace IdentityAccess.Tests.PostgreSql
{
    /// <summary>Native storage qualification; input is trusted synthetic proof metadata, not live authentication.</summary>
    internal static class ServiceAssertionReplayNativeScenario
    {
        public static async Task RunAsync(ServicePrincipalQualificationConnectionFactory factory,
            ResolvedDatabaseRoute route, CancellationToken token)
        {
            var migrator = new PostgreSqlSchemaMigrator(factory);
            var before = await MigrationSnapshotAsync(factory, route, token);
            await migrator.MigrateWithStagedServiceReplayAsync(route, token);
            Assert.Equal(before, await MigrationSnapshotAsync(factory, route, token));
            await migrator.MigrateWithStagedServiceReplayAsync(route, token);
            Assert.Equal(before, await MigrationSnapshotAsync(factory, route, token));
            var earlier = await Assert.ThrowsAsync<PostgreSqlStorageException>(() =>
                migrator.MigrateWithStagedServiceClientsAsync(route, token));
            Assert.Equal(PostgreSqlStorageFailure.MigrationIntegrityViolation, earlier.Failure);

            await using var native = await factory.OpenNativeAsync(route, token);
            await using (var metadata = new NpgsqlCommand("""
                SELECT checksum FROM identity_access.schema_migrations
                WHERE version = 31 AND name = '0031_service_assertion_replay.sql';
                """, native))
            {
                Assert.Equal(PostgreSqlSchemaMigrator.LoadStagedServiceReplayMigration().Checksum,
                    (string?)await metadata.ExecuteScalarAsync(token));
            }

            var application = route.Request.Application;
            var principal = new ServicePrincipalReference(route.Request.IdentityScopeId, Guid.NewGuid());
            var placement = new ServiceClientPlacement(Guid.NewGuid(), principal, application);
            var principals = new PostgreSqlServicePrincipalDirectoryStore(factory);
            var directory = new PostgreSqlServiceClientDirectoryStore(factory, new RsaServiceClientPublicKeyValidator());
            await principals.CreateAsync(route, new ServicePrincipal(principal, application, "Replay fixture"), token);
            await principals.TransitionAsync(route, principal, ServicePrincipalStatus.Pending,
                ServicePrincipalStatus.Active, 1, token);
            await directory.CreateClientAsync(route, placement, token);
            await directory.TransitionClientAsync(route, placement, ServiceClientStatus.Pending,
                ServiceClientStatus.Active, 1, token);

            using var rsaA = RSA.Create(2048);
            using var rsaB = RSA.Create(2048);
            var now = await ClockAsync(native, token);
            var keyA = await AddKeyAsync(directory, route, placement, rsaA, now, token);
            var keyB = await AddKeyAsync(directory, route, placement, rsaB, now, token);
            var storeA = new PostgreSqlServiceAssertionReplayStore(factory);
            var storeB = new PostgreSqlServiceAssertionReplayStore(factory);

            var initial = Reservation(placement, keyA, now);
            var competitors = Enumerable.Range(0, 12)
                .Select(i => (i % 2 == 0 ? storeA : storeB).TryConsumeAsync(route, initial, token)).ToArray();
            var outcomes = await Task.WhenAll(competitors);
            Assert.Single(outcomes, accepted => accepted);
            Assert.Equal(1L, await ReceiptCountAsync(native, placement, token));

            // New store instances must observe the same durable exclusion; key rotation does not
            // partition assertion identity.
            var restarted = new PostgreSqlServiceAssertionReplayStore(factory);
            Assert.False(await restarted.TryConsumeAsync(route, initial, token));
            var rotated = initial with { KeyId = keyB.KeyId, PublicKeySha256 = keyB.PublicKeySha256 };
            Assert.False(await restarted.TryConsumeAsync(route, rotated, token));
            Assert.True(await restarted.TryConsumeAsync(route, rotated with { AssertionId = Guid.NewGuid() }, token));
            Assert.Equal(2L, await ReceiptCountAsync(native, placement, token));

            var fresh = Reservation(placement, keyA, await ClockAsync(native, token));
            Assert.False(await storeA.TryConsumeAsync(route, fresh with { KeyVersion = 1 }, token));
            Assert.False(await storeA.TryConsumeAsync(route, fresh with
                { PublicKeySha256 = new string(keyA.PublicKeySha256[0] == 'a' ? 'b' : 'a', 64) }, token));
            Assert.False(await storeA.TryConsumeAsync(route, fresh with { KeyId = Guid.NewGuid() }, token));
            Assert.False(await storeA.TryConsumeAsync(route, fresh with
                { IssuedAt = fresh.IssuedAt.AddSeconds(-120), ExpiresAt = fresh.IssuedAt }, token));
            Assert.False(await storeA.TryConsumeAsync(route, fresh with
                { IssuedAt = fresh.IssuedAt.AddSeconds(30), ExpiresAt = fresh.IssuedAt.AddSeconds(90) }, token));

            await principals.TransitionAsync(route, principal, ServicePrincipalStatus.Active,
                ServicePrincipalStatus.Suspended, 2, token);
            Assert.False(await storeA.TryConsumeAsync(route, fresh with { PrincipalVersion = 3 }, token));
            await principals.TransitionAsync(route, principal, ServicePrincipalStatus.Suspended,
                ServicePrincipalStatus.Active, 3, token);
            Assert.False(await storeA.TryConsumeAsync(route, fresh, token));
            fresh = fresh with { PrincipalVersion = 4 };

            await directory.TransitionClientAsync(route, placement, ServiceClientStatus.Active,
                ServiceClientStatus.Suspended, 2, token);
            Assert.False(await storeA.TryConsumeAsync(route, fresh with { ClientVersion = 3 }, token));
            await directory.TransitionClientAsync(route, placement, ServiceClientStatus.Suspended,
                ServiceClientStatus.Active, 3, token);
            Assert.False(await storeA.TryConsumeAsync(route, fresh, token));
            fresh = fresh with { ClientVersion = 4 };

            await directory.TransitionKeyAsync(route, placement, keyA.KeyId, ServiceClientKeyStatus.Active,
                ServiceClientKeyStatus.Revoked, 2, token);
            Assert.False(await storeA.TryConsumeAsync(route, fresh with { KeyVersion = 3 }, token));
            Assert.True(await storeA.TryConsumeAsync(route, fresh with
                { KeyId = keyB.KeyId, PublicKeySha256 = keyB.PublicKeySha256 }, token));
            Assert.Equal(3L, await ReceiptCountAsync(native, placement, token));

            foreach (var sql in new[]
            {
                "DELETE FROM identity_access.service_assertion_replay_receipts;",
                "UPDATE identity_access.service_assertion_replay_receipts SET assertion_id = assertion_id;",
                "TRUNCATE identity_access.service_assertion_replay_receipts;"
            })
            {
                await using var command = new NpgsqlCommand(sql, native);
                var refused = await Assert.ThrowsAsync<PostgresException>(() => command.ExecuteNonQueryAsync(token));
                Assert.Equal("55000", refused.SqlState);
            }
            Assert.Equal(3L, await ReceiptCountAsync(native, placement, token));
        }

        private static async Task<ServiceClientKeyRegistration> AddKeyAsync(
            PostgreSqlServiceClientDirectoryStore directory, ResolvedDatabaseRoute route,
            ServiceClientPlacement placement, RSA rsa, DateTimeOffset now, CancellationToken token)
        {
            var der = rsa.ExportSubjectPublicKeyInfo();
            var fingerprint = Convert.ToHexString(SHA256.HashData(der)).ToLowerInvariant();
            var key = new ServiceClientKeyRegistration(placement.RegistrationId, placement.Principal,
                placement.Application, Guid.NewGuid(), fingerprint, now.AddHours(-1), now.AddHours(1));
            await directory.CreateKeyAsync(route, placement, key, der, token);
            await directory.TransitionKeyAsync(route, placement, key.KeyId, ServiceClientKeyStatus.Pending,
                ServiceClientKeyStatus.Active, 1, token);
            return key;
        }

        private static ServiceAssertionReplayReservation Reservation(ServiceClientPlacement placement,
            ServiceClientKeyRegistration key, DateTimeOffset now) =>
            new(placement, key.KeyId, key.PublicKeySha256, Guid.NewGuid(), now.AddSeconds(-2),
                now.AddSeconds(110), 2, 2, 2);

        private static async Task<DateTimeOffset> ClockAsync(NpgsqlConnection connection, CancellationToken token)
        {
            await using var command = new NpgsqlCommand("SELECT date_trunc('second', clock_timestamp());", connection);
            var value = await command.ExecuteScalarAsync(token);
            return new DateTimeOffset((DateTime)(value ?? throw new InvalidOperationException("Missing database clock.")));
        }

        private static async Task<long> ReceiptCountAsync(NpgsqlConnection connection,
            ServiceClientPlacement placement, CancellationToken token)
        {
            await using var command = new NpgsqlCommand("""
                SELECT count(*) FROM identity_access.service_assertion_replay_receipts
                WHERE client_registration_id = @client;
                """, connection);
            command.Parameters.AddWithValue("client", placement.RegistrationId);
            return (long)(await command.ExecuteScalarAsync(token)
                ?? throw new InvalidOperationException("Missing receipt count."));
        }

        private static async Task<string> MigrationSnapshotAsync(ServicePrincipalQualificationConnectionFactory factory,
            ResolvedDatabaseRoute route, CancellationToken token)
        {
            await using var connection = await factory.OpenNativeAsync(route, token);
            await using var command = new NpgsqlCommand("""
                SELECT jsonb_agg(to_jsonb(m) ORDER BY version)::text
                FROM identity_access.schema_migrations AS m WHERE version <= 30;
                """, connection);
            return (string)(await command.ExecuteScalarAsync(token)
                ?? throw new InvalidOperationException("Missing historical migration metadata."));
        }
    }
}
#endif
