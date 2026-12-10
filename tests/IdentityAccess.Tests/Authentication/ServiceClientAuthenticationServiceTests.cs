using System.Security.Cryptography;
using IdentityAccess.Application.Authentication;
using IdentityAccess.Application.Storage;
using IdentityAccess.Domain;

namespace IdentityAccess.Tests.Authentication
{
    public sealed class ServiceClientAuthenticationServiceTests
    {
        [Fact]
        public async Task Verified_admission_binds_one_route_and_exact_directory_versions()
        {
            using var f = new ServiceAuthenticationTestFixture();
            var admission = await f.Service().TryAuthenticateAsync(f.Placement.ClientId, f.Assertion(),
                TestContext.Current.CancellationToken);
            Assert.NotNull(admission);
            Assert.Equal(f.Placement, admission.Placement);
            Assert.Same(f.Route, admission.Route);
            Assert.Equal(f.KeyId, admission.KeyId);
            Assert.Equal(f.AssertionId, admission.AssertionId);
            Assert.Equal(f.Inventory.Sha256, admission.InventorySha256);
            Assert.Equal(1L, admission.InventoryRevision);
            Assert.Equal(7L, admission.PrincipalVersion);
            Assert.Equal(8L, admission.ClientVersion);
            Assert.Equal(9L, admission.KeyVersion);
            Assert.Equal(1, f.RouteCalls);
            Assert.Equal(3, f.ReadCalls);
            Assert.Equal(1, f.ReplayCalls);
            Assert.All(f.ObservedRoutes, route => Assert.Same(f.Route, route));
            var reservation = Assert.IsType<ServiceAssertionReplayReservation>(f.LastReservation);
            Assert.Equal(admission.AssertionId, reservation.AssertionId);
            Assert.Equal(admission.PublicKeySha256, reservation.PublicKeySha256);
            Assert.Equal(admission.IssuedAt, reservation.IssuedAt);
            Assert.Equal(admission.ExpiresAt, reservation.ExpiresAt);
            Assert.Equal(7L, reservation.PrincipalVersion);
            Assert.Equal(8L, reservation.ClientVersion);
            Assert.Equal(9L, reservation.KeyVersion);
            Assert.Equal(ServiceAuthenticationTestFixture.InitialTime.AddSeconds(-2), reservation.EffectiveNotBefore);
            Assert.Equal(reservation.EffectiveNotBefore, admission.NotBefore);
            Assert.Equal("ServiceAuthenticationAdmission [server-only evidence]", admission.ToString());
        }

        [Theory]
        [InlineData("pin")]
        [InlineData("revision")]
        [InlineData("issuer")]
        [InlineData("human-client-collision")]
        public void Untrusted_inventory_cannot_initialize_service(string variant)
        {
            using var f = new ServiceAuthenticationTestFixture();
            Assert.Throws<InvalidOperationException>(() => f.Service(
                pin: variant == "pin" ? new string('0', 64) : null,
                revision: variant == "revision" ? 2 : 1,
                issuer: variant == "issuer" ? "https://other.example.test" : ServiceAuthenticationTestFixture.Issuer,
                humanClientId: variant == "human-client-collision" ? f.Placement.ClientId : "fixture-human"));
            Assert.Equal(0, f.RouteCalls);
            Assert.Equal(0, f.ReplayCalls);
        }

        [Theory]
        [InlineData("unknown-client")]
        [InlineData("noncanonical-client")]
        [InlineData("malformed-assertion")]
        [InlineData("missing-assertion")]
        public async Task Rejected_input_never_reaches_database(string variant)
        {
            using var f = new ServiceAuthenticationTestFixture();
            var clientId = variant == "unknown-client" ? "svc-" + Guid.NewGuid().ToString("N") :
                variant == "noncanonical-client" ? f.Placement.ClientId.ToUpperInvariant() : f.Placement.ClientId;
            var assertion = variant == "missing-assertion" ? null :
                variant == "malformed-assertion" ? "invalid" : f.Assertion();

            Assert.Null(await f.Service().TryAuthenticateAsync(clientId, assertion, TestContext.Current.CancellationToken));
            Assert.Equal(0, f.RouteCalls);
            Assert.Equal(0, f.ReadCalls);
            Assert.Equal(0, f.ReplayCalls);
        }

        [Theory]
        [InlineData("unknown-key")]
        [InlineData("signature")]
        [InlineData("wrong-issuer")]
        [InlineData("wrong-subject")]
        [InlineData("future-nbf")]
        [InlineData("missing-principal")]
        [InlineData("missing-client")]
        [InlineData("missing-key")]
        [InlineData("suspended-principal")]
        [InlineData("suspended-client")]
        [InlineData("revoked-key")]
        public async Task Invalid_credential_does_not_consume_replay_identity(string variant)
        {
            using var f = new ServiceAuthenticationTestFixture();
            using var other = RSA.Create(2048);
            if (variant == "missing-principal")
                f.Principal = null;
            if (variant == "missing-client")
                f.Client = null;
            if (variant == "missing-key")
                f.Key = null;
            if (variant == "suspended-principal")
                f.Principal = new VersionedRecord<ServicePrincipal>(new ServicePrincipal(f.Placement.Principal,
                    f.Placement.Application, "Fixture worker", ServicePrincipalStatus.Suspended), 7);
            if (variant == "suspended-client")
                f.Client = new VersionedRecord<ServiceClientRegistration>(new ServiceClientRegistration(
                    f.Placement.RegistrationId, f.Placement.Principal, f.Placement.Application,
                    ServiceClientStatus.Suspended), 8);
            if (variant == "revoked-key")
            {
                var key = f.Key!.Value;
                f.Key = new VersionedRecord<ServiceClientKeyRegistration>(new ServiceClientKeyRegistration(
                    key.ClientRegistrationId, key.Principal, key.Application, key.KeyId, key.PublicKeySha256,
                    key.NotBefore, key.ExpiresAt, ServiceClientKeyStatus.Revoked), 9);
            }

            var assertion = f.Assertion(key: variant == "signature" ? other : null,
                keyId: variant == "unknown-key" ? Guid.NewGuid() : null,
                clientId: variant == "wrong-subject" ? "svc-" + Guid.NewGuid().ToString("N") : null,
                issuer: variant == "wrong-issuer" ? "https://other.example.test" : ServiceAuthenticationTestFixture.Issuer,
                notBefore: variant == "future-nbf" ? f.Now.AddSeconds(1) : null);
            Assert.Null(await f.Service().TryAuthenticateAsync(f.Placement.ClientId, assertion, TestContext.Current.CancellationToken));
            Assert.Equal(0, f.ReplayCalls);
        }

        [Theory]
        [InlineData("principal")]
        [InlineData("client")]
        [InlineData("key")]
        [InlineData("key-pin")]
        [InlineData("version")]
        public async Task Inconsistent_directory_is_a_technical_failure(string variant)
        {
            using var f = new ServiceAuthenticationTestFixture();
            using var other = RSA.Create(2048);
            if (variant == "principal")
                f.Principal = new VersionedRecord<ServicePrincipal>(new ServicePrincipal(
                    new ServicePrincipalReference(Guid.NewGuid(), Guid.NewGuid()), f.Placement.Application,
                    "Foreign fixture", ServicePrincipalStatus.Active), 7);
            if (variant == "client")
                f.Client = new VersionedRecord<ServiceClientRegistration>(new ServiceClientRegistration(
                    Guid.NewGuid(), f.Placement.Principal, f.Placement.Application, ServiceClientStatus.Active), 8);
            if (variant == "key")
            {
                var key = f.Key!.Value;
                f.Key = new VersionedRecord<ServiceClientKeyRegistration>(new ServiceClientKeyRegistration(
                    Guid.NewGuid(), key.Principal, key.Application, key.KeyId, key.PublicKeySha256,
                    key.NotBefore, key.ExpiresAt, ServiceClientKeyStatus.Active), 9);
            }
            if (variant == "key-pin")
                f.PublicKeyDer = other.ExportSubjectPublicKeyInfo();
            if (variant == "version")
                f.Key = new VersionedRecord<ServiceClientKeyRegistration>(f.Key!.Value, 0);

            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                f.Service().TryAuthenticateAsync(f.Placement.ClientId, f.Assertion(), TestContext.Current.CancellationToken));
            Assert.Equal(0, f.ReplayCalls);
        }

        [Fact]
        public async Task Wrong_route_provenance_is_rejected_before_directory_reads()
        {
            using var f = new ServiceAuthenticationTestFixture();
            f.ResolvedRoute = new IdentityAccess.Application.Routing.ResolvedDatabaseRoute(
                new IdentityAccess.Application.Routing.DatabaseRouteRequest(f.Placement.Application, Guid.NewGuid()),
                "identity-default", f.Route.ConnectionSecretReference, 1, 1);
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                f.Service().TryAuthenticateAsync(f.Placement.ClientId, f.Assertion(), TestContext.Current.CancellationToken));
            Assert.Equal(1, f.RouteCalls);
            Assert.Equal(0, f.ReadCalls);
            Assert.Equal(0, f.ReplayCalls);
        }

        [Fact]
        public async Task Failed_replay_or_lifecycle_recheck_does_not_admit()
        {
            using var f = new ServiceAuthenticationTestFixture { ConsumeResult = false };
            Assert.Null(await f.Service().TryAuthenticateAsync(f.Placement.ClientId, f.Assertion(),
                TestContext.Current.CancellationToken));
            Assert.Equal(1, f.ReplayCalls);
        }

        [Fact]
        public async Task Uncertain_commit_is_not_an_admission()
        {
            using var f = new ServiceAuthenticationTestFixture { ConsumeFailure = new TimeoutException("Fixture commit uncertainty") };
            await Assert.ThrowsAsync<TimeoutException>(() =>
                f.Service().TryAuthenticateAsync(f.Placement.ClientId, f.Assertion(), TestContext.Current.CancellationToken));
            Assert.Equal(1, f.ReplayCalls);
        }

        [Theory]
        [InlineData("expiry")]
        [InlineData("clock-regression")]
        public async Task Invalid_local_time_after_commit_does_not_admit(string variant)
        {
            using var f = new ServiceAuthenticationTestFixture();
            f.AfterConsume = () => f.Now = variant == "expiry" ? f.Now.AddSeconds(60) : f.Now.AddSeconds(-3);
            Assert.Null(await f.Service().TryAuthenticateAsync(f.Placement.ClientId, f.Assertion(),
                TestContext.Current.CancellationToken));
            Assert.Equal(1, f.ReplayCalls);
        }

        [Fact]
        public async Task Cancellation_before_route_does_not_admit()
        {
            using var f = new ServiceAuthenticationTestFixture();
            using var cts = new CancellationTokenSource();
            cts.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                f.Service().TryAuthenticateAsync(f.Placement.ClientId, f.Assertion(), cts.Token));
            Assert.Equal(0, f.RouteCalls);
        }

        [Fact]
        public async Task Cancellation_after_commit_does_not_admit()
        {
            using var f = new ServiceAuthenticationTestFixture();
            using var cts = new CancellationTokenSource();
            f.AfterConsume = cts.Cancel;
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                f.Service().TryAuthenticateAsync(f.Placement.ClientId, f.Assertion(), cts.Token));
            Assert.Equal(1, f.ReplayCalls);
        }
    }
}
