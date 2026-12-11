using System.Data.Common;
using IdentityAccess.Application.Authentication;
using IdentityAccess.Application.Routing;
using IdentityAccess.Application.Storage;
using IdentityAccess.Domain;
using IdentityAccess.Infrastructure.PostgreSql.Directory;

namespace IdentityAccess.Tests.PostgreSql
{
    public sealed class ServiceOperationMandateStoreContractTests
    {
        private static readonly DateTimeOffset Start = new(2026, 12, 11, 10, 0, 0, TimeSpan.Zero);
        private static readonly Guid Scope = Guid.NewGuid();
        private static readonly ApplicationKey App = new("fixture-worker");
        private static readonly Guid Id = Guid.NewGuid();
        private static readonly ServiceClientPlacement Placement = new(Guid.NewGuid(),
            new ServicePrincipalReference(Scope, Guid.NewGuid()), App);
        private static readonly ResourceScopeReference Target = new(new TenantReference(Scope, Guid.NewGuid()), App, Guid.NewGuid());

        private static ServiceOperationMandateHead Head(long revision, int version, ServiceOperationMandateEventKind kind,
            ApplicationSecurityModelReference? model = null, string? pin = null,
            ResourceScopeReference? target = null, DateTimeOffset? end = null) =>
            new(Id, revision, version, kind, Placement, "read-resource",
                model ?? new ApplicationSecurityModelReference(Scope, App, 1), pin ?? new string('a', 64),
                target ?? Target, new ResourceScopeTypeKey("business"), "fixture-resource",
                Start, end ?? Start.AddHours(1), Start);

        [Fact]
        public void Historical_head_window_is_half_open_and_revocation_never_admits()
        {
            var imported = Head(1, 3, ServiceOperationMandateEventKind.Imported);
            Assert.False(imported.IsWithinValidityWindow(Start.AddTicks(-1)));
            Assert.True(imported.IsWithinValidityWindow(Start));
            Assert.True(imported.IsWithinValidityWindow(Start.AddMinutes(59)));
            Assert.False(imported.IsWithinValidityWindow(Start.AddHours(1)));
            var revoked = Head(2, 3, ServiceOperationMandateEventKind.Revoked);
            Assert.False(revoked.IsWithinValidityWindow(Start.AddMinutes(10)));
            Assert.Equal(3, revoked.Version);
        }

        [Fact]
        public void Invalid_lifecycle_metadata_is_refused()
        {
            Assert.Throws<ArgumentException>(() => Head(1, 3, ServiceOperationMandateEventKind.Activated));
            Assert.Throws<ArgumentException>(() => Head(2, 3, ServiceOperationMandateEventKind.Imported));
            Assert.Throws<ArgumentException>(() => Head(1, 0, ServiceOperationMandateEventKind.Imported));
            Assert.Throws<ArgumentException>(() => Head(1, 3, (ServiceOperationMandateEventKind)99));
            Assert.Throws<ArgumentException>(() => Head(1, 3, ServiceOperationMandateEventKind.Imported, pin: new string('A', 64)));
            Assert.Throws<ArgumentException>(() => Head(1, 3, ServiceOperationMandateEventKind.Imported, end: Start.AddHours(25)));
        }

        [Fact]
        public void Foreign_model_or_target_is_refused()
        {
            Assert.Throws<ArgumentException>(() => Head(1, 3, ServiceOperationMandateEventKind.Imported,
                model: new ApplicationSecurityModelReference(Guid.NewGuid(), App, 1)));
            Assert.Throws<ArgumentException>(() => Head(1, 3, ServiceOperationMandateEventKind.Imported,
                target: new ResourceScopeReference(new TenantReference(Scope, Guid.NewGuid()), new ApplicationKey("other-app"), Guid.NewGuid())));
        }

        [Fact]
        public async Task Store_preserves_exact_route_propagates_failure_and_never_retries()
        {
            var token = TestContext.Current.CancellationToken;
            var route = Route();
            var factory = new FailingConnectionFactory();
            var store = new PostgreSqlServiceOperationMandateStore(factory);
            var error = await Assert.ThrowsAsync<InvalidOperationException>(() => store.GetHeadAsync(route, Id, token));
            Assert.Same(factory.Failure, error);
            Assert.Same(route, factory.Route);
            Assert.Equal(1, factory.Calls);
        }

        [Fact]
        public async Task Invalid_identifier_or_cancelled_read_does_not_open_database()
        {
            var factory = new FailingConnectionFactory();
            var store = new PostgreSqlServiceOperationMandateStore(factory);
            var route = Route();
            await Assert.ThrowsAsync<ArgumentException>(() => store.GetHeadAsync(route, Guid.Empty, TestContext.Current.CancellationToken));
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => store.GetHeadAsync(route, Id, new CancellationToken(true)));
            Assert.Equal(0, factory.Calls);
        }

        private static ResolvedDatabaseRoute Route() => new(new DatabaseRouteRequest(App, Scope),
            "fixture-destination", new ConnectionSecretReference("qualification:fixture"), 7, 2);

        private sealed class FailingConnectionFactory : IIdentityDatabaseConnectionFactory
        {
            internal readonly InvalidOperationException Failure = new("Fixture database unavailable.");
            internal ResolvedDatabaseRoute? Route { get; private set; }
            internal int Calls { get; private set; }

            public ValueTask<DbConnection> OpenAsync(ResolvedDatabaseRoute route, CancellationToken cancellationToken)
            {
                Route = route;
                Calls++;
                throw Failure;
            }
        }
    }
}
