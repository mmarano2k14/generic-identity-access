using System.Diagnostics;
using System.Security.Cryptography;
using IdentityAccess.Api.Security;
using IdentityAccess.Application.Authentication;
using IdentityAccess.Application.Routing;
using IdentityAccess.Application.Storage;
using IdentityAccess.Authorization;
using IdentityAccess.Domain;
using IdentityAccess.Infrastructure.Authentication;
using Microsoft.AspNetCore.Http;

namespace IdentityAccess.Tests.Authorization
{
    public sealed class ServiceClientAdministrationOperationsTests
    {
        private static readonly Guid Scope = Guid.Parse("00000000-0000-4000-8000-000000000081");
        private static readonly Guid UserId = Guid.Parse("00000000-0000-4000-8000-000000000082");
        private static readonly ApplicationKey Application = new("fixture-worker");
        private static readonly ServiceClientPlacement Placement = new(
            Guid.Parse("00000000-0000-4000-8000-000000000083"),
            new ServicePrincipalReference(Scope, Guid.Parse("00000000-0000-4000-8000-000000000084")),
            Application);
        private static readonly DateTimeOffset Start = new(2026, 12, 10, 0, 0, 0, TimeSpan.Zero);

        [Fact]
        public async Task ReservedClientRegistrationUsesExactCapabilityRouteAndActor()
        {
            var fixture = Fixture();
            using var activity = new Activity("register-service-client").Start();
            var result = await fixture.Operations.RegisterClientAsync(Request(), Placement.ClientId,
                TestContext.Current.CancellationToken);
            Assert.Equal(AdministrationAccessDecision.Allowed, result.Access.Decision);
            Assert.NotNull(result.Value);
            Assert.Equal(ServiceClientStatus.Pending, result.Value.Value.Status);
            Assert.Equal(Placement.RegistrationId, result.Value.Value.RegistrationId);
            Assert.Equal(1L, result.Value.Version);
            Assert.Equal(Placement, fixture.Store.Placement);
            Assert.Equal(1, fixture.Store.Writes);
            Assert.Same(fixture.Route, fixture.Store.Route);
            Assert.Same(fixture.Route, fixture.Authorization.Route);
            Assert.Equal(new CapabilityKey("identity-access", "service-client", "write"),
                fixture.Authorization.Request?.Capability);
            Assert.Equal(UserId.ToString("D"), fixture.Store.AuditActor);
        }

        [Theory]
        [InlineData("service-principal")]
        [InlineData("service-client-key")]
        public async Task UnrelatedManifestCapabilityDoesNotAdmitClientMutation(string feature)
        {
            var fixture = Fixture(features: new[] { feature });
            using var activity = new Activity("wrong-client-capability").Start();
            var result = await fixture.Operations.RegisterClientAsync(Request(), Placement.ClientId,
                TestContext.Current.CancellationToken);
            Assert.Equal(AdministrationAccessDecision.Denied, result.Access.Decision);
            Assert.Null(result.Value);
            Assert.Null(fixture.Authorization.Request);
            Assert.Equal(0, fixture.Store.Reads);
            Assert.Equal(0, fixture.Store.Writes);
        }

        [Fact]
        public async Task RbacDenialDoesNotReadOrWriteClientDirectory()
        {
            var fixture = Fixture(authorization: IdentityAuthorizationResult.Deny());
            using var activity = new Activity("denied-client").Start();
            var result = await fixture.Operations.RegisterClientAsync(Request(), Placement.ClientId,
                TestContext.Current.CancellationToken);
            Assert.Equal(AdministrationAccessDecision.Denied, result.Access.Decision);
            Assert.Null(result.Value);
            Assert.Equal(0, fixture.Store.Reads);
            Assert.Equal(0, fixture.Store.Writes);
        }

        [Theory]
        [InlineData("unknown")]
        [InlineData("foreign-scope")]
        [InlineData("foreign-application")]
        public async Task UnreservedOrForeignPlacementNeverTouchesDirectory(string variant)
        {
            var foreign = variant switch
            {
                "foreign-scope" => new ServiceClientPlacement(Placement.RegistrationId,
                    new ServicePrincipalReference(Guid.NewGuid(), Placement.Principal.ServicePrincipalId), Application),
                "foreign-application" => new ServiceClientPlacement(Placement.RegistrationId, Placement.Principal,
                    new ApplicationKey("other-worker")),
                _ => Placement
            };
            var fixture = Fixture(inventory: variant == "unknown" ? [] : new[] { foreign });
            using var activity = new Activity("foreign-client").Start();
            var result = await fixture.Operations.RegisterClientAsync(Request(), Placement.ClientId,
                TestContext.Current.CancellationToken);
            Assert.Equal(AdministrationAccessDecision.Denied, result.Access.Decision);
            Assert.Null(result.Value);
            Assert.Equal(0, fixture.Store.Reads);
            Assert.Equal(0, fixture.Store.Writes);
        }

        [Theory]
        [InlineData(ServicePrincipalStatus.Pending)]
        [InlineData(ServicePrincipalStatus.Suspended)]
        [InlineData(ServicePrincipalStatus.Retired)]
        public async Task InactivePrincipalCannotProvisionOrActivateClient(ServicePrincipalStatus status)
        {
            var fixture = Fixture(principalStatus: status);
            using var activity = new Activity("inactive-principal").Start();
            var token = TestContext.Current.CancellationToken;
            var registered = await fixture.Operations.RegisterClientAsync(Request(), Placement.ClientId, token);
            var activated = await fixture.Operations.TransitionClientAsync(Request(), Placement.ClientId,
                ServiceClientStatus.Pending, ServiceClientStatus.Active, 1, token);
            Assert.Equal(AdministrationAccessDecision.Denied, registered.Access.Decision);
            Assert.Equal(AdministrationAccessDecision.Denied, activated.Access.Decision);
            Assert.Equal(0, fixture.Store.Writes);
        }

        [Fact]
        public async Task MissingAuditActivityPreventsClientMutation()
        {
            var fixture = Fixture();
            var previous = Activity.Current;
            try
            {
                Activity.Current = null;
                var result = await fixture.Operations.RegisterClientAsync(Request(), Placement.ClientId,
                    TestContext.Current.CancellationToken);
                Assert.Equal(AdministrationAccessDecision.Unavailable, result.Access.Decision);
                Assert.Equal(0, fixture.Store.Reads);
                Assert.Equal(0, fixture.Store.Writes);
            }
            finally { Activity.Current = previous; }
        }

        [Fact]
        public async Task KeyRegistrationUsesSeparateCapabilityAndValidatedPublicMaterial()
        {
            var fixture = Fixture();
            using var activity = new Activity("register-key").Start();
            using var rsa = RSA.Create(2048);
            var der = rsa.ExportSubjectPublicKeyInfo();
            var token = TestContext.Current.CancellationToken;

            var result = await fixture.Operations.RegisterKeyAsync(Request(), Placement.ClientId, der,
                Start, Start.AddDays(1), token);

            Assert.Equal(AdministrationAccessDecision.Allowed, result.Access.Decision);
            Assert.NotNull(result.Value);
            Assert.Equal(ServiceClientKeyStatus.Pending, result.Value.Value.Status);
            Assert.NotEqual(Guid.Empty, result.Value.Value.KeyId);
            Assert.Equal(Placement.RegistrationId, result.Value.Value.ClientRegistrationId);
            Assert.Equal(Convert.ToHexString(SHA256.HashData(der)).ToLowerInvariant(), result.Value.Value.PublicKeySha256);
            Assert.Equal(der, fixture.Store.PublicKeyDer);
            Assert.Equal(new CapabilityKey("identity-access", "service-client-key", "write"),
                fixture.Authorization.Request?.Capability);
            Assert.Equal(UserId.ToString("D"), fixture.Store.AuditActor);
            Assert.Same(fixture.Route, fixture.Store.Route);
            var read = await fixture.Operations.GetKeyAsync(Request(), Placement.ClientId, result.Value.Value.KeyId, token);
            Assert.Equal(AdministrationAccessDecision.Allowed, read.Access.Decision);
            Assert.Equal(result.Value, read.Value);
            Assert.Equal(new CapabilityKey("identity-access", "service-client-key", "read"),
                fixture.Authorization.Request?.Capability);
        }

        [Fact]
        public async Task ClientCapabilityDoesNotSubstituteForKeyManagement()
        {
            var fixture = Fixture(features: new[] { "service-client" });
            using var activity = new Activity("denied-key").Start();
            var result = await fixture.Operations.RegisterKeyAsync(Request(), Placement.ClientId,
                new byte[] { 1 }, Start, Start.AddDays(1), TestContext.Current.CancellationToken);
            Assert.Equal(AdministrationAccessDecision.Denied, result.Access.Decision);
            Assert.Null(result.Value);
            Assert.Null(fixture.Authorization.Request);
            Assert.Equal(0, fixture.Store.Writes);
        }

        [Theory]
        [InlineData(ServiceClientStatus.Suspended)]
        [InlineData(ServiceClientStatus.Retired)]
        public async Task InactiveClientCannotProvisionNewKey(ServiceClientStatus status)
        {
            var fixture = Fixture(clientStatus: status);
            using var activity = new Activity("inactive-client-key").Start();
            var result = await fixture.Operations.RegisterKeyAsync(Request(), Placement.ClientId,
                new byte[] { 1 }, Start, Start.AddDays(1), TestContext.Current.CancellationToken);
            Assert.Equal(AdministrationAccessDecision.Denied, result.Access.Decision);
            Assert.Equal(0, fixture.Store.Writes);
        }

        [Fact]
        public async Task KeyActivationRequiresActiveClientButRevocationDoesNot()
        {
            var fixture = Fixture(principalStatus: ServicePrincipalStatus.Suspended,
                clientStatus: ServiceClientStatus.Suspended);
            using var activity = new Activity("key-revocation").Start();
            var token = TestContext.Current.CancellationToken;
            var key = new ServiceClientKeyRegistration(Placement.RegistrationId, Placement.Principal, Application,
                Guid.NewGuid(), new string('a', 64), Start, Start.AddDays(1));
            fixture.Store.Key = new VersionedRecord<ServiceClientKeyRegistration>(key, 1);

            var denied = await fixture.Operations.TransitionKeyAsync(Request(), Placement.ClientId, key.KeyId,
                ServiceClientKeyStatus.Pending, ServiceClientKeyStatus.Active, 1, token);
            Assert.Equal(AdministrationAccessDecision.Denied, denied.Access.Decision);
            Assert.Equal(0, fixture.Store.Writes);

            var revoked = await fixture.Operations.TransitionKeyAsync(Request(), Placement.ClientId, key.KeyId,
                ServiceClientKeyStatus.Pending, ServiceClientKeyStatus.Revoked, 1, token);
            Assert.Equal(AdministrationAccessDecision.Allowed, revoked.Access.Decision);
            Assert.NotNull(revoked.Value);
            Assert.Equal(ServiceClientKeyStatus.Revoked, revoked.Value.Value.Status);
            Assert.Equal(2L, revoked.Value.Version);
            Assert.Equal(1, fixture.Store.Writes);
        }

        [Fact]
        public async Task ActivePrincipalDoesNotPermitKeyActivationWithPendingClient()
        {
            var fixture = Fixture();
            using var activity = new Activity("pending-client").Start();
            var result = await fixture.Operations.TransitionKeyAsync(Request(), Placement.ClientId, Guid.NewGuid(),
                ServiceClientKeyStatus.Pending, ServiceClientKeyStatus.Active, 1, TestContext.Current.CancellationToken);
            Assert.Equal(AdministrationAccessDecision.Denied, result.Access.Decision);
            Assert.Equal(0, fixture.Store.Writes);
        }

        [Fact]
        public async Task StaleVersionFailureRemainsDistinctFromAccessDecision()
        {
            var fixture = Fixture();
            using var activity = new Activity("stale-client-version").Start();
            await Assert.ThrowsAsync<IdentityConcurrencyException>(() =>
                fixture.Operations.TransitionClientAsync(Request(), Placement.ClientId,
                    ServiceClientStatus.Pending, ServiceClientStatus.Active, 9,
                    TestContext.Current.CancellationToken).AsTask());
        }

        private static (ServiceClientAdministrationOperations Operations, ServiceClientAdministrationTestStore Store,
            ServicePrincipalTestScopeAuthorization Authorization, ResolvedDatabaseRoute Route) Fixture(
                ServicePrincipalStatus principalStatus = ServicePrincipalStatus.Active,
                ServiceClientStatus clientStatus = ServiceClientStatus.Pending,
                IdentityAuthorizationResult? authorization = null, string[]? features = null,
                ServiceClientPlacement[]? inventory = null)
        {
            var route = new ResolvedDatabaseRoute(new DatabaseRouteRequest(Application, Scope), "identity-default",
                new ConnectionSecretReference("env:IDENTITY_ACCESS_POSTGRES_DEFAULT"), 1, 1);
            var store = new ServiceClientAdministrationTestStore
            {
                Principal = new VersionedRecord<ServicePrincipal>(new ServicePrincipal(
                    Placement.Principal, Application, "Worker", principalStatus), 1),
                Client = new VersionedRecord<ServiceClientRegistration>(new ServiceClientRegistration(
                    Placement.RegistrationId, Placement.Principal, Application, clientStatus), 1)
            };
            var registry = new ConfiguredServiceClientPlacementRegistry(inventory ?? new[] { Placement },
                new ConfiguredAuthenticationClientRegistry(new[]
                {
                    new AuthenticationClientRegistration("fixture-human", Application, "login-context",
                        new[] { "https://fixture.example.test/callback" })
                }));
            var scopes = new ServicePrincipalTestScopeAuthorization(authorization ?? IdentityAuthorizationResult.Allow());
            var context = new AdministrationRequestContext(new SubjectReference(Scope, UserId), Guid.NewGuid(),
                "fixture-human", Application, "local-session", DateTimeOffset.UtcNow.AddHours(1));
            var caps = (features ?? new[] { "service-client", "service-client-key" }).SelectMany(feature =>
                new[] { "read", "write" }.Select(action =>
                    new ApplicationSecurityManifestCapability(new CapabilityKey("identity-access", feature, action),
                        feature + " " + action))).ToArray();
            var hash = new string('a', 64);
            var registered = new RegisteredApplicationSecurityModel(Scope,
                new ApplicationSecurityManifest(1, Application, 7, "example-project",
                    new[] { "example-namespace" }, caps), hash);
            var guard = new ServicePrincipalAdministrationGuard(
                new RbacAdministrationTestContextResolver(AdministrationAuthenticationResult.Authenticated(context)),
                scopes, new ServicePrincipalTestRouteResolver(route), new ServicePrincipalTestCatalogStore(registered),
                new AdministrationAuthorizationOptions("example-project", "example-namespace"),
                registered.Reference, hash, TimeProvider.System);
            return (new ServiceClientAdministrationOperations(guard, registry, store, store,
                new RsaServiceClientPublicKeyValidator()), store, scopes, route);
        }

        private static DefaultHttpContext Request()
        {
            var context = new DefaultHttpContext();
            context.Request.RouteValues["identityScopeId"] = Scope.ToString("D");
            context.Request.RouteValues["applicationKey"] = Application.Value;
            return context;
        }
    }
}
