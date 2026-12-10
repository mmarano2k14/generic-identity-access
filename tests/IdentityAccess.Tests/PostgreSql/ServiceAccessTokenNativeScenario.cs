#if SERVICE_IDENTITY_NATIVE_QUALIFICATION
using System.Security.Cryptography;
using IdentityAccess.Application.Authentication;
using IdentityAccess.Application.Routing;
using IdentityAccess.Domain;
using IdentityAccess.Infrastructure.Authentication;
using IdentityAccess.Infrastructure.PostgreSql;
using IdentityAccess.Infrastructure.PostgreSql.Directory;
using IdentityAccess.Tests.Authentication;
using IdentityAccess.Tests.Authorization;
using Npgsql;

namespace IdentityAccess.Tests.PostgreSql
{
    /// <summary>Native staged token store qualification, not a public token endpoint or bearer validator.</summary>
    internal static class ServiceAccessTokenNativeScenario
    {
        private const string Issuer = "https://identity.example.test";

        public static async Task RunAsync(ServicePrincipalQualificationConnectionFactory factory,
            ResolvedDatabaseRoute route, CancellationToken token)
        {
            var migrator = new PostgreSqlSchemaMigrator(factory);
            await using var native = await factory.OpenNativeAsync(route, token);
            var historical = await HistoricalAsync(native, token);
            var receipts = await ReceiptSnapshotAsync(native, token);
            await migrator.MigrateWithStagedServiceTokensAsync(route, token);
            await migrator.MigrateWithStagedServiceTokensAsync(route, token);
            Assert.Equal(historical, await HistoricalAsync(native, token));
            Assert.Equal(receipts, await ReceiptSnapshotAsync(native, token));
            var earlier = await Assert.ThrowsAsync<PostgreSqlStorageException>(() =>
                migrator.MigrateWithStagedServiceReplayAsync(route, token));
            Assert.Equal(PostgreSqlStorageFailure.MigrationIntegrityViolation, earlier.Failure);
            await using (var version = new NpgsqlCommand("""
                SELECT checksum FROM identity_access.schema_migrations
                WHERE version = 32 AND name = '0032_service_access_tokens.sql';
                """, native))
            {
                Assert.Equal(PostgreSqlSchemaMigrator.LoadStagedServiceTokenMigration().Checksum,
                    (string?)await version.ExecuteScalarAsync(token));
            }

            var principal = new ServicePrincipalReference(route.Request.IdentityScopeId, Guid.NewGuid());
            var placement = new ServiceClientPlacement(Guid.NewGuid(), principal, route.Request.Application);
            var principals = new PostgreSqlServicePrincipalDirectoryStore(factory);
            var clients = new PostgreSqlServiceClientDirectoryStore(factory, new RsaServiceClientPublicKeyValidator());
            await principals.CreateAsync(route, new ServicePrincipal(principal, placement.Application,
                "Service token fixture"), token);
            await principals.TransitionAsync(route, principal, ServicePrincipalStatus.Pending,
                ServicePrincipalStatus.Active, 1, token);
            await clients.CreateClientAsync(route, placement, token);
            await clients.TransitionClientAsync(route, placement, ServiceClientStatus.Pending,
                ServiceClientStatus.Active, 1, token);

            using var rsa = RSA.Create(2048);
            var der = rsa.ExportSubjectPublicKeyInfo();
            var now = DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.ToUnixTimeSeconds());
            var key = new ServiceClientKeyRegistration(placement.RegistrationId, principal, placement.Application,
                Guid.NewGuid(), Convert.ToHexString(SHA256.HashData(der)).ToLowerInvariant(),
                now.AddHours(-1), now.AddHours(1));
            await clients.CreateKeyAsync(route, placement, key, der, token);
            await clients.TransitionKeyAsync(route, placement, key.KeyId, ServiceClientKeyStatus.Pending,
                ServiceClientKeyStatus.Active, 1, token);

            var oidc = new OidcOptions { Issuer = Issuer };
            var profile = new ServiceAccessTokenProfile(oidc);
            var inventory = ServiceClientInventorySnapshot.Create(Issuer, 1, [placement]);
            var authentication = new ServiceClientAuthenticationService(oidc, inventory, 1, inventory.Sha256,
                new ConfiguredAuthenticationClientRegistry([new AuthenticationClientRegistration(
                    "fixture-human", new ApplicationKey("human-app"), "login-context",
                    ["https://fixture.example.test/callback"])]),
                new ServicePrincipalTestRouteResolver(route), principals, clients,
                new PostgreSqlServiceAssertionReplayStore(factory), TimeProvider.System);

            async Task<ServiceAccessTokenCandidate> PrepareAsync(int assertionLifetimeSeconds = 100)
            {
                var issued = DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.ToUnixTimeSeconds());
                var assertion = ServiceAssertionTestSigner.Sign(rsa, key.KeyId, placement.ClientId, Issuer,
                    Guid.NewGuid(), issued.AddSeconds(-5), issued.AddSeconds(-2), issued.AddSeconds(assertionLifetimeSeconds));
                var admission = await authentication.TryAuthenticateAsync(placement.ClientId, assertion, token);
                Assert.NotNull(admission);
                var p = await principals.GetAsync(route, principal, token);
                var c = await clients.GetClientAsync(route, placement, token);
                var k = await clients.GetKeyAsync(route, placement, key.KeyId, token);
                Assert.True(k.HasValue);
                var candidate = ServiceAccessTokenCandidateFactory.Prepare(profile, admission,
                    p, c, k.GetValueOrDefault().Record, DateTimeOffset.UtcNow);
                Assert.NotNull(candidate);
                return candidate;
            }

            var first = await PrepareAsync();
            var storeA = new PostgreSqlServiceAccessTokenStore(factory);
            var storeB = new PostgreSqlServiceAccessTokenStore(factory);
            Assert.False(await storeA.TryIssueAsync(route, profile, first.Registration with
                { AssertionId = Guid.NewGuid() }, first.Material.Lookup.TokenSha256, token));
            Assert.False(await storeA.TryIssueAsync(route, profile, first.Registration with
                { PrincipalVersion = 1 }, first.Material.Lookup.TokenSha256, token));
            Assert.Equal(0L, await CountAsync(native, placement, token));

            // Distinct candidate IDs and digests compete for one consumed assertion.
            var attempts = Enumerable.Range(0, 12).Select(i =>
            {
                var candidate = new ServiceAccessTokenCandidate(first.Registration with { TokenId = Guid.NewGuid() },
                    CryptographicServiceAccessTokenService.CreateCandidate(placement.RegistrationId));
                return (Candidate: candidate, Task: (i % 2 == 0 ? storeA : storeB).TryIssueAsync(route,
                    profile, candidate.Registration, candidate.Material.Lookup.TokenSha256, token));
            }).ToArray();
            var outcomes = await Task.WhenAll(attempts.Select(a => a.Task));
            Assert.Single(outcomes, accepted => accepted);
            var winner = attempts[Array.IndexOf(outcomes, true)].Candidate;
            var digest = winner.Material.Lookup.TokenSha256;
            var registration = winner.Registration;
            Assert.Equal(1L, await CountAsync(native, placement, token));

            var restarted = new PostgreSqlServiceAccessTokenStore(factory);
            Assert.False(await restarted.TryIssueAsync(route, profile, first.Registration,
                first.Material.Lookup.TokenSha256, token));
            Assert.Equal(registration, await restarted.FindCurrentAsync(route, profile, placement, digest, token));
            Assert.Null(await restarted.FindCurrentAsync(route, profile, placement,
                new string(digest[0] == 'a' ? 'b' : 'a', 64), token));
            Assert.Null(await restarted.FindCurrentAsync(route,
                new ServiceAccessTokenProfile(oidc, "other-service-api"), placement, digest, token));
            Assert.Null(await restarted.FindCurrentAsync(route,
                new ServiceAccessTokenProfile(oidc, lifetimeSeconds: 30), placement, digest, token));

            var foreign = new ServiceClientPlacement(Guid.NewGuid(), principal, placement.Application);
            Assert.Null(await restarted.FindCurrentAsync(route, profile, foreign, digest, token));
            Assert.False(await restarted.TryRevokeAsync(route, foreign, registration.TokenId, token));
            Assert.NotNull(await restarted.FindCurrentAsync(route, profile, placement, digest, token));

            // Only the digest, coordinates and metadata are persisted, never the raw bearer.
            await using (var inspect = new NpgsqlCommand("""
                SELECT to_jsonb(t)::text FROM identity_access.service_access_tokens AS t
                WHERE token_id = @token;
                """, native))
            {
                inspect.Parameters.AddWithValue("token", registration.TokenId);
                var text = (string)(await inspect.ExecuteScalarAsync(token)
                    ?? throw new InvalidOperationException("Missing token registration."));
                Assert.Contains(digest, text, StringComparison.Ordinal);
                Assert.DoesNotContain(winner.Material.RevealBearer(), text, StringComparison.Ordinal);
            }

            var other = await PrepareAsync();
            Assert.True(await storeA.TryIssueAsync(route, profile, other.Registration,
                other.Material.Lookup.TokenSha256, token));
            var revoked = await Task.WhenAll(storeA.TryRevokeAsync(route, placement, registration.TokenId, token),
                storeB.TryRevokeAsync(route, placement, registration.TokenId, token));
            Assert.Single(revoked, value => value);
            Assert.Null(await restarted.FindCurrentAsync(route, profile, placement, digest, token));
            Assert.NotNull(await restarted.FindCurrentAsync(route, profile, placement,
                other.Material.Lookup.TokenSha256, token));
            Assert.False(await restarted.TryIssueAsync(route, profile, first.Registration,
                first.Material.Lookup.TokenSha256, token));

            // Short actual lifetime and expired receipt checks use real database time.
            var expiredReceipt = await PrepareAsync(12);
            var shortCandidate = await PrepareAsync();
            var shortened = shortCandidate.Registration with
                { ExpiresAt = shortCandidate.Registration.IssuedAt.AddSeconds(5) };
            Assert.True(await storeA.TryIssueAsync(route, profile, shortened,
                shortCandidate.Material.Lookup.TokenSha256, token));
            await Task.Delay(TimeSpan.FromSeconds(13), token);
            Assert.Null(await storeA.FindCurrentAsync(route, profile, placement,
                shortCandidate.Material.Lookup.TokenSha256, token));
            Assert.False(await storeA.TryIssueAsync(route, profile, expiredReceipt.Registration,
                expiredReceipt.Material.Lookup.TokenSha256, token));

            var stale = await PrepareAsync();
            await principals.TransitionAsync(route, principal, ServicePrincipalStatus.Active,
                ServicePrincipalStatus.Suspended, 2, token);
            Assert.Null(await restarted.FindCurrentAsync(route, profile, placement,
                other.Material.Lookup.TokenSha256, token));
            Assert.False(await restarted.TryIssueAsync(route, profile, stale.Registration,
                stale.Material.Lookup.TokenSha256, token));
            await principals.TransitionAsync(route, principal, ServicePrincipalStatus.Suspended,
                ServicePrincipalStatus.Active, 3, token);
            Assert.Null(await restarted.FindCurrentAsync(route, profile, placement,
                other.Material.Lookup.TokenSha256, token));
            Assert.False(await restarted.TryIssueAsync(route, profile, stale.Registration,
                stale.Material.Lookup.TokenSha256, token));

            var beforeClientSuspension = await PrepareAsync();
            Assert.True(await restarted.TryIssueAsync(route, profile, beforeClientSuspension.Registration,
                beforeClientSuspension.Material.Lookup.TokenSha256, token));
            await clients.TransitionClientAsync(route, placement, ServiceClientStatus.Active,
                ServiceClientStatus.Suspended, 2, token);
            Assert.Null(await restarted.FindCurrentAsync(route, profile, placement,
                beforeClientSuspension.Material.Lookup.TokenSha256, token));
            await clients.TransitionClientAsync(route, placement, ServiceClientStatus.Suspended,
                ServiceClientStatus.Active, 3, token);
            Assert.Null(await restarted.FindCurrentAsync(route, profile, placement,
                beforeClientSuspension.Material.Lookup.TokenSha256, token));

            var afterReactivation = await PrepareAsync();
            Assert.True(await restarted.TryIssueAsync(route, profile, afterReactivation.Registration,
                afterReactivation.Material.Lookup.TokenSha256, token));
            await clients.TransitionKeyAsync(route, placement, key.KeyId, ServiceClientKeyStatus.Active,
                ServiceClientKeyStatus.Revoked, 2, token);
            Assert.Null(await restarted.FindCurrentAsync(route, profile, placement,
                afterReactivation.Material.Lookup.TokenSha256, token));

            foreach (var sql in new[]
            {
                "DELETE FROM identity_access.service_access_tokens;",
                "UPDATE identity_access.service_access_tokens SET revoked_at = NULL WHERE revoked_at IS NOT NULL;",
                "UPDATE identity_access.service_access_tokens SET audience = 'other-service-api';",
                "TRUNCATE identity_access.service_access_tokens;"
            })
            {
                await using var command = new NpgsqlCommand(sql, native);
                var refused = await Assert.ThrowsAsync<PostgresException>(() => command.ExecuteNonQueryAsync(token));
                Assert.Equal("55000", refused.SqlState);
            }
            Assert.Equal(5L, await CountAsync(native, placement, token));
        }

        private static async Task<long> CountAsync(NpgsqlConnection connection,
            ServiceClientPlacement placement, CancellationToken token)
        {
            await using var command = new NpgsqlCommand("""
                SELECT count(*) FROM identity_access.service_access_tokens WHERE client_registration_id = @client;
                """, connection);
            command.Parameters.AddWithValue("client", placement.RegistrationId);
            return (long)(await command.ExecuteScalarAsync(token)
                ?? throw new InvalidOperationException("Missing token count."));
        }

        private static async Task<string> HistoricalAsync(NpgsqlConnection connection, CancellationToken token)
        {
            await using var command = new NpgsqlCommand("""
                SELECT jsonb_agg(to_jsonb(m) ORDER BY version)::text
                FROM identity_access.schema_migrations AS m WHERE version <= 31;
                """, connection);
            return (string)(await command.ExecuteScalarAsync(token)
                ?? throw new InvalidOperationException("Missing historical metadata."));
        }

        private static async Task<string> ReceiptSnapshotAsync(NpgsqlConnection connection, CancellationToken token)
        {
            await using var command = new NpgsqlCommand("""
                SELECT COALESCE(jsonb_agg(to_jsonb(r) ORDER BY client_registration_id, assertion_id), '[]')::text
                FROM identity_access.service_assertion_replay_receipts AS r;
                """, connection);
            return (string)(await command.ExecuteScalarAsync(token)
                ?? throw new InvalidOperationException("Missing receipt snapshot."));
        }
    }
}
#endif
