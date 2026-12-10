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
    /// Real signed assertion through internal bearer issuance and online authentication.
    /// Uses the already staged scratch database and test-only private keys.
    /// </summary>
    internal static class ServiceAccessTokenCompositionNativeScenario
    {
        private const string Issuer = "https://identity.example.test";

        public static async Task RunAsync(ServicePrincipalQualificationConnectionFactory factory,
            ResolvedDatabaseRoute route, CancellationToken token)
        {
            await using var native = await factory.OpenNativeAsync(route, token);
            var principal = new ServicePrincipalReference(route.Request.IdentityScopeId, Guid.NewGuid());
            var placement = new ServiceClientPlacement(Guid.NewGuid(), principal, route.Request.Application);
            var otherPlacement = new ServiceClientPlacement(Guid.NewGuid(), principal, route.Request.Application);
            var principals = new PostgreSqlServicePrincipalDirectoryStore(factory);
            var clients = new PostgreSqlServiceClientDirectoryStore(factory, new RsaServiceClientPublicKeyValidator());
            await principals.CreateAsync(route, new ServicePrincipal(principal, placement.Application,
                "Token composition fixture"), token);
            await principals.TransitionAsync(route, principal, ServicePrincipalStatus.Pending,
                ServicePrincipalStatus.Active, 1, token);
            await clients.CreateClientAsync(route, placement, token);
            await clients.TransitionClientAsync(route, placement, ServiceClientStatus.Pending,
                ServiceClientStatus.Active, 1, token);
            await clients.CreateClientAsync(route, otherPlacement, token);

            using var rsa = RSA.Create(2048);
            using var otherKey = RSA.Create(2048);
            var der = rsa.ExportSubjectPublicKeyInfo();
            var now = DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.ToUnixTimeSeconds());
            var key = new ServiceClientKeyRegistration(placement.RegistrationId, principal, placement.Application,
                Guid.NewGuid(), Convert.ToHexString(SHA256.HashData(der)).ToLowerInvariant(),
                now.AddHours(-1), now.AddHours(1));
            await clients.CreateKeyAsync(route, placement, key, der, token);
            await clients.TransitionKeyAsync(route, placement, key.KeyId, ServiceClientKeyStatus.Pending,
                ServiceClientKeyStatus.Active, 1, token);

            var options = new OidcOptions { Issuer = Issuer };
            var inventory = ServiceClientInventorySnapshot.Create(Issuer, 1, [placement, otherPlacement]);
            var humanClients = new ConfiguredAuthenticationClientRegistry([new AuthenticationClientRegistration(
                "fixture-human", new ApplicationKey("human-app"), "login-context",
                ["https://fixture.example.test/callback"])]);
            var durable = new PostgreSqlServiceAccessTokenStore(factory);

            ServiceAccessTokenService Service(IServiceAccessTokenStore? store = null,
                ServiceClientInventorySnapshot? snapshot = null,
                string audience = ServiceAccessTokenProfile.DefaultAudience)
            {
                var selected = snapshot ?? inventory;
                return new ServiceAccessTokenService(options, selected, selected.Revision, selected.Sha256,
                    humanClients, new ServicePrincipalTestRouteResolver(route),
                    new PostgreSqlServicePrincipalDirectoryStore(factory),
                    new PostgreSqlServiceClientDirectoryStore(factory, new RsaServiceClientPublicKeyValidator()),
                    new PostgreSqlServiceAssertionReplayStore(factory),
                    store ?? new PostgreSqlServiceAccessTokenStore(factory), TimeProvider.System, audience);
            }

            string Assertion(RSA? signer = null)
            {
                var time = DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.ToUnixTimeSeconds());
                return ServiceAssertionTestSigner.Sign(signer ?? rsa, key.KeyId, placement.ClientId, Issuer,
                    Guid.NewGuid(), time.AddSeconds(-5), time.AddSeconds(-2), time.AddSeconds(100));
            }

            var serviceA = Service();
            var serviceB = Service();
            Assert.Null(await serviceA.TryIssueAsync(placement.ClientId, Assertion(otherKey), token));
            Assert.Equal(0L, await CountAsync(native, placement, token));

            var assertion = Assertion();
            var attempts = Enumerable.Range(0, 12).Select(i => (i % 2 == 0 ? serviceA : serviceB)
                .TryIssueAsync(placement.ClientId, assertion, token)).ToArray();
            var results = await Task.WhenAll(attempts);
            var issued = Assert.Single(results.OfType<IssuedServiceAccessToken>());
            var bearer = issued.RevealBearer();
            Assert.Equal(1L, await CountAsync(native, placement, token));
            Assert.Null(await Service().TryIssueAsync(placement.ClientId, assertion, token));

            // A new service object must resolve the same durable token; each use consults PostgreSQL.
            var restarted = Service();
            var authenticated = await restarted.TryAuthenticateAsync(bearer, token);
            Assert.NotNull(authenticated);
            Assert.Equal(principal, authenticated.Principal);
            Assert.Equal(placement.Application, authenticated.Application);
            Assert.Equal(issued.TokenId, authenticated.TokenId);
            Assert.Equal(2L, authenticated.Registration.PrincipalVersion);
            Assert.Same(route, authenticated.Route);
            Assert.NotNull(await serviceB.TryAuthenticateAsync(bearer, token));
            Assert.Null(await Service(audience: "other-service-api").TryAuthenticateAsync(bearer, token));

            var different = CryptographicServiceAccessTokenService.CreateCandidate(placement.RegistrationId).RevealBearer();
            Assert.Null(await serviceA.TryAuthenticateAsync(different, token));
            var otherHint = "sat1_" + otherPlacement.RegistrationId.ToString("N") + bearer[37..];
            Assert.Null(await serviceA.TryAuthenticateAsync(otherHint, token));
            Assert.Null(await serviceA.TryAuthenticateAsync("eyJhbGciOiJSUzI1NiJ9.e30.c2ln", token));
            Assert.Null(await serviceA.TryAuthenticateAsync(OidcBase64Url.Encode(RandomNumberGenerator.GetBytes(32)), token));

            var nextInventory = ServiceClientInventorySnapshot.Create(Issuer, 2,
                [placement, otherPlacement], inventory);
            var afterInventory = await Service(snapshot: nextInventory).TryAuthenticateAsync(bearer, token);
            Assert.NotNull(afterInventory);
            Assert.Equal(1L, afterInventory.Registration.InventoryRevision);
            Assert.Equal(2L, afterInventory.CurrentInventoryRevision);

            var second = await serviceB.TryIssueAsync(placement.ClientId, Assertion(), token);
            Assert.NotNull(second);
            Assert.Equal(2L, await CountAsync(native, placement, token));
            Assert.True(await durable.TryRevokeAsync(route, placement, issued.TokenId, token));
            Assert.Null(await serviceA.TryAuthenticateAsync(bearer, token));
            Assert.NotNull(await restarted.TryAuthenticateAsync(second.RevealBearer(), token));

            // A committed registration whose response is lost must never return a bearer.
            var lostResponse = new ServiceAccessTokenNativeStoreGate(durable, async (resolved, profile, record, digest, ct) =>
            {
                Assert.True(await durable.TryIssueAsync(resolved, profile, record, digest, ct));
                throw new TimeoutException("Simulated committed token response loss.");
            });
            var uncertain = Assertion();
            await Assert.ThrowsAsync<TimeoutException>(() => Service(lostResponse)
                .TryIssueAsync(placement.ClientId, uncertain, token));
            Assert.Equal(3L, await CountAsync(native, placement, token));
            Assert.Null(await Service().TryIssueAsync(placement.ClientId, uncertain, token));

            // A revocation after commit but before the required current readback withholds material.
            var revokedBeforeReadback = new ServiceAccessTokenNativeStoreGate(durable,
                async (resolved, profile, record, digest, ct) =>
                {
                    Assert.True(await durable.TryIssueAsync(resolved, profile, record, digest, ct));
                    Assert.True(await durable.TryRevokeAsync(resolved, record.Placement, record.TokenId, ct));
                    return true;
                });
            Assert.Null(await Service(revokedBeforeReadback).TryIssueAsync(placement.ClientId, Assertion(), token));
            Assert.Equal(4L, await CountAsync(native, placement, token));

            using (var cancelled = CancellationTokenSource.CreateLinkedTokenSource(token))
            {
                var cancelledAfterCommit = new ServiceAccessTokenNativeStoreGate(durable,
                    async (resolved, profile, record, digest, ct) =>
                    {
                        Assert.True(await durable.TryIssueAsync(resolved, profile, record, digest, ct));
                        cancelled.Cancel();
                        return true;
                    });
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Service(cancelledAfterCommit)
                    .TryIssueAsync(placement.ClientId, Assertion(), cancelled.Token));
            }
            Assert.Equal(5L, await CountAsync(native, placement, token));

            await principals.TransitionAsync(route, principal, ServicePrincipalStatus.Active,
                ServicePrincipalStatus.Suspended, 2, token);
            Assert.Null(await serviceA.TryAuthenticateAsync(second.RevealBearer(), token));
            Assert.Null(await serviceA.TryIssueAsync(placement.ClientId, Assertion(), token));
            await principals.TransitionAsync(route, principal, ServicePrincipalStatus.Suspended,
                ServicePrincipalStatus.Active, 3, token);
            Assert.Null(await serviceA.TryAuthenticateAsync(second.RevealBearer(), token));

            var fresh = await serviceB.TryIssueAsync(placement.ClientId, Assertion(), token);
            Assert.NotNull(fresh);
            var current = await restarted.TryAuthenticateAsync(fresh.RevealBearer(), token);
            Assert.NotNull(current);
            Assert.Equal(4L, current.Registration.PrincipalVersion);
            await clients.TransitionKeyAsync(route, placement, key.KeyId, ServiceClientKeyStatus.Active,
                ServiceClientKeyStatus.Revoked, 2, token);
            Assert.Null(await restarted.TryAuthenticateAsync(fresh.RevealBearer(), token));
            Assert.Null(await restarted.TryIssueAsync(placement.ClientId, Assertion(), token));
            Assert.Equal(6L, await CountAsync(native, placement, token));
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
    }
}
#endif
