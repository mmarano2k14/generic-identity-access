using System.Diagnostics;
using IdentityAccess.Api.Security;
using IdentityAccess.Application.Routing;
using IdentityAccess.Application.Security;
using IdentityAccess.Authorization;
using IdentityAccess.Domain;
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
            var authorization = new RbacAdministrationCapturingIdentityScopeAuthorizationService(IdentityAuthorizationResult.Allow());
            var route = new ServicePrincipalTestRouteResolver(Route());
            var guard = Guard(catalog, authorization, route);
            using var activity = new Activity("service-principal-admission-test").Start();

            var result = await Evaluate(guard, Request(), write);

            Assert.Equal(AdministrationAccessDecision.Allowed, result.Decision);
            Assert.Equal(Model, catalog.RequestedModel);
            Assert.Equal(route.Request, catalog.Route?.Request);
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
            var authorization = new RbacAdministrationCapturingIdentityScopeAuthorizationService(IdentityAuthorizationResult.Allow());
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
            var authorization = new RbacAdministrationCapturingIdentityScopeAuthorizationService(IdentityAuthorizationResult.Allow());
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
            var authorization = new RbacAdministrationCapturingIdentityScopeAuthorizationService(IdentityAuthorizationResult.Allow());
            var result = await Evaluate(Guard(catalog, authorization, new ServicePrincipalTestRouteResolver(Route())), Request(), true);
            Assert.Equal(expected, result.Decision);
            Assert.Null(authorization.Request);
        }

        [Fact]
        public async Task MismatchedRouteStopsBeforeCatalog()
        {
            var catalog = new ServicePrincipalTestCatalogStore(Registered());
            var authorization = new RbacAdministrationCapturingIdentityScopeAuthorizationService(IdentityAuthorizationResult.Allow());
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
            var authorization = new RbacAdministrationCapturingIdentityScopeAuthorizationService(unavailable
                ? IdentityAuthorizationResult.Failure(IdentityAuthorizationFailureCode.RbacTechnicalFailure)
                : IdentityAuthorizationResult.Deny());
            var guard = Guard(new ServicePrincipalTestCatalogStore(Registered()), authorization,
                new ServicePrincipalTestRouteResolver(Route()));
            var result = await Evaluate(guard, Request(), true);
            Assert.Equal(expected, result.Decision);
            Assert.NotNull(authorization.Request);
        }

        private static ValueTask<AdministrationAccessResult> Evaluate(ServicePrincipalAdministrationGuard guard,
            HttpContext httpContext, bool write) => write
                ? guard.AuthorizeWriteAsync(httpContext, TestContext.Current.CancellationToken)
                : guard.AuthorizeReadAsync(httpContext, TestContext.Current.CancellationToken);

        private static ServicePrincipalAdministrationGuard Guard(ServicePrincipalTestCatalogStore catalog,
            RbacAdministrationCapturingIdentityScopeAuthorizationService authorization, ServicePrincipalTestRouteResolver route,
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
