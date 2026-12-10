#if SERVICE_IDENTITY_NATIVE_QUALIFICATION
using System.Security.Cryptography;
using IdentityAccess.Application.Authentication;
using IdentityAccess.Application.Routing;
using IdentityAccess.Domain;
using IdentityAccess.Infrastructure.Authentication;
using IdentityAccess.Infrastructure.PostgreSql.Directory;
using IdentityAccess.Tests.Authentication;
using IdentityAccess.Tests.Authorization;
using Npgsql;

namespace IdentityAccess.Tests.PostgreSql
{
    /// <summary>
    /// Real signed assertion to durable admission, against the staged scratch schema.
    /// No HTTP endpoint, production activation or access token is involved.
    /// </summary>
    internal static class ServiceAuthenticationNativeScenario
    {
        private const string Issuer = "https://identity.example.test";

        public static async Task RunAsync(ServicePrincipalQualificationConnectionFactory factory,
            ResolvedDatabaseRoute route, CancellationToken token)
        {
            await using var native = await factory.OpenNativeAsync(route, token);
            var principal = new ServicePrincipalReference(route.Request.IdentityScopeId, Guid.NewGuid());
            var placement = new ServiceClientPlacement(Guid.NewGuid(), principal, route.Request.Application);
            var principals = new PostgreSqlServicePrincipalDirectoryStore(factory);
            var directory = new PostgreSqlServiceClientDirectoryStore(factory, new RsaServiceClientPublicKeyValidator());
            await principals.CreateAsync(route, new ServicePrincipal(principal, placement.Application,
                "Authentication fixture"), token);
            await principals.TransitionAsync(route, principal, ServicePrincipalStatus.Pending,
                ServicePrincipalStatus.Active, 1, token);
            await directory.CreateClientAsync(route, placement, token);
            await directory.TransitionClientAsync(route, placement, ServiceClientStatus.Pending,
                ServiceClientStatus.Active, 1, token);

            using var rsaA = RSA.Create(2048);
            using var rsaB = RSA.Create(2048);
            using var unregistered = RSA.Create(2048);
            var now = await ClockAsync(native, token);
            var keyA = await AddKeyAsync(directory, route, placement, rsaA, now, token);
            var keyB = await AddKeyAsync(directory, route, placement, rsaB, now, token);
            var inventory = ServiceClientInventorySnapshot.Create(Issuer, 1, [placement]);
            var expectedPin = inventory.Sha256; // trusted publication fixture, not request data
            var humanClients = new ConfiguredAuthenticationClientRegistry([new AuthenticationClientRegistration(
                "fixture-human", new ApplicationKey("human-app"), "login-context",
                ["https://fixture.example.test/callback"])]);

            ServiceClientAuthenticationService Service(IServiceAssertionReplayStore? replay = null,
                TimeProvider? clock = null) => new(new OidcOptions { Issuer = Issuer }, inventory, 1,
                expectedPin, humanClients, new ServicePrincipalTestRouteResolver(route),
                new PostgreSqlServicePrincipalDirectoryStore(factory),
                new PostgreSqlServiceClientDirectoryStore(factory, new RsaServiceClientPublicKeyValidator()),
                replay ?? new PostgreSqlServiceAssertionReplayStore(factory), clock ?? TimeProvider.System);

            string Signed(RSA key, Guid keyId, Guid assertionId, DateTimeOffset time, string issuer = Issuer) =>
                ServiceAssertionTestSigner.Sign(key, keyId, placement.ClientId, issuer, assertionId,
                    time.AddSeconds(-5), time.AddSeconds(-2), time.AddSeconds(100));

            var serviceA = Service();
            var serviceB = Service();
            var jti = Guid.NewGuid();
            var assertion = Signed(rsaA, keyA.KeyId, jti, await ClockAsync(native, token));
            var invalidSignature = Signed(unregistered, keyA.KeyId, jti, await ClockAsync(native, token));
            var invalidAudience = Signed(rsaA, keyA.KeyId, jti, await ClockAsync(native, token),
                "https://other.example.test");
            Assert.Null(await serviceA.TryAuthenticateAsync(placement.ClientId, invalidSignature, token));
            Assert.Null(await serviceA.TryAuthenticateAsync(placement.ClientId, invalidAudience, token));
            Assert.Null(await serviceA.TryAuthenticateAsync("svc-" + Guid.NewGuid().ToString("N"), assertion, token));
            Assert.Equal(0L, await ReceiptCountAsync(native, placement, token));

            var attempts = Enumerable.Range(0, 12).Select(i => (i % 2 == 0 ? serviceA : serviceB)
                .TryAuthenticateAsync(placement.ClientId, assertion, token)).ToArray();
            var results = await Task.WhenAll(attempts);
            var accepted = Assert.Single(results.OfType<ServiceAuthenticationAdmission>());
            Assert.Equal(placement, accepted.Placement);
            Assert.Equal(jti, accepted.AssertionId);
            Assert.Equal(keyA.KeyId, accepted.KeyId);
            Assert.Equal(2L, accepted.PrincipalVersion);
            Assert.Equal(2L, accepted.ClientVersion);
            Assert.Equal(2L, accepted.KeyVersion);
            Assert.Same(route, accepted.Route);
            Assert.Equal(1L, await ReceiptCountAsync(native, placement, token));

            // The same assertion identity is excluded after a new service instance or key rotation.
            Assert.Null(await Service().TryAuthenticateAsync(placement.ClientId, assertion, token));
            Assert.Null(await serviceB.TryAuthenticateAsync(placement.ClientId,
                Signed(rsaB, keyB.KeyId, jti, await ClockAsync(native, token)), token));
            Assert.NotNull(await serviceB.TryAuthenticateAsync(placement.ClientId,
                Signed(rsaB, keyB.KeyId, Guid.NewGuid(), await ClockAsync(native, token)), token));
            Assert.Equal(2L, await ReceiptCountAsync(native, placement, token));

            // A deliberately advanced application clock must not bypass the database's nbf check.
            now = await ClockAsync(native, token);
            var futureNbf = now.AddSeconds(80);
            var future = ServiceAssertionTestSigner.Sign(rsaA, keyA.KeyId, placement.ClientId, Issuer,
                Guid.NewGuid(), now.AddSeconds(-2), futureNbf, now.AddSeconds(110));
            Assert.Null(await Service(clock: new ServiceAuthenticationNativeClock(futureNbf))
                .TryAuthenticateAsync(placement.ClientId, future, token));
            Assert.Equal(2L, await ReceiptCountAsync(native, placement, token));

            // Deterministic lifecycle change after proof verification and before the real transaction.
            var durable = new PostgreSqlServiceAssertionReplayStore(factory);
            var suspendedBeforeCommit = new ServiceAuthenticationNativeReplayGate(async (resolved, reservation, ct) =>
            {
                Assert.Equal(2L, reservation.PrincipalVersion);
                await principals.TransitionAsync(resolved, principal, ServicePrincipalStatus.Active,
                    ServicePrincipalStatus.Suspended, 2, ct);
                return await durable.TryConsumeAsync(resolved, reservation, ct);
            });
            var duringSuspension = Signed(rsaA, keyA.KeyId, Guid.NewGuid(), await ClockAsync(native, token));
            Assert.Null(await Service(suspendedBeforeCommit).TryAuthenticateAsync(placement.ClientId,
                duringSuspension, token));
            Assert.Null(await serviceA.TryAuthenticateAsync(placement.ClientId, duringSuspension, token));
            Assert.Equal(2L, await ReceiptCountAsync(native, placement, token));
            await principals.TransitionAsync(route, principal, ServicePrincipalStatus.Suspended,
                ServicePrincipalStatus.Active, 3, token);
            var current = await serviceA.TryAuthenticateAsync(placement.ClientId, duringSuspension, token);
            Assert.NotNull(current);
            Assert.Equal(4L, current.PrincipalVersion);
            Assert.Equal(3L, await ReceiptCountAsync(native, placement, token));

            // Simulate loss of a successful response after a real durable commit. The caller
            // receives no admission, and a later request cannot reconsume that assertion.
            var lostResponse = new ServiceAuthenticationNativeReplayGate(async (resolved, reservation, ct) =>
            {
                Assert.True(await durable.TryConsumeAsync(resolved, reservation, ct));
                throw new TimeoutException("Simulated committed response loss.");
            });
            var uncertain = Signed(rsaB, keyB.KeyId, Guid.NewGuid(), await ClockAsync(native, token));
            await Assert.ThrowsAsync<TimeoutException>(() => Service(lostResponse)
                .TryAuthenticateAsync(placement.ClientId, uncertain, token));
            Assert.Equal(4L, await ReceiptCountAsync(native, placement, token));
            Assert.Null(await Service().TryAuthenticateAsync(placement.ClientId, uncertain, token));

            await directory.TransitionKeyAsync(route, placement, keyA.KeyId, ServiceClientKeyStatus.Active,
                ServiceClientKeyStatus.Revoked, 2, token);
            Assert.Null(await serviceA.TryAuthenticateAsync(placement.ClientId,
                Signed(rsaA, keyA.KeyId, Guid.NewGuid(), await ClockAsync(native, token)), token));
            Assert.Equal(4L, await ReceiptCountAsync(native, placement, token));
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
    }
}
#endif
