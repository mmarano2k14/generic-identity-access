using System.Security.Cryptography;
using System.Text.Json;
using IdentityAccess.Application.Authentication;
using IdentityAccess.Application.Routing;
using IdentityAccess.Domain;
using IdentityAccess.Infrastructure.Authentication;

namespace IdentityAccess.Tests.Authentication
{
    public sealed class ServiceAccessTokenServiceTests
    {
        private static ServiceAccessTokenService Service(ServiceAuthenticationTestFixture f,
            ServiceAccessTokenCompositionTestStore store, string? pin = null,
            string audience = ServiceAccessTokenProfile.DefaultAudience,
            ServiceClientInventorySnapshot? inventory = null)
        {
            var snapshot = inventory ?? f.Inventory;
            return new ServiceAccessTokenService(new OidcOptions { Issuer = ServiceAuthenticationTestFixture.Issuer },
                snapshot, snapshot.Revision, pin ?? snapshot.Sha256,
                new ConfiguredAuthenticationClientRegistry([new AuthenticationClientRegistration(
                    "fixture-human", new ApplicationKey("human-app"), "login-context",
                    ["https://fixture.example.test/callback"])]), f, f, f, f, store, f, audience);
        }

        private static async Task<IssuedServiceAccessToken> IssueAsync(ServiceAuthenticationTestFixture f,
            ServiceAccessTokenCompositionTestStore store)
        {
            var result = await Service(f, store).TryIssueAsync(f.Placement.ClientId, f.Assertion(),
                TestContext.Current.CancellationToken);
            Assert.NotNull(result);
            return result;
        }

        [Fact]
        public async Task Bearer_is_released_only_after_commit_and_exact_current_readback()
        {
            using var f = new ServiceAuthenticationTestFixture();
            var store = new ServiceAccessTokenCompositionTestStore();
            var issued = await IssueAsync(f, store);
            var record = Assert.IsType<ServiceAccessTokenRegistration>(store.Registration);
            var lookup = CryptographicServiceAccessTokenService.ReadLookup(issued.RevealBearer());
            Assert.NotNull(lookup);
            Assert.Equal(store.Digest, lookup.TokenSha256);
            Assert.Equal(record.TokenId, issued.TokenId);
            Assert.Equal(record.ExpiresAt, issued.ExpiresAt);
            Assert.Equal(f.AssertionId, record.AssertionId);
            Assert.Equal(f.Inventory.Sha256, record.InventorySha256);
            Assert.Equal(1, f.RouteCalls);
            Assert.Equal(6, f.ReadCalls);
            Assert.Equal(1, f.ReplayCalls);
            Assert.Equal(1, store.IssueCalls);
            Assert.Equal(1, store.LookupCalls);
            Assert.All(store.Routes, route => Assert.Same(f.Route, route));
            Assert.All(f.ObservedRoutes, route => Assert.Same(f.Route, route));
            Assert.Equal("IssuedServiceAccessToken [redacted]", issued.ToString());
            Assert.Equal("{}", JsonSerializer.Serialize(issued));
        }

        [Fact]
        public async Task Each_use_performs_a_fresh_lookup_and_returns_only_typed_service_identity()
        {
            using var f = new ServiceAuthenticationTestFixture();
            var store = new ServiceAccessTokenCompositionTestStore();
            var issued = await IssueAsync(f, store);
            var service = Service(f, store);
            var first = await service.TryAuthenticateAsync(issued.RevealBearer(), TestContext.Current.CancellationToken);
            var second = await service.TryAuthenticateAsync(issued.RevealBearer(), TestContext.Current.CancellationToken);
            Assert.NotNull(first);
            Assert.NotNull(second);
            Assert.Equal(f.Placement.Principal, first.Principal);
            Assert.Equal(f.Placement.Application, first.Application);
            Assert.Equal(issued.TokenId, first.TokenId);
            Assert.Equal(f.Inventory.Revision, first.CurrentInventoryRevision);
            Assert.Same(f.Route, first.Route);
            Assert.Equal(first.Registration, second.Registration);
            Assert.Equal(3, store.LookupCalls);
            Assert.Equal(3, f.RouteCalls);
            Assert.Equal(1, store.IssueCalls);
            Assert.Equal(1, f.ReplayCalls);
            Assert.Equal("AuthenticatedServiceTokenContext [server-only identity]", first.ToString());
        }

        [Theory]
        [InlineData("pin")]
        [InlineData("human-audience")]
        public void Invalid_server_configuration_is_refused(string variant)
        {
            using var f = new ServiceAuthenticationTestFixture();
            var store = new ServiceAccessTokenCompositionTestStore();
            if (variant == "pin")
                Assert.Throws<InvalidOperationException>(() => Service(f, store, pin: new string('0', 64)));
            else
                Assert.Throws<ArgumentException>(() => Service(f, store, audience: "identity-access-api"));
            Assert.Equal(0, f.RouteCalls);
            Assert.Equal(0, store.IssueCalls);
        }

        [Theory]
        [InlineData("unknown-client")]
        [InlineData("bad-signature")]
        [InlineData("malformed")]
        [InlineData("replay")]
        [InlineData("stale-principal")]
        [InlineData("stale-client")]
        [InlineData("stale-key")]
        [InlineData("expired-admission")]
        public async Task Failed_or_stale_signed_admission_never_reaches_token_issuance(string variant)
        {
            using var f = new ServiceAuthenticationTestFixture();
            using var other = RSA.Create(2048);
            var store = new ServiceAccessTokenCompositionTestStore();
            if (variant == "replay")
                f.ConsumeResult = false;
            if (variant == "stale-principal")
                f.AfterConsume = () => f.Principal = f.Principal! with { Version = f.Principal!.Version + 1 };
            if (variant == "stale-client")
                f.AfterConsume = () => f.Client = f.Client! with { Version = f.Client!.Version + 1 };
            if (variant == "stale-key")
                f.AfterConsume = () => f.Key = f.Key! with { Version = f.Key!.Version + 1 };
            if (variant == "expired-admission")
                f.AfterConsume = () => f.Now = f.Now.AddSeconds(60);

            var assertion = variant == "malformed" ? "invalid" :
                f.Assertion(key: variant == "bad-signature" ? other : null);
            var clientId = variant == "unknown-client" ? "svc-" + Guid.NewGuid().ToString("N") : f.Placement.ClientId;
            Assert.Null(await Service(f, store).TryIssueAsync(clientId, assertion, TestContext.Current.CancellationToken));
            Assert.Equal(0, store.IssueCalls);
            Assert.Equal(0, store.LookupCalls);
        }

        [Theory]
        [InlineData("rejected-commit")]
        [InlineData("missing-readback")]
        [InlineData("expired-after-commit")]
        [InlineData("clock-regression")]
        [InlineData("expired-after-readback")]
        public async Task Confirmed_registration_is_not_enough_to_release_a_bearer(string variant)
        {
            using var f = new ServiceAuthenticationTestFixture();
            var store = new ServiceAccessTokenCompositionTestStore();
            if (variant == "rejected-commit")
                store.IssueResult = false;
            if (variant == "missing-readback")
                store.SuppressLookup = true;
            if (variant == "expired-after-commit")
                store.AfterIssue = () => f.Now = f.Now.AddSeconds(60);
            if (variant == "clock-regression")
                store.AfterIssue = () => f.Now = f.Now.AddSeconds(-1);
            if (variant == "expired-after-readback")
                store.AfterLookup = () => f.Now = f.Now.AddSeconds(60);

            Assert.Null(await Service(f, store).TryIssueAsync(f.Placement.ClientId, f.Assertion(),
                TestContext.Current.CancellationToken));
            Assert.Equal(1, store.IssueCalls);
        }

        [Theory]
        [InlineData("commit")]
        [InlineData("readback")]
        public async Task Technical_failure_never_reveals_a_bearer(string variant)
        {
            using var f = new ServiceAuthenticationTestFixture();
            var store = new ServiceAccessTokenCompositionTestStore();
            if (variant == "commit")
                store.IssueFailure = new TimeoutException("Fixture commit uncertainty");
            else
                store.LookupFailure = new TimeoutException("Fixture readback unavailable");
            await Assert.ThrowsAsync<TimeoutException>(() => Service(f, store).TryIssueAsync(
                f.Placement.ClientId, f.Assertion(), TestContext.Current.CancellationToken));
            Assert.Equal(1, store.IssueCalls);
        }

        [Fact]
        public async Task Inconsistent_committed_readback_is_a_technical_failure()
        {
            using var f = new ServiceAuthenticationTestFixture();
            var store = new ServiceAccessTokenCompositionTestStore
            {
                OverrideLookup = value => value with { TokenId = Guid.NewGuid() }
            };
            await Assert.ThrowsAsync<InvalidOperationException>(() => Service(f, store).TryIssueAsync(
                f.Placement.ClientId, f.Assertion(), TestContext.Current.CancellationToken));
        }

        [Theory]
        [InlineData("before")]
        [InlineData("commit")]
        [InlineData("readback")]
        public async Task Cancellation_cannot_release_a_bearer(string variant)
        {
            using var f = new ServiceAuthenticationTestFixture();
            using var cts = new CancellationTokenSource();
            var store = new ServiceAccessTokenCompositionTestStore();
            if (variant == "before")
                cts.Cancel();
            if (variant == "commit")
                store.AfterIssue = cts.Cancel;
            if (variant == "readback")
                store.AfterLookup = cts.Cancel;
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                Service(f, store).TryIssueAsync(f.Placement.ClientId, f.Assertion(), cts.Token));
            Assert.Equal(variant == "before" ? 0 : 1, store.IssueCalls);
        }

        [Theory]
        [InlineData("null")]
        [InlineData("malformed")]
        [InlineData("human-jwt")]
        [InlineData("human-session")]
        [InlineData("unknown-client")]
        public async Task Nonservice_or_unknown_credentials_never_reach_token_lookup(string variant)
        {
            using var f = new ServiceAuthenticationTestFixture();
            var store = new ServiceAccessTokenCompositionTestStore();
            var bearer = variant switch
            {
                "null" => null,
                "malformed" => "invalid",
                "human-jwt" => "eyJhbGciOiJSUzI1NiJ9.e30.c2ln",
                "human-session" => OidcBase64Url.Encode(RandomNumberGenerator.GetBytes(32)),
                _ => CryptographicServiceAccessTokenService.CreateCandidate(Guid.NewGuid()).RevealBearer()
            };
            Assert.Null(await Service(f, store).TryAuthenticateAsync(bearer, TestContext.Current.CancellationToken));
            Assert.Equal(0, f.RouteCalls);
            Assert.Equal(0, store.LookupCalls);
        }

        [Theory]
        [InlineData("unknown-token")]
        [InlineData("revoked")]
        [InlineData("expired")]
        [InlineData("clock-regression")]
        [InlineData("future-inventory")]
        [InlineData("conflicting-pin")]
        public async Task Online_rejection_never_produces_an_authenticated_context(string variant)
        {
            using var f = new ServiceAuthenticationTestFixture();
            var store = new ServiceAccessTokenCompositionTestStore();
            var issued = await IssueAsync(f, store);
            var bearer = issued.RevealBearer();
            if (variant == "unknown-token")
                bearer = CryptographicServiceAccessTokenService.CreateCandidate(f.Placement.RegistrationId).RevealBearer();
            if (variant == "revoked")
                Assert.True(await store.TryRevokeAsync(f.Route, f.Placement, issued.TokenId,
                    TestContext.Current.CancellationToken));
            if (variant == "expired")
                f.Now = issued.ExpiresAt;
            if (variant == "clock-regression")
                f.Now = f.Now.AddTicks(-1);
            if (variant == "future-inventory")
                store.OverrideLookup = value => value with { InventoryRevision = 2 };
            if (variant == "conflicting-pin")
                store.OverrideLookup = value => value with { InventorySha256 = new string('0', 64) };
            Assert.Null(await Service(f, store).TryAuthenticateAsync(bearer, TestContext.Current.CancellationToken));
            Assert.Equal(2, store.LookupCalls);
        }

        [Theory]
        [InlineData("placement")]
        [InlineData("audience")]
        [InlineData("issuer")]
        [InlineData("version")]
        [InlineData("lifetime")]
        public async Task Inconsistent_online_storage_metadata_fails_closed(string variant)
        {
            using var f = new ServiceAuthenticationTestFixture();
            var store = new ServiceAccessTokenCompositionTestStore();
            var issued = await IssueAsync(f, store);
            store.OverrideLookup = value => variant switch
            {
                "placement" => value with { Placement = new ServiceClientPlacement(Guid.NewGuid(),
                    f.Placement.Principal, f.Placement.Application) },
                "audience" => value with { Audience = "identity-access-api" },
                "issuer" => value with { Issuer = "https://other.example.test" },
                "version" => value with { KeyVersion = 0 },
                _ => value with { ExpiresAt = value.IssuedAt.AddSeconds(301) }
            };
            await Assert.ThrowsAsync<InvalidOperationException>(() => Service(f, store).TryAuthenticateAsync(
                issued.RevealBearer(), TestContext.Current.CancellationToken));
        }

        [Fact]
        public async Task Retained_placement_can_use_an_older_inventory_registration()
        {
            using var f = new ServiceAuthenticationTestFixture();
            var store = new ServiceAccessTokenCompositionTestStore();
            var issued = await IssueAsync(f, store);
            var next = ServiceClientInventorySnapshot.Create(ServiceAuthenticationTestFixture.Issuer, 2,
                [f.Placement], f.Inventory);
            var current = await Service(f, store, inventory: next).TryAuthenticateAsync(issued.RevealBearer(),
                TestContext.Current.CancellationToken);
            Assert.NotNull(current);
            Assert.Equal(1L, current.Registration.InventoryRevision);
            Assert.Equal(2L, current.CurrentInventoryRevision);
            Assert.Equal(next.Sha256, current.CurrentInventorySha256);
        }

        [Fact]
        public async Task Unavailable_online_store_is_not_a_credential_denial_or_success()
        {
            using var f = new ServiceAuthenticationTestFixture();
            var store = new ServiceAccessTokenCompositionTestStore();
            var issued = await IssueAsync(f, store);
            store.LookupFailure = new TimeoutException("Fixture storage unavailable");
            await Assert.ThrowsAsync<TimeoutException>(() => Service(f, store).TryAuthenticateAsync(
                issued.RevealBearer(), TestContext.Current.CancellationToken));
        }

        [Fact]
        public async Task Online_cancellation_after_readback_does_not_admit()
        {
            using var f = new ServiceAuthenticationTestFixture();
            using var cts = new CancellationTokenSource();
            var store = new ServiceAccessTokenCompositionTestStore();
            var issued = await IssueAsync(f, store);
            store.AfterLookup = cts.Cancel;
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                Service(f, store).TryAuthenticateAsync(issued.RevealBearer(), cts.Token));
        }

        [Fact]
        public async Task Wrong_resolved_route_is_rejected_before_token_lookup()
        {
            using var f = new ServiceAuthenticationTestFixture();
            var store = new ServiceAccessTokenCompositionTestStore();
            var issued = await IssueAsync(f, store);
            f.ResolvedRoute = new ResolvedDatabaseRoute(new DatabaseRouteRequest(f.Placement.Application, Guid.NewGuid()),
                "identity-default", f.Route.ConnectionSecretReference, 1, 1);
            await Assert.ThrowsAsync<InvalidOperationException>(() => Service(f, store).TryAuthenticateAsync(
                issued.RevealBearer(), TestContext.Current.CancellationToken));
            Assert.Equal(1, store.LookupCalls);
        }
    }
}
