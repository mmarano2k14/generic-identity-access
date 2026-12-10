using System.Diagnostics;
using IdentityAccess.Api.Security;
using IdentityAccess.Application.Authorization;
using IdentityAccess.Application.Routing;
using IdentityAccess.Application.Storage;
using IdentityAccess.Application.Security;
using IdentityAccess.Authorization;
using IdentityAccess.Domain;
using IdentityAccess.Rbac;
using Microsoft.AspNetCore.Http;

namespace IdentityAccess.Tests.Authorization
{
    public sealed class ServicePrincipalAdministrationGuardTests
    {
        private static readonly Guid Scope = Guid.Parse("00000000-0000-4000-8000-000000000041");
        private static readonly Guid User = Guid.Parse("00000000-0000-4000-8000-000000000042");
        private static readonly Guid Session = Guid.Parse("00000000-0000-4000-8000-000000000043");
        private static readonly ApplicationKey Application = new("example-worker");
        private static readonly ApplicationSecurityModelReference Model = new(Scope, Application, 7);
        private static readonly string Hash = new('a', 64);
        private static readonly AdministrationAuthorizationOptions Options = new("example-project", "example-namespace");

        [Theory]
        [InlineData(false, "read")]
        [InlineData(true, "write")]
        public async Task AuthorizedOperationUsesExactPinnedCatalogAndIdentityScopeCapability(bool write, string action)
        {
            var catalog = new ServicePrincipalTestCatalogStore(Registered());
            var authorization = new ServicePrincipalTestScopeAuthorization(IdentityAuthorizationResult.Allow());
            var route = new ServicePrincipalTestRouteResolver(Route());
            var guard = Guard(catalog, authorization, route);
            using var activity = new Activity("service-principal-admission-test").Start();

            var result = await Evaluate(guard, Request(), write);

            Assert.Equal(AdministrationAccessDecision.Allowed, result.Decision);
            Assert.Equal(Model, catalog.RequestedModel);
            Assert.Equal(route.Request, catalog.Route?.Request);
            Assert.Same(catalog.Route, authorization.Route);
            var request = Assert.IsType<IdentityScopeAuthorizationRequest>(authorization.Request);
            Assert.Equal(Scope, request.IdentityScopeId);
            Assert.Equal(new SubjectReference(Scope, User), request.Subject);
            Assert.Equal(Application, request.Application);
            Assert.Equal("example-project", request.RbacProject);
            Assert.Equal("example-namespace", request.RbacNamespace);
            Assert.Equal(new CapabilityKey("identity-access", "service-principal", action), request.Capability);
            Assert.Equal(User.ToString("D"), activity.GetTagItem(SecurityAuditActivityTagNames.ActorUserId));
            Assert.Equal(Session.ToString("D"), activity.GetTagItem(SecurityAuditActivityTagNames.ActorSessionId));
        }

        [Theory]
        [InlineData("missing-scope")]
        [InlineData("missing-application")]
        [InlineData("foreign-scope")]
        [InlineData("foreign-application")]
        [InlineData("tenant-route")]
        public async Task WrongRequestBoundaryStopsBeforeCatalogOrRbac(string variant)
        {
            var http = Request();
            switch (variant)
            {
                case "missing-scope": http.Request.RouteValues.Remove("identityScopeId"); break;
                case "missing-application": http.Request.RouteValues.Remove("applicationKey"); break;
                case "foreign-scope": http.Request.RouteValues["identityScopeId"] = Guid.NewGuid().ToString("D"); break;
                case "foreign-application": http.Request.RouteValues["applicationKey"] = "other-worker"; break;
                case "tenant-route": http.Request.RouteValues["tenantId"] = Guid.NewGuid().ToString("D"); break;
            }

            var catalog = new ServicePrincipalTestCatalogStore(Registered());
            var authorization = new ServicePrincipalTestScopeAuthorization(IdentityAuthorizationResult.Allow());
            var route = new ServicePrincipalTestRouteResolver(Route());
            var result = await Evaluate(Guard(catalog, authorization, route), http, true);
            Assert.Equal(AdministrationAccessDecision.Denied, result.Decision);
            Assert.Null(route.Request);
            Assert.Null(catalog.RequestedModel);
            Assert.Null(authorization.Request);
        }

        [Theory]
        [InlineData("unauthenticated", AdministrationAccessDecision.Unauthenticated)]
        [InlineData("expired", AdministrationAccessDecision.Unauthenticated)]
        [InlineData("unavailable", AdministrationAccessDecision.Unavailable)]
        public async Task MissingCurrentAuthenticationStopsBeforeCatalogAndRbac(string variant, AdministrationAccessDecision expected)
        {
            var authentication = variant switch
            {
                "expired" => AdministrationAuthenticationResult.Authenticated(Context(DateTimeOffset.UtcNow.AddMinutes(-1))),
                "unavailable" => AdministrationAuthenticationResult.Unavailable(AdministrationAuthenticationFailureCode.AuthenticationUnavailable),
                _ => AdministrationAuthenticationResult.Unauthenticated(AdministrationAuthenticationFailureCode.CredentialsMissing)
            };
            var catalog = new ServicePrincipalTestCatalogStore(Registered());
            var authorization = new ServicePrincipalTestScopeAuthorization(IdentityAuthorizationResult.Allow());
            var route = new ServicePrincipalTestRouteResolver(Route());
            var result = await Evaluate(Guard(catalog, authorization, route, authentication), Request(), true);
            Assert.Equal(expected, result.Decision);
            Assert.Null(route.Request);
            Assert.Null(catalog.RequestedModel);
            Assert.Null(authorization.Request);
        }

        [Theory]
        [InlineData("missing-model", AdministrationAccessDecision.Unavailable)]
        [InlineData("wrong-version", AdministrationAccessDecision.Unavailable)]
        [InlineData("wrong-hash", AdministrationAccessDecision.Unavailable)]
        [InlineData("wrong-project", AdministrationAccessDecision.Unavailable)]
        [InlineData("wrong-namespace", AdministrationAccessDecision.Unavailable)]
        [InlineData("undeclared-write", AdministrationAccessDecision.Denied)]
        public async Task ModelPinAndCapabilityMustMatchBeforeRbac(string variant, AdministrationAccessDecision expected)
        {
            var model = variant switch
            {
                "missing-model" => null,
                "wrong-version" => Registered(version: 6),
                "wrong-hash" => Registered(hash: new string('b', 64)),
                "wrong-project" => Registered(project: "other-project"),
                "wrong-namespace" => Registered(rbacNamespace: "other-namespace"),
                "undeclared-write" => Registered(includeWrite: false),
                _ => throw new ArgumentOutOfRangeException(nameof(variant))
            };
            var catalog = new ServicePrincipalTestCatalogStore(model);
            var authorization = new ServicePrincipalTestScopeAuthorization(IdentityAuthorizationResult.Allow());
            var result = await Evaluate(Guard(catalog, authorization, new ServicePrincipalTestRouteResolver(Route())), Request(), true);
            Assert.Equal(expected, result.Decision);
            Assert.Null(authorization.Request);
        }

        [Fact]
        public async Task MismatchedRouteStopsBeforeCatalog()
        {
            var catalog = new ServicePrincipalTestCatalogStore(Registered());
            var authorization = new ServicePrincipalTestScopeAuthorization(IdentityAuthorizationResult.Allow());
            var route = new ServicePrincipalTestRouteResolver(Route(new ApplicationKey("other-worker")));
            var result = await Evaluate(Guard(catalog, authorization, route), Request(), true);
            Assert.Equal(AdministrationAccessDecision.Unavailable, result.Decision);
            Assert.Null(catalog.RequestedModel);
            Assert.Null(authorization.Request);
        }

        [Theory]
        [InlineData(false, AdministrationAccessDecision.Denied)]
        [InlineData(true, AdministrationAccessDecision.Unavailable)]
        public async Task RbacDenialAndTechnicalFailureRemainDistinct(bool unavailable, AdministrationAccessDecision expected)
        {
            var authorization = new ServicePrincipalTestScopeAuthorization(unavailable
                ? IdentityAuthorizationResult.Failure(IdentityAuthorizationFailureCode.RbacTechnicalFailure)
                : IdentityAuthorizationResult.Deny());
            var guard = Guard(new ServicePrincipalTestCatalogStore(Registered()), authorization,
                new ServicePrincipalTestRouteResolver(Route()));
            var result = await Evaluate(guard, Request(), true);
            Assert.Equal(expected, result.Decision);
            Assert.NotNull(authorization.Request);
        }

        [Fact]
        public async Task GovernedRegistrationReusesTheExactRouteAndProjectsActorAtStorageBoundary()
        {
            var snapshot = Route();
            var catalog = new ServicePrincipalTestCatalogStore(Registered());
            var authorization = new ServicePrincipalTestScopeAuthorization(IdentityAuthorizationResult.Allow());
            var store = new ServicePrincipalTestDirectoryStore();
            var operations = new ServicePrincipalAdministrationOperations(
                Guard(catalog, authorization, new ServicePrincipalTestRouteResolver(snapshot)), store);
            using var activity = new Activity("governed-registration").Start();

            var result = await operations.RegisterAsync(Request(), "Worker A", TestContext.Current.CancellationToken);

            Assert.Equal(AdministrationAccessDecision.Allowed, result.Access.Decision);
            Assert.NotNull(result.Value);
            Assert.Equal(1L, result.Value.Version);
            Assert.Same(snapshot, catalog.Route);
            Assert.Same(snapshot, authorization.Route);
            Assert.Same(snapshot, store.Route);
            Assert.Equal(1, store.Calls);
            Assert.Equal("register", store.Operation);
            var registration = Assert.IsType<ServicePrincipal>(store.Registration);
            Assert.Equal(Scope, registration.Reference.IdentityScopeId);
            Assert.NotEqual(Guid.Empty, registration.Reference.ServicePrincipalId);
            Assert.Equal(Application, registration.Application);
            Assert.Equal(ServicePrincipalStatus.Pending, registration.Status);
            Assert.Equal(User.ToString("D"), store.AuditActor);
            Assert.Equal(Session.ToString("D"), store.AuditSession);
        }

        [Fact]
        public async Task EveryOperationReauthorizesAndUsesItsExactCapabilityAndVersion()
        {
            var snapshot = Route();
            var authorization = new ServicePrincipalTestScopeAuthorization(IdentityAuthorizationResult.Allow());
            var store = new ServicePrincipalTestDirectoryStore();
            var operations = new ServicePrincipalAdministrationOperations(
                Guard(new ServicePrincipalTestCatalogStore(Registered()), authorization,
                    new ServicePrincipalTestRouteResolver(snapshot)), store);
            var token = TestContext.Current.CancellationToken;
            var id = Guid.NewGuid();
            using var activity = new Activity("governed-directory").Start();

            var read = await operations.GetAsync(Request(), id, token);
            Assert.Equal(AdministrationAccessDecision.Allowed, read.Access.Decision);
            Assert.Null(read.Value);
            Assert.Equal("get", store.Operation);
            Assert.Equal(new ServicePrincipalReference(Scope, id), store.Reference);
            Assert.Equal("read", authorization.Request?.Capability.Action);

            var list = await operations.ListAsync(Request(), 2, 10, token);
            Assert.Equal(AdministrationAccessDecision.Allowed, list.Access.Decision);
            Assert.NotNull(list.Value);
            Assert.Empty(list.Value);
            Assert.Equal("list", store.Operation);
            Assert.Equal(2, store.Offset);
            Assert.Equal(10, store.Limit);
            Assert.Equal("read", authorization.Request?.Capability.Action);

            var transitioned = await operations.TransitionAsync(Request(), id,
                ServicePrincipalStatus.Active, ServicePrincipalStatus.Suspended, 7, token);
            Assert.Equal(AdministrationAccessDecision.Allowed, transitioned.Access.Decision);
            Assert.NotNull(transitioned.Value);
            Assert.Equal(8L, transitioned.Value.Version);
            Assert.Equal("transition", store.Operation);
            Assert.Equal("write", authorization.Request?.Capability.Action);
            Assert.Equal(ServicePrincipalStatus.Active, store.ExpectedStatus);
            Assert.Equal(ServicePrincipalStatus.Suspended, store.NextStatus);
            Assert.Equal(7L, store.ExpectedVersion);
            Assert.Equal(3, authorization.Calls);
            Assert.Equal(3, store.Calls);
            Assert.Same(snapshot, store.Route);
        }

        [Theory]
        [InlineData(false, AdministrationAccessDecision.Denied)]
        [InlineData(true, AdministrationAccessDecision.Unavailable)]
        public async Task RefusedAdmissionDoesNotCallAnyDirectoryOperation(bool unavailable, AdministrationAccessDecision expected)
        {
            var authorization = new ServicePrincipalTestScopeAuthorization(unavailable
                ? IdentityAuthorizationResult.Failure(IdentityAuthorizationFailureCode.RbacTechnicalFailure)
                : IdentityAuthorizationResult.Deny());
            var store = new ServicePrincipalTestDirectoryStore();
            var operations = new ServicePrincipalAdministrationOperations(
                Guard(new ServicePrincipalTestCatalogStore(Registered()), authorization,
                    new ServicePrincipalTestRouteResolver(Route())), store);
            var token = TestContext.Current.CancellationToken;
            using var activity = new Activity("refused-directory").Start();

            var registered = await operations.RegisterAsync(Request(), "Worker", token);
            var listed = await operations.ListAsync(Request(), 0, 10, token);
            var read = await operations.GetAsync(Request(), Guid.NewGuid(), token);
            var transition = await operations.TransitionAsync(Request(), Guid.NewGuid(),
                ServicePrincipalStatus.Pending, ServicePrincipalStatus.Active, 1, token);

            Assert.Equal(expected, registered.Access.Decision);
            Assert.Equal(expected, listed.Access.Decision);
            Assert.Equal(expected, read.Access.Decision);
            Assert.Equal(expected, transition.Access.Decision);
            Assert.Null(registered.Value);
            Assert.Null(listed.Value);
            Assert.Null(read.Value);
            Assert.Null(transition.Value);
            Assert.Equal(0, store.Calls);
        }

        [Fact]
        public async Task MutationWithoutAuditActivityIsNotExecuted()
        {
            var authorization = new ServicePrincipalTestScopeAuthorization(IdentityAuthorizationResult.Allow());
            var store = new ServicePrincipalTestDirectoryStore();
            var operations = new ServicePrincipalAdministrationOperations(
                Guard(new ServicePrincipalTestCatalogStore(Registered()), authorization,
                    new ServicePrincipalTestRouteResolver(Route())), store);
            var prior = Activity.Current;
            try
            {
                Activity.Current = null;
                var result = await operations.RegisterAsync(Request(), "Worker", TestContext.Current.CancellationToken);
                Assert.Equal(AdministrationAccessDecision.Unavailable, result.Access.Decision);
                Assert.Null(result.Value);
                Assert.Equal(0, store.Calls);
            }
            finally
            {
                Activity.Current = prior;
            }
        }

        [Fact]
        public async Task MutationConcurrencyFailureIsNotConvertedToAuthorizationFailure()
        {
            var store = new ServicePrincipalTestDirectoryStore { Failure = new IdentityConcurrencyException() };
            var operations = new ServicePrincipalAdministrationOperations(
                Guard(new ServicePrincipalTestCatalogStore(Registered()),
                    new ServicePrincipalTestScopeAuthorization(IdentityAuthorizationResult.Allow()),
                    new ServicePrincipalTestRouteResolver(Route())), store);
            using var activity = new Activity("stale-directory").Start();

            await Assert.ThrowsAsync<IdentityConcurrencyException>(() => operations.TransitionAsync(Request(),
                Guid.NewGuid(), ServicePrincipalStatus.Pending, ServicePrincipalStatus.Active, 1,
                TestContext.Current.CancellationToken).AsTask());
            Assert.Equal(1, store.Calls);
        }

        [Fact]
        public async Task ExistingRbacEvaluatorReadsGrantsFromExactlyTheDirectorySnapshot()
        {
            var snapshot = Route();
            var neverResolveAgain = new ServicePrincipalTestRouteResolver(Route(new ApplicationKey("other-worker")));
            var grantReader = new ServicePrincipalTestGrantReader(new[]
            {
                new AssignedIdentityScopeCapabilityGrant(Scope, new SubjectReference(Scope, User), Application,
                    Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Model,
                    new CapabilityPattern("identity-access", "service-principal", "write"))
            });
            var adapter = new IdentityScopeAuthorizationCapturingRbacAdapter(RbacAuthorizationResult.Allow());
            var authorization = new IdentityScopeAuthorizationService(neverResolveAgain, grantReader,
                new RbacTrnCompiler(), adapter);
            var catalog = new ServicePrincipalTestCatalogStore(Registered());
            var store = new ServicePrincipalTestDirectoryStore();
            var operations = new ServicePrincipalAdministrationOperations(
                Guard(catalog, authorization, new ServicePrincipalTestRouteResolver(snapshot)), store);
            using var activity = new Activity("same-route-rbac").Start();

            var result = await operations.RegisterAsync(Request(), "Worker", TestContext.Current.CancellationToken);

            Assert.Equal(AdministrationAccessDecision.Allowed, result.Access.Decision);
            Assert.Null(neverResolveAgain.Request);
            Assert.Same(snapshot, catalog.Route);
            Assert.Same(snapshot, grantReader.Route);
            Assert.Same(snapshot, store.Route);
            Assert.NotNull(adapter.Request);
            Assert.Contains("trn:example-project:example-namespace:identity-access:service-principal:write",
                adapter.Request.GrantedTrns);
        }

        [Fact]
        public async Task RouteBoundEvaluatorRejectsDifferentLogicalRouteBeforeReadingGrants()
        {
            var resolver = new ServicePrincipalTestRouteResolver(Route());
            var reader = new ServicePrincipalTestGrantReader(Array.Empty<AssignedIdentityScopeCapabilityGrant>());
            var adapter = new IdentityScopeAuthorizationCapturingRbacAdapter(RbacAuthorizationResult.Allow());
            var authorization = new IdentityScopeAuthorizationService(resolver, reader, new RbacTrnCompiler(), adapter);
            var result = await authorization.AuthorizeOnRouteAsync(new IdentityScopeAuthorizationRequest(Scope,
                new SubjectReference(Scope, User), Application, "example-project", "example-namespace",
                new CapabilityKey("identity-access", "service-principal", "write")),
                Route(new ApplicationKey("other-worker")), TestContext.Current.CancellationToken);
            Assert.Equal(IdentityAuthorizationDecision.TechnicalFailure, result.Decision);
            Assert.Equal(IdentityAuthorizationFailureCode.RouteResolutionFailed, result.FailureCode);
            Assert.Null(resolver.Request);
            Assert.Null(reader.Route);
            Assert.Null(adapter.Request);
        }

        private static ValueTask<AdministrationAccessResult> Evaluate(ServicePrincipalAdministrationGuard guard,
            HttpContext httpContext, bool write) => write
                ? guard.AuthorizeWriteAsync(httpContext, TestContext.Current.CancellationToken)
                : guard.AuthorizeReadAsync(httpContext, TestContext.Current.CancellationToken);

        private static ServicePrincipalAdministrationGuard Guard(ServicePrincipalTestCatalogStore catalog,
            IRouteBoundIdentityScopeAuthorizationService authorization, ServicePrincipalTestRouteResolver route,
            AdministrationAuthenticationResult? authentication = null) =>
            new(new RbacAdministrationTestContextResolver(authentication ??
                AdministrationAuthenticationResult.Authenticated(Context(DateTimeOffset.UtcNow.AddHours(1)))),
                authorization, route, catalog, Options, Model, Hash, TimeProvider.System);

        private static AdministrationRequestContext Context(DateTimeOffset expiration) =>
            new(new SubjectReference(Scope, User), Session, "admin-client", Application, "local-session", expiration);

        private static DefaultHttpContext Request()
        {
            var context = new DefaultHttpContext();
            context.Request.RouteValues["identityScopeId"] = Scope.ToString("D");
            context.Request.RouteValues["applicationKey"] = Application.Value;
            return context;
        }

        private static ResolvedDatabaseRoute Route(ApplicationKey? application = null) => new(
            new DatabaseRouteRequest(application ?? Application, Scope), "identity-default",
            new ConnectionSecretReference("env:IDENTITY_ACCESS_POSTGRES_DEFAULT"), 1, 1);

        private static RegisteredApplicationSecurityModel Registered(int version = 7, string? hash = null,
            string project = "example-project", string rbacNamespace = "example-namespace", bool includeWrite = true)
        {
            var capabilities = new List<ApplicationSecurityManifestCapability>
            {
                new(new CapabilityKey("identity-access", "service-principal", "read"), "Read service registrations")
            };
            if (includeWrite)
                capabilities.Add(new ApplicationSecurityManifestCapability(
                    new CapabilityKey("identity-access", "service-principal", "write"), "Manage service registrations"));

            return new RegisteredApplicationSecurityModel(Scope,
                new ApplicationSecurityManifest(1, Application, version, project, new[] { rbacNamespace }, capabilities),
                hash ?? Hash);
        }
    }
}
