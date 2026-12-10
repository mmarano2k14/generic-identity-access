using System.Diagnostics;
using IdentityAccess.Api.Security;
using IdentityAccess.Application.Administration;
using IdentityAccess.Application.Authentication;
using IdentityAccess.Application.Routing;
using IdentityAccess.Application.Security;
using IdentityAccess.Authorization;
using IdentityAccess.Domain;
using IdentityAccess.Infrastructure.Authentication;
using Microsoft.AspNetCore.Http;

namespace IdentityAccess.Tests.Authorization
{
    public sealed class ServiceAccessTokenAdministrationOperationsTests
    {
        private static readonly Guid Scope = Guid.NewGuid();
        private static readonly Guid UserId = Guid.NewGuid();
        private static readonly Guid SessionId = Guid.NewGuid();
        private static readonly Guid TokenId = Guid.NewGuid();
        private static readonly ApplicationKey App = new("token-admin-worker");
        private static readonly ServiceClientPlacement Placement = new(Guid.NewGuid(),
            new ServicePrincipalReference(Scope, Guid.NewGuid()), App);
        private static readonly DateTimeOffset IssuedAt = new(2026, 12, 10, 12, 0, 0, TimeSpan.Zero);
        private const string Feature = "service-access-token";

        [Fact]
        public async Task Revocation_uses_dedicated_authority_and_exact_human_actor()
        {
            var f = Fixture();
            var correlation = Guid.NewGuid().ToString("D");
            using var activity = new Activity("token-revocation-fixture").Start();
            activity.SetTag(SecurityAuditActivityTagNames.CorrelationId, correlation);
            f.Store.Record = Record(revoked: true);
            var result = await f.Operations.RevokeAsync(Request(), Placement.ClientId, TokenId,
                TestContext.Current.CancellationToken);
            Assert.Equal(AdministrationAccessDecision.Allowed, result.Access.Decision);
            Assert.Equal(f.Store.Record, result.Value);
            Assert.Equal(1, f.Store.Writes);
            Assert.Equal(0, f.Store.Reads);
            Assert.Same(f.Route, f.Store.Route);
            Assert.Same(f.Route, f.Authorization.Route);
            Assert.Equal(Placement, f.Store.Placement);
            Assert.Equal(TokenId, f.Store.TokenId);
            Assert.Equal(new CapabilityKey("identity-access", Feature, "write"), f.Authorization.Request?.Capability);
            var actor = Assert.IsType<ServiceTokenRevocationActor>(f.Store.Actor);
            Assert.Equal(new SubjectReference(Scope, UserId), actor.Subject);
            Assert.Equal(SessionId, actor.SessionId);
            Assert.Equal(App, actor.Application);
            Assert.Equal("fixture-human", actor.ClientId);
            Assert.Equal("local-session", actor.AuthenticationContextKey);
            Assert.Equal(correlation, actor.CorrelationId);
        }

        [Theory]
        [InlineData("read-only")]
        [InlineData("principal-write")]
        [InlineData("client-write")]
        [InlineData("assignment-write")]
        [InlineData("rbac-denied")]
        [InlineData("rbac-unavailable")]
        [InlineData("unauthenticated")]
        [InlineData("expired")]
        [InlineData("tenant-route")]
        [InlineData("foreign-scope")]
        [InlineData("foreign-application")]
        public async Task Missing_or_unrelated_authority_never_accesses_token_store(string variant)
        {
            var f = Fixture(feature: variant switch
            {
                "principal-write" => "service-principal",
                "client-write" => "service-client",
                "assignment-write" => "service-policy-assignment",
                _ => Feature
            }, includeWrite: variant != "read-only",
                decision: variant == "rbac-denied" ? IdentityAuthorizationResult.Deny() :
                    variant == "rbac-unavailable" ? IdentityAuthorizationResult.Failure(
                        IdentityAuthorizationFailureCode.RbacTechnicalFailure) : IdentityAuthorizationResult.Allow(),
                authentication: variant == "unauthenticated" ?
                    AdministrationAuthenticationResult.Unauthenticated(AdministrationAuthenticationFailureCode.CredentialsMissing) :
                    variant == "expired" ? AdministrationAuthenticationResult.Authenticated(Context(DateTimeOffset.UtcNow.AddMinutes(-1))) : null);
            var request = Request();
            if (variant == "tenant-route") request.Request.RouteValues["tenantId"] = Guid.NewGuid().ToString("D");
            if (variant == "foreign-scope") request.Request.RouteValues["identityScopeId"] = Guid.NewGuid().ToString("D");
            if (variant == "foreign-application") request.Request.RouteValues["applicationKey"] = "other-worker";
            using var activity = new Activity("token-revocation-denial-fixture").Start();
            var result = await f.Operations.RevokeAsync(request, Placement.ClientId, TokenId,
                TestContext.Current.CancellationToken);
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

        [Theory]
        [InlineData("unknown")]
        [InlineData("scope")]
        [InlineData("application")]
        public async Task Unreserved_or_foreign_client_never_reaches_storage(string variant)
        {
            var placement = variant switch
            {
                "scope" => new ServiceClientPlacement(Placement.RegistrationId,
                    new ServicePrincipalReference(Guid.NewGuid(), Placement.Principal.ServicePrincipalId), App),
                "application" => new ServiceClientPlacement(Placement.RegistrationId, Placement.Principal,
                    new ApplicationKey("other-worker")),
                _ => Placement
            };
            var f = Fixture(inventory: variant == "unknown" ? [] : [placement]);
            using var activity = new Activity("foreign-token-fixture").Start();
            var token = TestContext.Current.CancellationToken;
            Assert.Null((await f.Operations.GetAsync(Request(), placement.ClientId, TokenId, token)).Value);
            Assert.Null((await f.Operations.ListAsync(Request(), placement.ClientId, 0, 10, token)).Value);
            var result = await f.Operations.RevokeAsync(Request(), placement.ClientId, TokenId, token);
            Assert.Equal(AdministrationAccessDecision.Denied, result.Access.Decision);
            Assert.Null(result.Value);
            Assert.Equal(0, f.Store.Reads);
            Assert.Equal(0, f.Store.Writes);
        }

        [Fact]
        public async Task Missing_audit_activity_blocks_mutation()
        {
            var f = Fixture();
            var previous = Activity.Current;
            try
            {
                Activity.Current = null;
                var result = await f.Operations.RevokeAsync(Request(), Placement.ClientId, TokenId,
                    TestContext.Current.CancellationToken);
                Assert.Equal(AdministrationAccessDecision.Unavailable, result.Access.Decision);
                Assert.Equal(0, f.Store.Writes);
            }
            finally { Activity.Current = previous; }
        }

        [Fact]
        public async Task Read_only_authority_can_read_retained_revoked_metadata()
        {
            var f = Fixture(includeWrite: false);
            var record = Record(revoked: true);
            f.Store.Record = record;
            f.Store.Records = [record];
            var token = TestContext.Current.CancellationToken;
            var read = await f.Operations.GetAsync(Request(), Placement.ClientId, TokenId, token);
            Assert.Equal(AdministrationAccessDecision.Allowed, read.Access.Decision);
            Assert.Equal(f.Store.Record, read.Value);
            var list = await f.Operations.ListAsync(Request(), Placement.ClientId, 5, 10, token);
            Assert.Equal(AdministrationAccessDecision.Allowed, list.Access.Decision);
            Assert.NotNull(list.Value);
            Assert.Equal(f.Store.Record, Assert.Single(list.Value));
            Assert.Equal((5, 10), f.Store.Page);
            Assert.Same(f.Route, f.Store.Route);
            Assert.Equal(2, f.Store.Reads);
            Assert.Equal(0, f.Store.Writes);
            Assert.Equal(new CapabilityKey("identity-access", Feature, "read"), f.Authorization.Request?.Capability);
        }

        [Fact]
        public async Task Missing_or_already_revoked_target_is_not_reported_as_success()
        {
            var f = Fixture();
            using var activity = new Activity("token-not-found-fixture").Start();
            var result = await f.Operations.RevokeAsync(Request(), Placement.ClientId, TokenId,
                TestContext.Current.CancellationToken);
            Assert.Equal(AdministrationAccessDecision.Denied, result.Access.Decision);
            Assert.Equal(AdministrationAccessFailureCode.AuthorizationTargetUnavailable, result.Access.FailureCode);
            Assert.Null(result.Value);
            Assert.Equal(1, f.Store.Writes);
        }

        [Theory]
        [InlineData("foreign-token")]
        [InlineData("foreign-placement")]
        [InlineData("nonterminal")]
        public async Task Invalid_revocation_readback_never_returns_success(string variant)
        {
            var f = Fixture();
            f.Store.Record = Record(revoked: variant != "nonterminal",
                id: variant == "foreign-token" ? Guid.NewGuid() : TokenId,
                placement: variant == "foreign-placement" ?
                    new ServiceClientPlacement(Guid.NewGuid(), Placement.Principal, App) : Placement);
            using var activity = new Activity("token-readback-fixture").Start();
            await Assert.ThrowsAsync<InvalidOperationException>(() => f.Operations.RevokeAsync(
                Request(), Placement.ClientId, TokenId, TestContext.Current.CancellationToken).AsTask());
        }

        [Theory]
        [InlineData("foreign-placement")]
        [InlineData("duplicate")]
        [InlineData("overflow")]
        public async Task Listing_rejects_invalid_projection(string variant)
        {
            var f = Fixture();
            var record = Record(placement: variant == "foreign-placement" ?
                new ServiceClientPlacement(Guid.NewGuid(), Placement.Principal, App) : Placement);
            f.Store.Records = variant switch
            {
                "duplicate" => [record, record],
                "overflow" => [record, Record(id: Guid.NewGuid())],
                _ => [record]
            };
            await Assert.ThrowsAsync<InvalidOperationException>(() => f.Operations.ListAsync(
                Request(), Placement.ClientId, 0, variant == "overflow" ? 1 : 10,
                TestContext.Current.CancellationToken).AsTask());
        }

        [Theory]
        [InlineData(-1, 10)]
        [InlineData(0, 0)]
        [InlineData(0, 201)]
        public async Task Invalid_paging_stops_before_storage(int offset, int limit)
        {
            var f = Fixture();
            await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => f.Operations.ListAsync(
                Request(), Placement.ClientId, offset, limit, TestContext.Current.CancellationToken).AsTask());
            Assert.Equal(0, f.Store.Reads);
        }

        [Fact]
        public async Task Unknown_commit_outcome_remains_a_technical_exception()
        {
            var f = Fixture();
            f.Store.MutationFailure = new TimeoutException("fixture commit outcome uncertain");
            using var activity = new Activity("uncertain-token-revocation-fixture").Start();
            await Assert.ThrowsAsync<TimeoutException>(() => f.Operations.RevokeAsync(
                Request(), Placement.ClientId, TokenId, TestContext.Current.CancellationToken).AsTask());
            Assert.Equal(1, f.Store.Writes);
        }

        [Fact]
        public async Task Cancellation_prevents_store_access()
        {
            var f = Fixture();
            using var cancelled = new CancellationTokenSource();
            cancelled.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => f.Operations.GetAsync(
                Request(), Placement.ClientId, TokenId, cancelled.Token).AsTask());
            Assert.Equal(0, f.Store.Reads);
        }

        private static ServiceAccessTokenAdministrationRecord Record(bool revoked = false,
            Guid? id = null, ServiceClientPlacement? placement = null) =>
            new(id ?? TokenId, placement ?? Placement, Guid.NewGuid(), IssuedAt,
                IssuedAt.AddMinutes(5), revoked ? IssuedAt.AddSeconds(10) : null);

        private static AdministrationRequestContext Context(DateTimeOffset expires) =>
            new(new SubjectReference(Scope, UserId), SessionId, "fixture-human", App, "local-session", expires);

        private static DefaultHttpContext Request()
        {
            var http = new DefaultHttpContext();
            http.Request.RouteValues["identityScopeId"] = Scope.ToString("D");
            http.Request.RouteValues["applicationKey"] = App.Value;
            return http;
        }

        private static (ServiceAccessTokenAdministrationOperations Operations,
            ServiceAccessTokenAdministrationTestStore Store, ResolvedDatabaseRoute Route,
            ServicePrincipalTestScopeAuthorization Authorization) Fixture(string feature = Feature,
                bool includeWrite = true, IdentityAuthorizationResult? decision = null,
                AdministrationAuthenticationResult? authentication = null,
                ServiceClientPlacement[]? inventory = null)
        {
            var capabilities = new List<ApplicationSecurityManifestCapability>
            {
                new(new CapabilityKey("identity-access", feature, "read"), "Read token metadata")
            };
            if (includeWrite)
                capabilities.Add(new(new CapabilityKey("identity-access", feature, "write"), "Revoke tokens"));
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
            var humans = new ConfiguredAuthenticationClientRegistry([new AuthenticationClientRegistration(
                "fixture-human", App, "login-context", ["https://fixture.example.test/callback"])]);
            const string issuer = "https://identity.example.test";
            var snapshot = ServiceClientInventorySnapshot.Create(issuer, 1, inventory ?? [Placement]);
            var store = new ServiceAccessTokenAdministrationTestStore();
            return (new ServiceAccessTokenAdministrationOperations(guard,
                snapshot.CreatePinnedRegistry(issuer, 1, snapshot.Sha256, humans), store),
                store, route, authorization);
        }
    }
}
