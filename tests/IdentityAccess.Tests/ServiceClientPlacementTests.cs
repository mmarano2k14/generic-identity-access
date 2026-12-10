using IdentityAccess.Application.Authentication;
using IdentityAccess.Application.Routing;
using IdentityAccess.Domain;
using IdentityAccess.Infrastructure.Authentication;
using IdentityAccess.Tests.Authorization;

namespace IdentityAccess.Tests
{
    public sealed class ServiceClientPlacementTests
    {
        private static readonly Guid RegistrationId = Guid.Parse("aabbccdd-0000-4000-8000-000000000061");
        private static readonly Guid Scope = Guid.Parse("00000000-0000-4000-8000-000000000062");
        private static readonly Guid PrincipalId = Guid.Parse("00000000-0000-4000-8000-000000000063");
        private static readonly ApplicationKey Application = new("example-worker");
        private static readonly ServicePrincipalReference Principal = new(Scope, PrincipalId);

        [Fact]
        public void PlacementRequiresStableIdentifiersAndApplication()
        {
            Assert.Throws<ArgumentException>(() => new ServiceClientPlacement(Guid.Empty, Principal, Application));
            Assert.Throws<ArgumentNullException>(() => new ServiceClientPlacement(RegistrationId, null!, Application));
            Assert.Throws<ArgumentNullException>(() => new ServiceClientPlacement(RegistrationId, Principal, null!));
            Assert.Equal(new ServiceClientRegistration(RegistrationId, Principal, Application).ClientId, Placement().ClientId);
        }

        [Fact]
        public void DuplicateClientIdsAcrossLogicalDatabasesAreRejected()
        {
            var other = new ServiceClientPlacement(RegistrationId,
                new ServicePrincipalReference(Guid.NewGuid(), PrincipalId), new ApplicationKey("other-worker"));
            Assert.Throws<InvalidOperationException>(() => new ConfiguredServiceClientPlacementRegistry(
                new[] { Placement(), other }, HumanClients()));
            Assert.Throws<InvalidOperationException>(() => new ConfiguredServiceClientPlacementRegistry(
                new[] { Placement(), Placement() }, HumanClients()));
        }

        [Fact]
        public void CollisionWithExistingHumanClientIsRejected()
        {
            var placement = Placement();
            Assert.Throws<InvalidOperationException>(() => new ConfiguredServiceClientPlacementRegistry(
                new[] { placement }, HumanClients(placement.ClientId)));
        }

        [Fact]
        public void InventoryIsCapturedWithoutRetainingMutableInputCollection()
        {
            var placement = Placement();
            var input = new List<ServiceClientPlacement> { placement };
            var registry = new ConfiguredServiceClientPlacementRegistry(input, HumanClients());
            input.Clear();
            Assert.True(registry.TryGet(placement.ClientId, out var found));
            Assert.Equal(placement, found);
        }

        [Theory]
        [InlineData("")]
        [InlineData("svc-00000000000000000000000000000000")]
        [InlineData("svc-AABBCCDD000040008000000000000061")]
        [InlineData("svc-aabbccdd-0000-4000-8000-000000000061")]
        [InlineData("svc-aabbccdd000040008000000000000061 ")]
        [InlineData("fixture-human")]
        [InlineData("svc-aabbccdd000040008000000000000099")]
        public async Task UnknownAndNonCanonicalClientsNeverResolveARoute(string clientId)
        {
            var registry = Registry();
            var resolver = new ServicePrincipalTestRouteResolver(Route());
            var locator = new ServiceClientRouteLocator(registry, resolver);
            var result = await locator.LocateAsync(clientId, TestContext.Current.CancellationToken);
            Assert.Null(result);
            Assert.Null(resolver.Request);
        }

        [Fact]
        public async Task PlacementSelectsExactLogicalRouteFromTrustedInventory()
        {
            var snapshot = Route();
            var resolver = new ServicePrincipalTestRouteResolver(snapshot);
            var locator = new ServiceClientRouteLocator(Registry(), resolver);

            var result = await locator.LocateAsync(Placement().ClientId, TestContext.Current.CancellationToken);

            Assert.True(result.HasValue);
            var located = result.GetValueOrDefault();
            Assert.Equal(Placement(), located.Placement);
            Assert.Equal(new DatabaseRouteRequest(Application, Scope), resolver.Request);
            Assert.Same(snapshot, located.Route);
        }

        [Fact]
        public async Task MismatchedResolvedApplicationFailsClosed()
        {
            var resolver = new ServicePrincipalTestRouteResolver(Route(new ApplicationKey("other-worker")));
            var locator = new ServiceClientRouteLocator(Registry(), resolver);
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                locator.LocateAsync(Placement().ClientId, TestContext.Current.CancellationToken).AsTask());
        }

        [Fact]
        public async Task CancellationDoesNotPerformRouteResolution()
        {
            var resolver = new ServicePrincipalTestRouteResolver(Route());
            var locator = new ServiceClientRouteLocator(Registry(), resolver);
            using var cancelled = new CancellationTokenSource();
            cancelled.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                locator.LocateAsync(Placement().ClientId, cancelled.Token).AsTask());
            Assert.Null(resolver.Request);
        }

        private static ServiceClientPlacement Placement() => new(RegistrationId, Principal, Application);

        private static ConfiguredServiceClientPlacementRegistry Registry() =>
            new(new[] { Placement() }, HumanClients());

        private static ConfiguredAuthenticationClientRegistry HumanClients(string clientId = "fixture-human") =>
            new(new[]
            {
                new AuthenticationClientRegistration(clientId, new ApplicationKey("human-app"), "login-context",
                    new[] { "https://fixture.example.test/callback" })
            });

        private static ResolvedDatabaseRoute Route(ApplicationKey? application = null) => new(
            new DatabaseRouteRequest(application ?? Application, Scope), "identity-default",
            new ConnectionSecretReference("env:IDENTITY_ACCESS_POSTGRES_DEFAULT"), 1, 1);
    }
}
