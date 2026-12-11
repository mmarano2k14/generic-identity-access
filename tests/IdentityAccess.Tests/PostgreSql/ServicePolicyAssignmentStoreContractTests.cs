using IdentityAccess.Application.Routing;
using IdentityAccess.Domain;
using IdentityAccess.Infrastructure.PostgreSql;
using IdentityAccess.Infrastructure.PostgreSql.Directory;

namespace IdentityAccess.Tests.PostgreSql
{
    public sealed class ServicePolicyAssignmentStoreContractTests
    {
        private static readonly Guid Scope = Guid.NewGuid();
        private static readonly ApplicationKey Application = new("assignment-worker");
        private static readonly ServicePrincipalReference Principal = new(Scope, Guid.NewGuid());
        private static readonly TenantReference Tenant = new(Scope, Guid.NewGuid());
        private static readonly ApplicationSecurityModelReference Model = new(Scope, Application, 1);
        private static readonly ManagedPolicyVersionReference Policy = new(
            new ManagedPolicyReference(Scope, Application, Guid.NewGuid()), 1);
        private static readonly ServicePolicyAssignment Assignment = new(Guid.NewGuid(), Principal, Tenant,
            Application, Policy, Model);

        [Theory]
        [InlineData(ServicePolicyAssignmentStatus.Pending, ServicePolicyAssignmentStatus.Pending, false)]
        [InlineData(ServicePolicyAssignmentStatus.Pending, ServicePolicyAssignmentStatus.Active, true)]
        [InlineData(ServicePolicyAssignmentStatus.Pending, ServicePolicyAssignmentStatus.Revoked, true)]
        [InlineData(ServicePolicyAssignmentStatus.Active, ServicePolicyAssignmentStatus.Pending, false)]
        [InlineData(ServicePolicyAssignmentStatus.Active, ServicePolicyAssignmentStatus.Active, false)]
        [InlineData(ServicePolicyAssignmentStatus.Active, ServicePolicyAssignmentStatus.Revoked, true)]
        [InlineData(ServicePolicyAssignmentStatus.Revoked, ServicePolicyAssignmentStatus.Pending, false)]
        [InlineData(ServicePolicyAssignmentStatus.Revoked, ServicePolicyAssignmentStatus.Active, false)]
        [InlineData(ServicePolicyAssignmentStatus.Revoked, ServicePolicyAssignmentStatus.Revoked, false)]
        public void Lifecycle_is_explicit_and_terminal(ServicePolicyAssignmentStatus current,
            ServicePolicyAssignmentStatus next, bool allowed)
        {
            Assert.Equal(allowed, ServicePolicyAssignmentRegistration.CanTransition(current, next));
        }

        [Fact]
        public void Registration_defaults_to_pending_and_rejects_unknown_status()
        {
            Assert.Equal(ServicePolicyAssignmentStatus.Pending, new ServicePolicyAssignmentRegistration(Assignment).Status);
            Assert.ThrowsAny<ArgumentException>(() =>
                new ServicePolicyAssignmentRegistration(Assignment, (ServicePolicyAssignmentStatus)99));
            Assert.False(ServicePolicyAssignmentRegistration.CanTransition((ServicePolicyAssignmentStatus)99,
                ServicePolicyAssignmentStatus.Active));
        }

        [Theory]
        [InlineData("scope")]
        [InlineData("application")]
        public async Task Store_rejects_foreign_route_before_connection(string variant)
        {
            var route = Route(variant == "scope" ? Guid.NewGuid() : Scope,
                variant == "application" ? new ApplicationKey("other-worker") : Application);
            var store = Store();
            var ct = TestContext.Current.CancellationToken;
            foreach (var operation in new Func<Task>[]
            {
                () => store.GetAsync(route, Assignment, ct),
                () => store.CreateAsync(route, Assignment, ct),
                () => store.TransitionAsync(route, Assignment, ServicePolicyAssignmentStatus.Pending,
                    ServicePolicyAssignmentStatus.Active, 1, ct)
            })
            {
                var error = await Assert.ThrowsAsync<InvalidOperationException>(operation);
                Assert.DoesNotContain("Connection must not be opened", error.Message, StringComparison.Ordinal);
            }
        }

        [Fact]
        public async Task Transition_rejects_stale_shape_before_connection()
        {
            var store = Store();
            var ct = TestContext.Current.CancellationToken;
            await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => store.TransitionAsync(Route(), Assignment,
                ServicePolicyAssignmentStatus.Pending, ServicePolicyAssignmentStatus.Active, 0, ct));
            var error = await Assert.ThrowsAsync<InvalidOperationException>(() => store.TransitionAsync(Route(),
                Assignment, ServicePolicyAssignmentStatus.Revoked, ServicePolicyAssignmentStatus.Active, 2, ct));
            Assert.Equal("Invalid service policy assignment lifecycle transition.", error.Message);
        }

        [Theory]
        [InlineData("route-scope")]
        [InlineData("route-application")]
        [InlineData("tenant-scope")]
        [InlineData("model-scope")]
        [InlineData("model-application")]
        [InlineData("target-tenant")]
        [InlineData("target-application")]
        public async Task Projection_rejects_foreign_coordinates_before_connection(string variant)
        {
            var otherApp = new ApplicationKey("other-worker");
            var otherScope = Guid.NewGuid();
            var route = Route(variant == "route-scope" ? otherScope : Scope,
                variant == "route-application" ? otherApp : Application);
            var tenant = variant == "tenant-scope" ? new TenantReference(otherScope, Guid.NewGuid()) : Tenant;
            var model = variant switch
            {
                "model-scope" => new ApplicationSecurityModelReference(otherScope, Application, 1),
                "model-application" => new ApplicationSecurityModelReference(Scope, otherApp, 1),
                _ => Model
            };
            var resource = variant switch
            {
                "target-tenant" => new ResourceScopeReference(new TenantReference(Scope, Guid.NewGuid()),
                    Application, Guid.NewGuid()),
                "target-application" => new ResourceScopeReference(Tenant, otherApp, Guid.NewGuid()),
                _ => null
            };
            var error = await Assert.ThrowsAsync<InvalidOperationException>(() => Reader().ListAsync(route,
                Principal, tenant, Application, model, resource, TestContext.Current.CancellationToken));
            Assert.DoesNotContain("Connection must not be opened", error.Message, StringComparison.Ordinal);
        }

        [Fact]
        public async Task Cancellation_precedes_connection()
        {
            using var cancelled = new CancellationTokenSource();
            cancelled.Cancel();
            var store = Store();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                store.GetAsync(Route(), Assignment, cancelled.Token));
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                store.CreateAsync(Route(), Assignment, cancelled.Token));
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                store.TransitionAsync(Route(), Assignment, ServicePolicyAssignmentStatus.Pending,
                    ServicePolicyAssignmentStatus.Active, 1, cancelled.Token));
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                Reader().ListAsync(Route(), Principal, Tenant, Application, Model, null, cancelled.Token));
        }

        [Fact]
        public void Migration_is_staged_and_reuses_existing_authority_tables()
        {
            Assert.Equal(Enumerable.Range(1, 35).ToArray(),
                PostgreSqlSchemaMigrator.LoadMigrations().Select(m => m.Version).ToArray());
            var staged = PostgreSqlSchemaMigrator.LoadStagedServiceAssignmentMigration();
            Assert.Equal(33, staged.Version);
            Assert.Equal("0033_service_policy_assignments.sql", staged.Name);
            Assert.Equal(MigrationChecksum.Compute(staged.Sql), staged.Checksum);
            Assert.Contains("REFERENCES identity_access.managed_policy_versions", staged.Sql, StringComparison.Ordinal);
            Assert.Contains("REFERENCES identity_access.application_security_model_registrations", staged.Sql, StringComparison.Ordinal);
            Assert.Contains("REFERENCES identity_access.resource_scopes", staged.Sql, StringComparison.Ordinal);
            Assert.Contains("uq_service_assignment_live_target", staged.Sql, StringComparison.Ordinal);
            Assert.Contains("trg_security_mutation_service_policy_assignments", staged.Sql, StringComparison.Ordinal);
            Assert.DoesNotContain("identity_access.user_groups", staged.Sql, StringComparison.Ordinal);
            Assert.DoesNotContain("identity_access.tenant_memberships", staged.Sql, StringComparison.Ordinal);
        }

        [Theory]
        [InlineData("route-scope")]
        [InlineData("route-application")]
        [InlineData("tenant-scope")]
        public async Task Listing_rejects_foreign_boundary_before_connection(string variant)
        {
            var otherScope = Guid.NewGuid();
            var route = Route(variant == "route-scope" ? otherScope : Scope,
                variant == "route-application" ? new ApplicationKey("other-worker") : Application);
            var tenant = variant == "tenant-scope" ? new TenantReference(otherScope, Tenant.TenantId) : Tenant;
            var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                Store().ListAsync(route, Principal, tenant, Application, 0, 10, TestContext.Current.CancellationToken));
            Assert.DoesNotContain("Connection must not be opened", error.Message, StringComparison.Ordinal);
        }

        [Theory]
        [InlineData(-1, 10)]
        [InlineData(0, 0)]
        [InlineData(0, 201)]
        public async Task Listing_enforces_bounded_page_before_connection(int offset, int limit)
        {
            await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => Store().ListAsync(
                Route(), Principal, Tenant, Application, offset, limit, TestContext.Current.CancellationToken));
        }

        [Fact]
        public async Task Listing_cancellation_precedes_connection()
        {
            using var cancelled = new CancellationTokenSource();
            cancelled.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Store().ListAsync(
                Route(), Principal, Tenant, Application, 0, 10, cancelled.Token));
        }

        private static PostgreSqlServicePolicyAssignmentStore Store() => new(new MustNotOpenConnectionFactory());
        private static PostgreSqlServiceAssignedCapabilityReader Reader() => new(new MustNotOpenConnectionFactory());
        private static ResolvedDatabaseRoute Route(Guid? scope = null, ApplicationKey? application = null) => new(
            new DatabaseRouteRequest(application ?? Application, scope ?? Scope), "identity-default",
            new ConnectionSecretReference("env:IDENTITY_ACCESS_POSTGRES_DEFAULT"), 1, 1);
    }
}
