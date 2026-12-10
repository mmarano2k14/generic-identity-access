using IdentityAccess.Application.Administration;
using IdentityAccess.Application.Authorization;
using IdentityAccess.Application.Routing;
using IdentityAccess.Authorization;
using IdentityAccess.Domain;
using IdentityAccess.Rbac;

namespace IdentityAccess.Tests.Authorization
{
    public sealed class ServiceCapabilityAuthorizationEvaluatorTests
    {
        private static readonly Guid Scope = Guid.NewGuid();
        private static readonly ApplicationKey Application = new("fixture-worker");
        private static readonly ServicePrincipalReference Principal = new(Scope, Guid.NewGuid());
        private static readonly TenantReference Tenant = new(Scope, Guid.NewGuid());
        private static readonly ResourceScopeReference Resource = new(Tenant, Application, Guid.NewGuid());
        private static readonly ApplicationSecurityModelReference Model = new(Scope, Application, 1);
        private static readonly CapabilityKey Capability = new("asset", "registry", "read");
        private static readonly RegisteredApplicationSecurityModel Registered = Catalog();
        private static readonly DateTimeOffset PublishedAt = new(2026, 12, 10, 12, 0, 0, TimeSpan.Zero);

        [Theory]
        [InlineData("principal")]
        [InlineData("model")]
        [InlineData("resource-tenant")]
        [InlineData("resource-app")]
        [InlineData("pin")]
        [InlineData("project")]
        [InlineData("namespace")]
        public void Request_rejects_invalid_boundary_or_context(string variant)
        {
            var principal = variant == "principal" ?
                new ServicePrincipalReference(Guid.NewGuid(), Principal.ServicePrincipalId) : Principal;
            var model = variant == "model" ?
                new ApplicationSecurityModelReference(Guid.NewGuid(), Application, 1) : Model;
            var resource = variant switch
            {
                "resource-tenant" => new ResourceScopeReference(new TenantReference(Scope, Guid.NewGuid()),
                    Application, Guid.NewGuid()),
                "resource-app" => new ResourceScopeReference(Tenant, new ApplicationKey("other-worker"), Guid.NewGuid()),
                _ => Resource
            };

            Assert.ThrowsAny<ArgumentException>(() => new ServiceAuthorizationRequest(principal, Tenant, model,
                variant == "pin" ? "invalid" : Registered.ManifestSha256,
                variant == "project" ? "bad:project" : "fixture",
                variant == "namespace" ? "*" : "services", Capability, resource));
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task Exact_projection_reuses_existing_compiler_and_adapter(bool resourceBound)
        {
            var request = Request(resourceBound ? Resource : null);
            var route = Route();
            var grant = Grant(target: request.ResourceScope);
            var reader = new ServiceAssignedCapabilityReaderFake(() => [grant, grant]);
            var catalog = new ServicePrincipalTestCatalogStore(Registered);
            var adapter = new IdentityScopeAuthorizationCapturingRbacAdapter(RbacAuthorizationResult.Allow());
            var evaluator = new ServiceCapabilityAuthorizationEvaluator(catalog, reader, new RbacTrnCompiler(), adapter);

            var result = await evaluator.EvaluateOnRouteAsync(request, route, TestContext.Current.CancellationToken);
            Assert.Equal(IdentityAuthorizationDecision.Allowed, result.Decision);
            Assert.Same(route, catalog.Route);
            Assert.Equal(Model, catalog.RequestedModel);
            Assert.Same(route, reader.Route);
            Assert.Equal(Principal, reader.Principal);
            Assert.Equal(Tenant, reader.Tenant);
            Assert.Equal(Application, reader.Application);
            Assert.Equal(Model, reader.Model);
            Assert.Equal(request.ResourceScope, reader.TargetScope);
            Assert.Equal(1, reader.Calls);
            Assert.NotNull(adapter.Request);
            Assert.Equal("fixture", adapter.Request.Project);
            Assert.Equal("services", adapter.Request.Namespace);
            Assert.Equal(Capability, adapter.Request.Capability);
            Assert.Equal(new[] { "trn:fixture:services:asset:registry:*" }, adapter.Request.GrantedTrns);
        }

        [Theory]
        [InlineData("scope")]
        [InlineData("application")]
        public async Task Foreign_route_fails_before_catalog_or_projection(string variant)
        {
            var catalog = new ServicePrincipalTestCatalogStore(Registered);
            var reader = new ServiceAssignedCapabilityReaderFake(() => [Grant()]);
            var adapter = new IdentityScopeAuthorizationCapturingRbacAdapter(RbacAuthorizationResult.Allow());
            var evaluator = new ServiceCapabilityAuthorizationEvaluator(catalog, reader, new RbacTrnCompiler(), adapter);
            var route = Route(variant == "scope" ? Guid.NewGuid() : Scope,
                variant == "application" ? new ApplicationKey("other-worker") : Application);
            var result = await evaluator.EvaluateOnRouteAsync(Request(), route, TestContext.Current.CancellationToken);
            Assert.Equal(IdentityAuthorizationFailureCode.RouteResolutionFailed, result.FailureCode);
            Assert.Null(catalog.Route);
            Assert.Equal(0, reader.Calls);
            Assert.Null(adapter.Request);
        }

        [Theory]
        [InlineData("missing")]
        [InlineData("model")]
        [InlineData("pin")]
        [InlineData("recomputed-pin")]
        [InlineData("project")]
        [InlineData("namespace")]
        public async Task Untrusted_catalog_fails_before_grant_projection(string variant)
        {
            var request = new ServiceAuthorizationRequest(Principal, Tenant, Model,
                variant == "pin" || variant == "recomputed-pin" ? new string('0', 64) : Registered.ManifestSha256,
                variant == "project" ? "other" : "fixture",
                variant == "namespace" ? "other" : "services", Capability);
            var observed = variant switch
            {
                "missing" => null,
                "model" => Catalog(version: 2),
                "recomputed-pin" => new RegisteredApplicationSecurityModel(Scope, Registered.Manifest, new string('0', 64)),
                _ => Registered
            };
            var reader = new ServiceAssignedCapabilityReaderFake(() => [Grant()]);
            var adapter = new IdentityScopeAuthorizationCapturingRbacAdapter(RbacAuthorizationResult.Allow());
            var evaluator = new ServiceCapabilityAuthorizationEvaluator(
                new ServicePrincipalTestCatalogStore(observed), reader, new RbacTrnCompiler(), adapter);

            var result = await evaluator.EvaluateOnRouteAsync(request, Route(), TestContext.Current.CancellationToken);
            Assert.Equal(IdentityAuthorizationDecision.TechnicalFailure, result.Decision);
            Assert.Equal(IdentityAuthorizationFailureCode.GrantProvenanceMismatch, result.FailureCode);
            Assert.Equal(0, reader.Calls);
            Assert.Null(adapter.Request);
        }

        [Fact]
        public async Task Undeclared_capability_cannot_be_allowed_by_wildcard()
        {
            var reader = new ServiceAssignedCapabilityReaderFake(() => [Grant()]);
            var adapter = new IdentityScopeAuthorizationCapturingRbacAdapter(RbacAuthorizationResult.Allow());
            var result = await Evaluator(reader, adapter).EvaluateOnRouteAsync(
                Request(capability: new CapabilityKey("asset", "registry", "write")),
                Route(), TestContext.Current.CancellationToken);
            Assert.Equal(IdentityAuthorizationDecision.Denied, result.Decision);
            Assert.Equal(0, reader.Calls);
            Assert.Null(adapter.Request);
        }

        [Fact]
        public async Task Empty_projection_denies_without_invoking_adapter()
        {
            var reader = new ServiceAssignedCapabilityReaderFake(() => []);
            var adapter = new IdentityScopeAuthorizationCapturingRbacAdapter(RbacAuthorizationResult.Allow());
            var result = await Evaluator(reader, adapter).EvaluateOnRouteAsync(Request(),
                Route(), TestContext.Current.CancellationToken);
            Assert.Equal(IdentityAuthorizationDecision.Denied, result.Decision);
            Assert.Equal(1, reader.Calls);
            Assert.Null(adapter.Request);
        }

        [Theory]
        [InlineData("principal")]
        [InlineData("tenant")]
        [InlineData("application")]
        [InlineData("model")]
        [InlineData("other-resource")]
        [InlineData("tenant-to-resource")]
        [InlineData("resource-to-tenant")]
        [InlineData("null-grant")]
        public async Task Mixed_projection_fails_closed_without_delegating(string variant)
        {
            var target = variant == "resource-to-tenant" ? null : Resource;
            var request = Request(target);
            var otherTenant = new TenantReference(Scope, Guid.NewGuid());
            var otherApp = new ApplicationKey("other-worker");
            var foreign = variant switch
            {
                "principal" => Grant(principal: new ServicePrincipalReference(Scope, Guid.NewGuid()), target: target),
                "tenant" => Grant(tenant: otherTenant,
                    target: new ResourceScopeReference(otherTenant, Application, Guid.NewGuid())),
                "application" => Grant(application: otherApp,
                    target: new ResourceScopeReference(Tenant, otherApp, Guid.NewGuid())),
                "model" => Grant(modelVersion: 2, target: target),
                "other-resource" => Grant(target: new ResourceScopeReference(Tenant, Application, Guid.NewGuid())),
                "tenant-to-resource" => Grant(),
                "resource-to-tenant" => Grant(target: Resource),
                _ => null!
            };
            var reader = new ServiceAssignedCapabilityReaderFake(() => [Grant(target: target), foreign]);
            var adapter = new IdentityScopeAuthorizationCapturingRbacAdapter(RbacAuthorizationResult.Allow());
            var result = await Evaluator(reader, adapter).EvaluateOnRouteAsync(request, Route(),
                TestContext.Current.CancellationToken);
            Assert.Equal(IdentityAuthorizationDecision.TechnicalFailure, result.Decision);
            Assert.Equal(IdentityAuthorizationFailureCode.GrantProvenanceMismatch, result.FailureCode);
            Assert.Null(adapter.Request);
        }

        [Fact]
        public async Task Projection_failure_is_distinct_from_denial()
        {
            var reader = new ServiceAssignedCapabilityReaderFake(() => throw new InvalidOperationException("fixture failure"));
            var adapter = new IdentityScopeAuthorizationCapturingRbacAdapter(RbacAuthorizationResult.Allow());
            var result = await Evaluator(reader, adapter).EvaluateOnRouteAsync(Request(), Route(),
                TestContext.Current.CancellationToken);
            Assert.Equal(IdentityAuthorizationDecision.TechnicalFailure, result.Decision);
            Assert.Equal(IdentityAuthorizationFailureCode.GrantProjectionFailed, result.FailureCode);
            Assert.Null(adapter.Request);
        }

        [Theory]
        [InlineData("denied")]
        [InlineData("typed-failure")]
        [InlineData("exception")]
        [InlineData("unknown")]
        public async Task Existing_rbac_decision_and_failure_semantics_are_preserved(string variant)
        {
            var reader = new ServiceAssignedCapabilityReaderFake(() => [Grant()]);
            var adapter = new AdapterFake(_ => variant switch
            {
                "denied" => RbacAuthorizationResult.Deny(),
                "typed-failure" => RbacAuthorizationResult.Failure(RbacAuthorizationFailureCode.ExternalInvocationFailed),
                "exception" => throw new InvalidOperationException("fixture failure"),
                _ => new RbacAuthorizationResult((RbacAuthorizationDecision)999)
            });
            var result = await Evaluator(reader, adapter).EvaluateOnRouteAsync(Request(), Route(),
                TestContext.Current.CancellationToken);
            Assert.Equal(1, adapter.CallCount);
            Assert.Equal(variant == "denied" ? IdentityAuthorizationDecision.Denied :
                IdentityAuthorizationDecision.TechnicalFailure, result.Decision);
            Assert.Equal(variant switch
            {
                "denied" => (IdentityAuthorizationFailureCode?)null,
                "typed-failure" => IdentityAuthorizationFailureCode.RbacTechnicalFailure,
                "exception" => IdentityAuthorizationFailureCode.RbacAdapterInvocationFailed,
                _ => IdentityAuthorizationFailureCode.UnknownRbacDecision
            }, result.FailureCode);
            if (variant == "typed-failure")
                Assert.Equal(RbacAuthorizationFailureCode.ExternalInvocationFailed, result.RbacFailureCode);
        }

        [Theory]
        [InlineData("before")]
        [InlineData("reader")]
        [InlineData("adapter")]
        public async Task Cancellation_does_not_produce_permission(string variant)
        {
            using var cts = new CancellationTokenSource();
            var reader = new ServiceAssignedCapabilityReaderFake(() =>
            {
                if (variant == "reader")
                    cts.Cancel();
                return [Grant()];
            });
            var adapter = new AdapterFake(_ =>
            {
                if (variant == "adapter")
                    cts.Cancel();
                return RbacAuthorizationResult.Allow();
            });
            if (variant == "before")
                cts.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                Evaluator(reader, adapter).EvaluateOnRouteAsync(Request(), Route(), cts.Token).AsTask());
            Assert.Equal(variant == "adapter" ? 1 : 0, adapter.CallCount);
        }

        private static ServiceCapabilityAuthorizationEvaluator Evaluator(IServiceAssignedCapabilityReader reader,
            IRbacAuthorizationAdapter adapter) => new(new ServicePrincipalTestCatalogStore(Registered),
                reader, new RbacTrnCompiler(), adapter);

        private static ServiceAuthorizationRequest Request(ResourceScopeReference? target = null,
            CapabilityKey? capability = null) => new(Principal, Tenant, Model, Registered.ManifestSha256,
                "fixture", "services", capability ?? Capability, target);

        private static RegisteredApplicationSecurityModel Catalog(int version = 1)
        {
            var manifest = new ApplicationSecurityManifest(1, Application, version, "fixture", ["services"],
                [new ApplicationSecurityManifestCapability(Capability, "Read asset registry")]);
            return new RegisteredApplicationSecurityModel(Scope, manifest,
                new ApplicationSecurityManifestFingerprint().Compute(manifest));
        }

        private static ResolvedDatabaseRoute Route(Guid? scope = null, ApplicationKey? application = null) =>
            new(new DatabaseRouteRequest(application ?? Application, scope ?? Scope), "identity-default",
                new ConnectionSecretReference("env:IDENTITY_ACCESS_POSTGRES_DEFAULT"), 1, 1);

        private static AssignedServiceCapabilityGrant Grant(ServicePrincipalReference? principal = null,
            TenantReference? tenant = null, ApplicationKey? application = null, int modelVersion = 1,
            ResourceScopeReference? target = null)
        {
            var app = application ?? Application;
            var model = new ApplicationSecurityModelReference(Scope, app, modelVersion);
            var policy = new ManagedPolicyVersionReference(new ManagedPolicyReference(Scope, app, Guid.NewGuid()), 1);
            var assignment = new ServicePolicyAssignment(Guid.NewGuid(), principal ?? Principal, tenant ?? Tenant,
                app, policy, model, target);
            var statement = new ManagedPolicyStatement(Guid.NewGuid(), policy, model,
                new CapabilityPattern("asset", "registry", "*"));
            return new AssignedServiceCapabilityGrant(assignment, 1,
                new ManagedPolicyVersion(policy, model, PublishedAt), statement);
        }
    }
}
