using System.Diagnostics;
using IdentityAccess.Api.Security;
using IdentityAccess.Application.Administration;
using IdentityAccess.Application.Routing;
using IdentityAccess.Application.Storage;
using IdentityAccess.Authorization;
using IdentityAccess.Domain;
using Microsoft.AspNetCore.Http;

namespace IdentityAccess.Tests.Authorization
{
    public sealed class ServicePolicyAssignmentAdministrationOperationsTests
    {
        private static readonly Guid Scope = Guid.NewGuid();
        private static readonly Guid UserId = Guid.NewGuid();
        private static readonly Guid SessionId = Guid.NewGuid();
        private static readonly Guid PrincipalId = Guid.NewGuid();
        private static readonly Guid TenantId = Guid.NewGuid();
        private static readonly Guid PolicyId = Guid.NewGuid();
        private static readonly ApplicationKey App = new("assignment-worker");
        private static readonly TenantReference Tenant = new(Scope, TenantId);
        private static readonly ServicePrincipalReference Principal = new(Scope, PrincipalId);
        private const string Feature = "service-policy-assignment";

        [Fact]
        public async Task Registration_uses_dedicated_scope_capability_and_audited_route()
        {
            var f = Fixture();
            using var activity = new Activity("assignment-registration-fixture").Start();
            var target = Guid.NewGuid();
            var result = await f.Operations.RegisterAsync(Request(), PrincipalId, TenantId, PolicyId, 2, 3,
                target, TestContext.Current.CancellationToken);
            Assert.Equal(AdministrationAccessDecision.Allowed, result.Access.Decision);
            Assert.NotNull(result.Value);
            var assignment = result.Value.Value.Assignment;
            Assert.NotEqual(Guid.Empty, assignment.AssignmentId);
            Assert.Equal(Principal, assignment.Principal);
            Assert.Equal(Tenant, assignment.Tenant);
            Assert.Equal(App, assignment.Application);
            Assert.Equal(2, assignment.PolicyVersion.Version);
            Assert.Equal(3, assignment.Model.Version);
            Assert.Equal(target, assignment.TargetScope?.ResourceScopeId);
            Assert.Equal(ServicePolicyAssignmentStatus.Pending, result.Value.Value.Status);
            Assert.Equal(1L, result.Value.Version);
            Assert.Equal(assignment, f.Store.Assignment);
            Assert.Equal(1, f.Store.Writes);
            Assert.Equal(UserId.ToString("D"), f.Store.AuditActor);
            Assert.Equal(SessionId.ToString("D"), f.Store.AuditSession);
            Assert.Same(f.Route, f.Store.Route);
            Assert.Same(f.Route, f.Authorization.Route);
            Assert.Equal(new CapabilityKey("identity-access", Feature, "write"), f.Authorization.Request?.Capability);
        }

        [Theory]
        [InlineData("read-only")]
        [InlineData("principal-write")]
        [InlineData("rbac-denied")]
        [InlineData("rbac-unavailable")]
        [InlineData("unauthenticated")]
        [InlineData("expired")]
        [InlineData("tenant-route")]
        [InlineData("foreign-scope")]
        [InlineData("foreign-application")]
        public async Task Unrelated_or_missing_authority_cannot_mutate_assignments(string variant)
        {
            var f = Fixture(feature: variant == "principal-write" ? "service-principal" : Feature,
                includeWrite: variant != "read-only",
                decision: variant == "rbac-denied" ? IdentityAuthorizationResult.Deny() :
                    variant == "rbac-unavailable" ? IdentityAuthorizationResult.Failure(
                        IdentityAuthorizationFailureCode.RbacTechnicalFailure) : IdentityAuthorizationResult.Allow(),
                authentication: variant == "unauthenticated" ?
                    AdministrationAuthenticationResult.Unauthenticated(AdministrationAuthenticationFailureCode.CredentialsMissing) :
                    variant == "expired" ? AdministrationAuthenticationResult.Authenticated(Context(DateTimeOffset.UtcNow.AddMinutes(-1))) :
                    null);
            var http = Request();
            if (variant == "tenant-route") http.Request.RouteValues["tenantId"] = TenantId.ToString("D");
            if (variant == "foreign-scope") http.Request.RouteValues["identityScopeId"] = Guid.NewGuid().ToString("D");
            if (variant == "foreign-application") http.Request.RouteValues["applicationKey"] = "other-worker";
            using var activity = new Activity("assignment-denial-fixture").Start();
            var result = await f.Operations.RegisterAsync(http, PrincipalId, TenantId, PolicyId, 1, 1,
                null, TestContext.Current.CancellationToken);
            Assert.Equal(variant switch
            {
                "unauthenticated" or "expired" => AdministrationAccessDecision.Unauthenticated,
                "rbac-unavailable" => AdministrationAccessDecision.Unavailable,
                _ => AdministrationAccessDecision.Denied
            }, result.Access.Decision);
            Assert.Null(result.Value);
            Assert.Equal(0, f.Store.Reads);
            Assert.Equal(0, f.Store.Writes);
        }

        [Fact]
        public async Task Mutation_without_audit_activity_is_refused()
        {
            var f = Fixture();
            var previous = Activity.Current;
            try
            {
                Activity.Current = null;
                var result = await f.Operations.RegisterAsync(Request(), PrincipalId, TenantId, PolicyId,
                    1, 1, null, TestContext.Current.CancellationToken);
                Assert.Equal(AdministrationAccessDecision.Unavailable, result.Access.Decision);
                Assert.Equal(0, f.Store.Writes);
            }
            finally { Activity.Current = previous; }
        }

        [Theory]
        [InlineData(ServicePolicyAssignmentStatus.Pending, ServicePolicyAssignmentStatus.Active, 1)]
        [InlineData(ServicePolicyAssignmentStatus.Pending, ServicePolicyAssignmentStatus.Revoked, 1)]
        [InlineData(ServicePolicyAssignmentStatus.Active, ServicePolicyAssignmentStatus.Revoked, 2)]
        public async Task Transition_keeps_exact_coordinates_and_expected_version(
            ServicePolicyAssignmentStatus from, ServicePolicyAssignmentStatus to, long version)
        {
            var f = Fixture();
            using var activity = new Activity("assignment-transition-fixture").Start();
            var assignment = Assignment();
            var result = await f.Operations.TransitionAsync(Request(), assignment, from, to, version,
                TestContext.Current.CancellationToken);
            Assert.Equal(AdministrationAccessDecision.Allowed, result.Access.Decision);
            Assert.NotNull(result.Value);
            Assert.Equal(assignment, result.Value.Value.Assignment);
            Assert.Equal(to, result.Value.Value.Status);
            Assert.Equal(version + 1, result.Value.Version);
            Assert.Equal(version, f.Store.ExpectedVersion);
            Assert.Equal(1, f.Store.Writes);
            Assert.Same(f.Route, f.Store.Route);
            Assert.Equal(new CapabilityKey("identity-access", Feature, "write"), f.Authorization.Request?.Capability);
        }

        [Theory]
        [InlineData("scope")]
        [InlineData("application")]
        public async Task Foreign_assignment_is_never_read_or_mutated(string variant)
        {
            var f = Fixture();
            var assignment = Assignment(variant == "scope" ? Guid.NewGuid() : Scope,
                variant == "application" ? new ApplicationKey("other-worker") : App);
            using var activity = new Activity("foreign-assignment-fixture").Start();
            var token = TestContext.Current.CancellationToken;
            var read = await f.Operations.GetAsync(Request(), assignment, token);
            var write = await f.Operations.TransitionAsync(Request(), assignment,
                ServicePolicyAssignmentStatus.Active, ServicePolicyAssignmentStatus.Revoked, 2, token);
            Assert.Null(read.Value);
            Assert.Equal(AdministrationAccessDecision.Denied, write.Access.Decision);
            Assert.Null(write.Value);
            Assert.Equal(0, f.Store.Reads);
            Assert.Equal(0, f.Store.Writes);
        }

        [Theory]
        [InlineData("negative-version")]
        [InlineData("overflow-version")]
        [InlineData("terminal")]
        public async Task Invalid_transition_is_rejected_before_mutation(string variant)
        {
            var f = Fixture();
            using var activity = new Activity("invalid-assignment-transition-fixture").Start();
            var token = TestContext.Current.CancellationToken;
            if (variant == "terminal")
                await Assert.ThrowsAsync<InvalidOperationException>(() => f.Operations.TransitionAsync(Request(), Assignment(),
                    ServicePolicyAssignmentStatus.Revoked, ServicePolicyAssignmentStatus.Active, 3, token).AsTask());
            else
                await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => f.Operations.TransitionAsync(Request(), Assignment(),
                    ServicePolicyAssignmentStatus.Pending, ServicePolicyAssignmentStatus.Active,
                    variant == "overflow-version" ? long.MaxValue : 0, token).AsTask());
            Assert.Equal(0, f.Store.Writes);
        }

        [Fact]
        public async Task Concurrency_failure_remains_a_mutation_failure()
        {
            var f = Fixture();
            f.Store.MutationFailure = new IdentityConcurrencyException();
            using var activity = new Activity("assignment-conflict-fixture").Start();
            await Assert.ThrowsAsync<IdentityConcurrencyException>(() => f.Operations.TransitionAsync(
                Request(), Assignment(), ServicePolicyAssignmentStatus.Active, ServicePolicyAssignmentStatus.Revoked,
                2, TestContext.Current.CancellationToken).AsTask());
            Assert.Equal(1, f.Store.Writes);
        }

        [Theory]
        [InlineData("create")]
        [InlineData("transition")]
        public async Task Unexpected_mutation_version_is_not_returned_as_success(string variant)
        {
            var f = Fixture();
            f.Store.CreateVersion = 2;
            f.Store.TransitionVersion = 9;
            using var activity = new Activity("assignment-readback-fixture").Start();
            var token = TestContext.Current.CancellationToken;
            if (variant == "create")
                await Assert.ThrowsAsync<InvalidOperationException>(() => f.Operations.RegisterAsync(Request(),
                    PrincipalId, TenantId, PolicyId, 1, 1, null, token).AsTask());
            else
                await Assert.ThrowsAsync<InvalidOperationException>(() => f.Operations.TransitionAsync(Request(), Assignment(),
                    ServicePolicyAssignmentStatus.Pending, ServicePolicyAssignmentStatus.Active, 1, token).AsTask());
        }

        [Fact]
        public async Task Read_only_authority_can_list_retained_assignments()
        {
            var f = Fixture(includeWrite: false);
            var assignment = Assignment();
            f.Store.Records = [new VersionedRecord<ServicePolicyAssignmentRegistration>(
                new ServicePolicyAssignmentRegistration(assignment, ServicePolicyAssignmentStatus.Revoked), 3)];
            var result = await f.Operations.ListAsync(Request(), PrincipalId, TenantId, 5, 10,
                TestContext.Current.CancellationToken);
            Assert.Equal(AdministrationAccessDecision.Allowed, result.Access.Decision);
            Assert.NotNull(result.Value);
            Assert.Equal(assignment, Assert.Single(result.Value).Value.Assignment);
            Assert.Equal(ServicePolicyAssignmentStatus.Revoked, Assert.Single(result.Value).Value.Status);
            Assert.Equal(Principal, f.Store.ListedPrincipal);
            Assert.Equal(Tenant, f.Store.ListedTenant);
            Assert.Equal((5, 10), f.Store.Page);
            Assert.Same(f.Route, f.Store.Route);
            Assert.Equal(new CapabilityKey("identity-access", Feature, "read"), f.Authorization.Request?.Capability);
            Assert.Equal(0, f.Store.Writes);
        }

        [Theory]
        [InlineData(-1, 10)]
        [InlineData(0, 0)]
        [InlineData(0, 201)]
        public async Task Invalid_paging_is_refused_before_store(int offset, int limit)
        {
            var f = Fixture();
            await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => f.Operations.ListAsync(Request(),
                PrincipalId, TenantId, offset, limit, TestContext.Current.CancellationToken).AsTask());
            Assert.Equal(0, f.Store.Reads);
        }

        [Theory]
        [InlineData("tenant")]
        [InlineData("principal")]
        [InlineData("application")]
        [InlineData("version")]
        [InlineData("overflow-page")]
        public async Task Listing_rejects_foreign_or_invalid_store_readback(string variant)
        {
            var f = Fixture();
            var assignment = Assignment(app: variant == "application" ? new ApplicationKey("other-worker") : App,
                tenantId: variant == "tenant" ? Guid.NewGuid() : TenantId,
                principalId: variant == "principal" ? Guid.NewGuid() : PrincipalId);
            var record = new VersionedRecord<ServicePolicyAssignmentRegistration>(
                new ServicePolicyAssignmentRegistration(assignment), variant == "version" ? 0 : 1);
            f.Store.Records = variant == "overflow-page" ? [record, record] : [record];
            await Assert.ThrowsAsync<InvalidOperationException>(() => f.Operations.ListAsync(Request(),
                PrincipalId, TenantId, 0, 1, TestContext.Current.CancellationToken).AsTask());
        }

        [Fact]
        public async Task Exact_readback_rejects_different_assignment()
        {
            var f = Fixture();
            f.Store.Record = new VersionedRecord<ServicePolicyAssignmentRegistration>(
                new ServicePolicyAssignmentRegistration(Assignment()), 1);
            await Assert.ThrowsAsync<InvalidOperationException>(() => f.Operations.GetAsync(Request(), Assignment(),
                TestContext.Current.CancellationToken).AsTask());
        }

        [Fact]
        public async Task Cancellation_prevents_store_access()
        {
            var f = Fixture();
            using var cancelled = new CancellationTokenSource();
            cancelled.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => f.Operations.GetAsync(Request(),
                Assignment(), cancelled.Token).AsTask());
            Assert.Equal(0, f.Store.Reads);
        }

        private static ServicePolicyAssignment Assignment(Guid? scope = null, ApplicationKey? app = null,
            Guid? tenantId = null, Guid? principalId = null)
        {
            var selectedScope = scope ?? Scope;
            var selectedApp = app ?? App;
            return new ServicePolicyAssignment(Guid.NewGuid(),
                new ServicePrincipalReference(selectedScope, principalId ?? PrincipalId),
                new TenantReference(selectedScope, tenantId ?? TenantId), selectedApp,
                new ManagedPolicyVersionReference(new ManagedPolicyReference(selectedScope, selectedApp, PolicyId), 1),
                new ApplicationSecurityModelReference(selectedScope, selectedApp, 1));
        }

        private static DefaultHttpContext Request()
        {
            var http = new DefaultHttpContext();
            http.Request.RouteValues["identityScopeId"] = Scope.ToString("D");
            http.Request.RouteValues["applicationKey"] = App.Value;
            return http;
        }

        private static AdministrationRequestContext Context(DateTimeOffset expires) =>
            new(new SubjectReference(Scope, UserId), SessionId, "fixture-admin", App, "local-session", expires);

        private static (ServicePolicyAssignmentAdministrationOperations Operations,
            ServicePolicyAssignmentAdministrationTestStore Store, ResolvedDatabaseRoute Route,
            ServicePrincipalTestScopeAuthorization Authorization) Fixture(
                string feature = Feature, bool includeWrite = true, IdentityAuthorizationResult? decision = null,
                AdministrationAuthenticationResult? authentication = null)
        {
            var capabilities = new List<ApplicationSecurityManifestCapability>
            {
                new(new CapabilityKey("identity-access", feature, "read"), "Read assignments")
            };
            if (includeWrite)
                capabilities.Add(new ApplicationSecurityManifestCapability(
                    new CapabilityKey("identity-access", feature, "write"), "Manage assignments"));
            var manifest = new ApplicationSecurityManifest(1, App, 1, "fixture", ["admin"], capabilities);
            var hash = new ApplicationSecurityManifestFingerprint().Compute(manifest);
            var registered = new RegisteredApplicationSecurityModel(Scope, manifest, hash);
            var route = new ResolvedDatabaseRoute(new DatabaseRouteRequest(App, Scope), "identity-default",
                new ConnectionSecretReference("env:IDENTITY_ACCESS_POSTGRES_DEFAULT"), 1, 1);
            var authorization = new ServicePrincipalTestScopeAuthorization(decision ?? IdentityAuthorizationResult.Allow());
            var guard = new ServicePrincipalAdministrationGuard(
                new RbacAdministrationTestContextResolver(authentication ??
                    AdministrationAuthenticationResult.Authenticated(Context(DateTimeOffset.UtcNow.AddMinutes(10)))),
                authorization, new ServicePrincipalTestRouteResolver(route), new ServicePrincipalTestCatalogStore(registered),
                new AdministrationAuthorizationOptions("fixture", "admin"), registered.Reference, hash, TimeProvider.System);
            var store = new ServicePolicyAssignmentAdministrationTestStore();
            return (new ServicePolicyAssignmentAdministrationOperations(guard, store), store, route, authorization);
        }
    }
}
