using IdentityAccess.Api.Security;
using IdentityAccess.Application.Administration;
using IdentityAccess.Application.Authentication;
using IdentityAccess.Application.Authorization;
using IdentityAccess.Application.Routing;
using IdentityAccess.Application.Security;
using IdentityAccess.Authorization;
using IdentityAccess.Domain;
using IdentityAccess.Infrastructure.Authentication;
using IdentityAccess.Rbac;
using IdentityAccess.Tests.Authentication;

namespace IdentityAccess.Tests.Authorization
{
    public sealed class ServiceOperationAuthorizationGateTests
    {
        private static readonly CapabilityKey Read = new("asset", "registry", "read");
        private static readonly CapabilityKey Write = new("asset", "registry", "write");

        [Fact]
        public async Task Exact_operation_binds_authenticated_actor_target_and_same_route()
        {
            using var f = new ServiceAuthenticationTestFixture();
            var store = new ServiceAccessTokenCompositionTestStore();
            var service = TokenService(f, store);
            var issued = await IssueAsync(f, service);
            var tenant = Tenant(f);
            var resource = new ResourceScopeReference(tenant, f.Placement.Application, Guid.NewGuid());
            var catalog = Catalog(f);
            var grant = Grant(f, tenant, catalog.Reference, resource);
            var reader = new ServiceAssignedCapabilityReaderFake(() => [grant, grant]);
            var adapter = new IdentityScopeAuthorizationCapturingRbacAdapter(RbacAuthorizationResult.Allow());
            var gate = Gate(service, catalog, reader, adapter, [Definition(catalog, true)]);

            var result = await gate.AuthorizeAsync(issued.RevealBearer(), "read-asset", tenant, resource,
                TestContext.Current.CancellationToken);
            Assert.Equal(ServiceOperationAuthorizationDecision.Allowed, result.Decision);
            var admitted = Assert.IsType<ServiceOperationAdmission>(result.Admission);
            Assert.Equal("read-asset", admitted.OperationKey);
            Assert.Equal(f.Placement.Principal, admitted.Actor.Principal);
            Assert.Equal(issued.TokenId, admitted.Actor.TokenId);
            Assert.Equal(f.Placement.Principal, admitted.Request.Principal);
            Assert.Equal(resource, admitted.Request.ResourceScope);
            Assert.Equal(tenant, admitted.Request.Tenant);
            Assert.Equal(Read, admitted.Request.Capability);
            Assert.Same(f.Route, admitted.Actor.Route);
            Assert.Same(f.Route, reader.Route);
            Assert.Equal(2, reader.Calls);
            Assert.Equal(2, f.RouteCalls); // issue, then authorize; no second route resolution
            Assert.Equal(4, store.LookupCalls); // issue readback, authenticate, revalidate, post-audit revalidate
            Assert.All(store.Routes, route => Assert.Same(f.Route, route));
            Assert.NotNull(adapter.Request);
            Assert.Equal(new[] { "trn:fixture:services:asset:registry:read" }, adapter.Request.GrantedTrns);
            Assert.Equal("ServiceOperationAdmission [server-only evidence]", admitted.ToString());
        }

        [Theory]
        [InlineData("duplicate")]
        [InlineData("human-admin")]
        [InlineData("bad-pin")]
        [InlineData("bad-operation")]
        public void Untrusted_operation_configuration_is_rejected(string variant)
        {
            using var f = new ServiceAuthenticationTestFixture();
            var service = TokenService(f, new ServiceAccessTokenCompositionTestStore());
            var catalog = Catalog(f);
            var definition = Definition(catalog, false);
            if (variant == "duplicate")
            {
                Assert.Throws<InvalidOperationException>(() => Gate(service, catalog,
                    new ServiceAssignedCapabilityReaderFake(() => []), new AdapterFake(_ => RbacAuthorizationResult.Allow()),
                    [definition, definition]));
                return;
            }

            Assert.ThrowsAny<ArgumentException>(() => new ServiceOperationDefinition(
                variant == "bad-operation" ? "*" : "read-asset", catalog.Reference,
                variant == "bad-pin" ? "bad" : catalog.ManifestSha256, "fixture", "services",
                variant == "human-admin" ? new CapabilityKey("identity-access", "user", "read") : Read, false));
        }

        [Theory]
        [InlineData("unknown-operation")]
        [InlineData("missing-resource")]
        [InlineData("unexpected-resource")]
        [InlineData("foreign-tenant-scope")]
        [InlineData("foreign-resource-tenant")]
        [InlineData("foreign-resource-application")]
        [InlineData("foreign-operation-application")]
        [InlineData("foreign-operation-scope")]
        public async Task Unregistered_operation_or_boundary_mismatch_denies_before_grants(string variant)
        {
            using var f = new ServiceAuthenticationTestFixture();
            var store = new ServiceAccessTokenCompositionTestStore();
            var service = TokenService(f, store);
            var issued = await IssueAsync(f, service);
            var tenant = Tenant(f);
            var catalog = Catalog(f);
            var target = new ResourceScopeReference(tenant, f.Placement.Application, Guid.NewGuid());
            var definition = Definition(catalog, variant != "unexpected-resource");
            if (variant == "foreign-operation-application" || variant == "foreign-operation-scope")
            {
                var model = new ApplicationSecurityModelReference(
                    variant == "foreign-operation-scope" ? Guid.NewGuid() : tenant.IdentityScopeId,
                    variant == "foreign-operation-application" ? new ApplicationKey("other-worker") : f.Placement.Application, 1);
                definition = new ServiceOperationDefinition("read-asset", model,
                    catalog.ManifestSha256, "fixture", "services", Read, true);
            }

            ResourceScopeReference? requested = variant switch
            {
                "missing-resource" => null,
                "foreign-resource-tenant" => new ResourceScopeReference(
                    new TenantReference(tenant.IdentityScopeId, Guid.NewGuid()), f.Placement.Application, Guid.NewGuid()),
                "foreign-resource-application" => new ResourceScopeReference(tenant,
                    new ApplicationKey("other-worker"), Guid.NewGuid()),
                _ => target
            };
            var requestedTenant = variant == "foreign-tenant-scope" ? new TenantReference(Guid.NewGuid(), Guid.NewGuid()) : tenant;
            var reader = new ServiceAssignedCapabilityReaderFake(() => throw new InvalidOperationException("unexpected projection"));
            var adapter = new AdapterFake(_ => RbacAuthorizationResult.Allow());
            var result = await Gate(service, catalog, reader, adapter, [definition]).AuthorizeAsync(
                issued.RevealBearer(), variant == "unknown-operation" ? "unknown" : "read-asset",
                requestedTenant, requested, TestContext.Current.CancellationToken);
            Assert.Equal(ServiceOperationAuthorizationDecision.Denied, result.Decision);
            Assert.Null(result.Admission);
            Assert.Equal(0, reader.Calls);
            Assert.Equal(0, adapter.CallCount);
        }

        [Theory]
        [InlineData("missing")]
        [InlineData("human-jwt")]
        [InlineData("unknown-bearer")]
        [InlineData("expired")]
        [InlineData("revoked")]
        public async Task Invalid_identity_never_reaches_grant_projection(string variant)
        {
            using var f = new ServiceAuthenticationTestFixture();
            var store = new ServiceAccessTokenCompositionTestStore();
            var service = TokenService(f, store);
            var issued = await IssueAsync(f, service);
            var bearer = variant switch
            {
                "missing" => null,
                "human-jwt" => "eyJhbGciOiJSUzI1NiJ9.e30.c2ln",
                "unknown-bearer" => CryptographicServiceAccessTokenService.CreateCandidate(f.Placement.RegistrationId).RevealBearer(),
                _ => issued.RevealBearer()
            };
            if (variant == "expired")
                f.Now = issued.ExpiresAt;
            if (variant == "revoked")
                Assert.True(await store.TryRevokeAsync(f.Route, f.Placement, issued.TokenId,
                    TestContext.Current.CancellationToken));
            var catalog = Catalog(f);
            var reader = new ServiceAssignedCapabilityReaderFake(() => []);
            var adapter = new AdapterFake(_ => RbacAuthorizationResult.Allow());
            var result = await Gate(service, catalog, reader, adapter, [Definition(catalog, false)]).AuthorizeAsync(
                bearer, "read-asset", Tenant(f), null, TestContext.Current.CancellationToken);
            Assert.Equal(ServiceOperationAuthorizationDecision.Unauthenticated, result.Decision);
            Assert.Null(result.Admission);
            Assert.Equal(0, reader.Calls);
            Assert.Equal(0, adapter.CallCount);
        }

        [Theory]
        [InlineData("empty")]
        [InlineData("rbac-denied")]
        [InlineData("projection-failure")]
        [InlineData("rbac-failure")]
        [InlineData("auth-failure")]
        public async Task Denial_and_technical_failure_remain_distinct(string variant)
        {
            using var f = new ServiceAuthenticationTestFixture();
            var store = new ServiceAccessTokenCompositionTestStore();
            var service = TokenService(f, store);
            var issued = await IssueAsync(f, service);
            var tenant = Tenant(f);
            var catalog = Catalog(f);
            var grant = Grant(f, tenant, catalog.Reference);
            var reader = new ServiceAssignedCapabilityReaderFake(() => variant switch
            {
                "empty" => [],
                "projection-failure" => throw new InvalidOperationException("fixture storage failure"),
                _ => [grant]
            });
            var adapter = new AdapterFake(_ => variant == "rbac-denied"
                ? RbacAuthorizationResult.Deny()
                : RbacAuthorizationResult.Failure(RbacAuthorizationFailureCode.ExternalInvocationFailed));
            if (variant == "auth-failure")
                store.LookupFailure = new TimeoutException("fixture token storage failure");

            var result = await Gate(service, catalog, reader, adapter, [Definition(catalog, false)]).AuthorizeAsync(
                issued.RevealBearer(), "read-asset", tenant, null, TestContext.Current.CancellationToken);
            Assert.Equal(variant is "empty" or "rbac-denied" ? ServiceOperationAuthorizationDecision.Denied :
                ServiceOperationAuthorizationDecision.TechnicalFailure, result.Decision);
            Assert.Null(result.Admission);
            if (variant == "auth-failure")
                Assert.Equal(ServiceOperationAuthorizationFailure.AuthenticationUnavailable, result.Failure);
            if (variant == "projection-failure")
                Assert.Equal(IdentityAuthorizationFailureCode.GrantProjectionFailed, result.RbacResult?.FailureCode);
            if (variant == "rbac-failure")
                Assert.Equal(RbacAuthorizationFailureCode.ExternalInvocationFailed, result.RbacResult?.RbacFailureCode);
        }

        [Theory]
        [InlineData("grant-removed")]
        [InlineData("grant-version")]
        [InlineData("grant-added")]
        [InlineData("foreign-grant")]
        [InlineData("projection-unavailable")]
        [InlineData("token-revoked")]
        [InlineData("token-expired")]
        [InlineData("token-storage-failure")]
        [InlineData("token-changed")]
        public async Task Positive_rbac_result_is_withheld_when_confirmation_changes(string variant)
        {
            using var f = new ServiceAuthenticationTestFixture();
            var store = new ServiceAccessTokenCompositionTestStore();
            var service = TokenService(f, store);
            var issued = await IssueAsync(f, service);
            var tenant = Tenant(f);
            var catalog = Catalog(f);
            var grant = Grant(f, tenant, catalog.Reference);
            var changed = false;
            var reader = new ServiceAssignedCapabilityReaderFake(() =>
            {
                if (!changed)
                    return [grant];
                return variant switch
                {
                    "grant-removed" => [],
                    "grant-version" => [Reversion(grant)],
                    "grant-added" => [grant, Grant(f, tenant, catalog.Reference)],
                    "foreign-grant" => [Grant(f, new TenantReference(tenant.IdentityScopeId, Guid.NewGuid()), catalog.Reference)],
                    "projection-unavailable" => throw new TimeoutException("fixture projection unavailable"),
                    _ => [grant]
                };
            });
            var adapter = new AdapterFake(_ =>
            {
                changed = true;
                if (variant == "token-revoked")
                    store.SuppressLookup = true;
                if (variant == "token-expired")
                    f.Now = issued.ExpiresAt;
                if (variant == "token-storage-failure")
                    store.LookupFailure = new TimeoutException("fixture token storage failure");
                if (variant == "token-changed")
                    store.OverrideLookup = record => record with { TokenId = Guid.NewGuid() };
                return RbacAuthorizationResult.Allow();
            });

            var result = await Gate(service, catalog, reader, adapter, [Definition(catalog, false)]).AuthorizeAsync(
                issued.RevealBearer(), "read-asset", tenant, null, TestContext.Current.CancellationToken);
            Assert.Equal(variant switch
            {
                "grant-removed" or "grant-version" or "grant-added" => ServiceOperationAuthorizationDecision.Denied,
                "token-revoked" or "token-expired" => ServiceOperationAuthorizationDecision.Unauthenticated,
                _ => ServiceOperationAuthorizationDecision.TechnicalFailure
            }, result.Decision);
            Assert.Null(result.Admission);
            Assert.Equal(2, reader.Calls);
            Assert.Equal(1, adapter.CallCount);
        }

        [Fact]
        public async Task Route_is_not_resolved_again_during_confirmation()
        {
            using var f = new ServiceAuthenticationTestFixture();
            var store = new ServiceAccessTokenCompositionTestStore();
            var service = TokenService(f, store);
            var issued = await IssueAsync(f, service);
            var tenant = Tenant(f);
            var catalog = Catalog(f);
            var grant = Grant(f, tenant, catalog.Reference);
            var reader = new ServiceAssignedCapabilityReaderFake(() => [grant]);
            var adapter = new AdapterFake(_ =>
            {
                f.ResolvedRoute = new ResolvedDatabaseRoute(f.Route.Request, "other-database",
                    f.Route.ConnectionSecretReference, 2, 2);
                return RbacAuthorizationResult.Allow();
            });
            var result = await Gate(service, catalog, reader, adapter, [Definition(catalog, false)]).AuthorizeAsync(
                issued.RevealBearer(), "read-asset", tenant, null, TestContext.Current.CancellationToken);
            Assert.Equal(ServiceOperationAuthorizationDecision.Allowed, result.Decision);
            Assert.Equal(2, f.RouteCalls);
            Assert.All(store.Routes, route => Assert.Same(f.Route, route));
        }

        [Theory]
        [InlineData("before")]
        [InlineData("adapter")]
        [InlineData("confirmation")]
        public async Task Cancellation_never_returns_an_admission(string variant)
        {
            using var f = new ServiceAuthenticationTestFixture();
            using var cts = new CancellationTokenSource();
            var store = new ServiceAccessTokenCompositionTestStore();
            var service = TokenService(f, store);
            var issued = await IssueAsync(f, service);
            var tenant = Tenant(f);
            var catalog = Catalog(f);
            var grant = Grant(f, tenant, catalog.Reference);
            var reader = new ServiceAssignedCapabilityReaderFake(() => [grant]);
            var adapter = new AdapterFake(_ =>
            {
                if (variant == "adapter")
                    cts.Cancel();
                if (variant == "confirmation")
                    store.AfterLookup = cts.Cancel;
                return RbacAuthorizationResult.Allow();
            });
            if (variant == "before")
                cts.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                Gate(service, catalog, reader, adapter, [Definition(catalog, false)]).AuthorizeAsync(
                    issued.RevealBearer(), "read-asset", tenant, null, cts.Token));
        }

        [Theory]
        [InlineData("allowed")]
        [InlineData("denied")]
        [InlineData("unknown-operation")]
        [InlineData("foreign-target")]
        [InlineData("rbac-failure")]
        [InlineData("token-revoked")]
        [InlineData("invalid-token")]
        public async Task Audit_uses_only_established_service_actor_and_safe_operation_metadata(string variant)
        {
            using var f = new ServiceAuthenticationTestFixture();
            var store = new ServiceAccessTokenCompositionTestStore();
            var service = TokenService(f, store);
            var issued = await IssueAsync(f, service);
            var tenant = Tenant(f);
            var catalog = Catalog(f);
            var grant = Grant(f, tenant, catalog.Reference);
            var audit = new ServiceAuthorizationAuditWriterFake();
            var reader = new ServiceAssignedCapabilityReaderFake(() => variant == "denied" ? [] : [grant]);
            var adapter = new AdapterFake(_ =>
            {
                if (variant == "token-revoked")
                    store.SuppressLookup = true;
                return variant == "rbac-failure"
                    ? RbacAuthorizationResult.Failure(RbacAuthorizationFailureCode.ExternalInvocationFailed)
                    : RbacAuthorizationResult.Allow();
            });
            var gate = Gate(service, catalog, reader, adapter, [Definition(catalog, false)], audit);
            var result = await gate.AuthorizeAsync(
                variant == "invalid-token" ? "invalid" : issued.RevealBearer(),
                variant == "unknown-operation" ? issued.RevealBearer() : "read-asset",
                variant == "foreign-target" ? new TenantReference(Guid.NewGuid(), Guid.NewGuid()) : tenant,
                null, TestContext.Current.CancellationToken);
            if (variant == "invalid-token")
            {
                Assert.Empty(audit.Events);
                Assert.Equal(ServiceOperationAuthorizationDecision.Unauthenticated, result.Decision);
                return;
            }
            var entry = Assert.Single(audit.Events);
            Assert.Equal(f.Placement, entry.Actor);
            Assert.Equal(issued.TokenId, entry.TokenId);
            Assert.Same(f.Route, Assert.Single(audit.Routes));
            Assert.Equal(variant switch
            {
                "allowed" => ServiceAuthorizationAuditDecision.Allowed,
                "rbac-failure" => ServiceAuthorizationAuditDecision.TechnicalFailure,
                "token-revoked" => ServiceAuthorizationAuditDecision.Unauthenticated,
                _ => ServiceAuthorizationAuditDecision.Denied
            }, entry.Decision);
            Assert.Equal((int)result.Decision, (int)entry.Decision);
            if (variant == "allowed")
                Assert.Equal(entry.EventId, Assert.IsType<ServiceOperationAdmission>(result.Admission).AuditEventId);
            if (variant == "unknown-operation")
            {
                Assert.Null(entry.Operation);
                Assert.Null(entry.Model);
                Assert.Null(entry.Capability);
            }
            else
            {
                Assert.Equal("read-asset", entry.Operation?.Value);
                Assert.Equal(catalog.Reference, entry.Model);
                Assert.Equal(Read, entry.Capability);
            }
            Assert.Equal(variant == "foreign-target" ? null : tenant, entry.Tenant);
            Assert.Equal(variant == "rbac-failure" ? ServiceAuthorizationAuditFailure.AuthorizationUnavailable :
                (ServiceAuthorizationAuditFailure?)null, entry.Failure);
        }

        [Theory]
        [InlineData("false")]
        [InlineData("exception")]
        [InlineData("cancelled")]
        [InlineData("revoked-after-write")]
        [InlineData("expired-after-write")]
        [InlineData("lookup-failure-after-write")]
        public async Task Audit_failure_or_delayed_confirmation_never_releases_admission(string variant)
        {
            using var f = new ServiceAuthenticationTestFixture();
            using var cts = new CancellationTokenSource();
            var store = new ServiceAccessTokenCompositionTestStore();
            var service = TokenService(f, store);
            var issued = await IssueAsync(f, service);
            var tenant = Tenant(f);
            var catalog = Catalog(f);
            var grant = Grant(f, tenant, catalog.Reference);
            var audit = new ServiceAuthorizationAuditWriterFake
            {
                Result = variant != "false",
                Failure = variant == "exception" ? new TimeoutException("fixture audit failure") : null,
                AfterWrite = () =>
                {
                    if (variant == "cancelled") cts.Cancel();
                    if (variant == "revoked-after-write") store.SuppressLookup = true;
                    if (variant == "expired-after-write") f.Now = issued.ExpiresAt;
                    if (variant == "lookup-failure-after-write") store.LookupFailure = new TimeoutException("fixture lookup failure");
                }
            };
            var gate = Gate(service, catalog, new ServiceAssignedCapabilityReaderFake(() => [grant]),
                new AdapterFake(_ => RbacAuthorizationResult.Allow()), [Definition(catalog, false)], audit);
            if (variant == "cancelled")
            {
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                    gate.AuthorizeAsync(issued.RevealBearer(), "read-asset", tenant, null, cts.Token));
                Assert.Single(audit.Events);
                return;
            }
            var result = await gate.AuthorizeAsync(issued.RevealBearer(), "read-asset", tenant, null, cts.Token);
            Assert.Null(result.Admission);
            Assert.Equal(variant is "revoked-after-write" or "expired-after-write"
                ? ServiceOperationAuthorizationDecision.Unauthenticated
                : ServiceOperationAuthorizationDecision.TechnicalFailure, result.Decision);
            if (variant is "false" or "exception")
            {
                Assert.Empty(audit.Events);
                Assert.Equal(ServiceOperationAuthorizationFailure.AuditUnavailable, result.Failure);
                Assert.Equal(3, store.LookupCalls);
            }
            else
            {
                Assert.Equal(ServiceAuthorizationAuditDecision.Allowed, Assert.Single(audit.Events).Decision);
                Assert.Equal(4, store.LookupCalls);
            }
        }

        private static ServiceAccessTokenService TokenService(ServiceAuthenticationTestFixture f,
            ServiceAccessTokenCompositionTestStore store) =>
            new(new OidcOptions { Issuer = ServiceAuthenticationTestFixture.Issuer },
                f.Inventory, f.Inventory.Revision, f.Inventory.Sha256,
                new ConfiguredAuthenticationClientRegistry([new AuthenticationClientRegistration(
                    "fixture-human", new ApplicationKey("human-app"), "login-context",
                    ["https://fixture.example.test/callback"])]), f, f, f, f, store, f);

        private static async Task<IssuedServiceAccessToken> IssueAsync(ServiceAuthenticationTestFixture f,
            ServiceAccessTokenService service)
        {
            var token = await service.TryIssueAsync(f.Placement.ClientId, f.Assertion(),
                TestContext.Current.CancellationToken);
            Assert.NotNull(token);
            return token;
        }

        private static TenantReference Tenant(ServiceAuthenticationTestFixture f) =>
            new(f.Placement.Principal.IdentityScopeId, Guid.NewGuid());

        private static RegisteredApplicationSecurityModel Catalog(ServiceAuthenticationTestFixture f)
        {
            var manifest = new ApplicationSecurityManifest(1, f.Placement.Application, 1, "fixture", ["services"],
                [new ApplicationSecurityManifestCapability(Read, "Read assets"),
                 new ApplicationSecurityManifestCapability(Write, "Write assets")]);
            return new RegisteredApplicationSecurityModel(f.Placement.Principal.IdentityScopeId, manifest,
                new ApplicationSecurityManifestFingerprint().Compute(manifest));
        }

        private static ServiceOperationDefinition Definition(RegisteredApplicationSecurityModel catalog,
            bool requiresResource) => new("read-asset", catalog.Reference, catalog.ManifestSha256,
                "fixture", "services", Read, requiresResource);

        private static AssignedServiceCapabilityGrant Grant(ServiceAuthenticationTestFixture f,
            TenantReference tenant, ApplicationSecurityModelReference model, ResourceScopeReference? target = null)
        {
            var policy = new ManagedPolicyVersionReference(new ManagedPolicyReference(model.IdentityScopeId,
                model.Application, Guid.NewGuid()), 1);
            var assignment = new ServicePolicyAssignment(Guid.NewGuid(), f.Placement.Principal, tenant,
                model.Application, policy, model, target);
            return new AssignedServiceCapabilityGrant(assignment, 2,
                new ManagedPolicyVersion(policy, model, f.Now),
                new ManagedPolicyStatement(Guid.NewGuid(), policy, model, new CapabilityPattern(Read)));
        }

        private static AssignedServiceCapabilityGrant Reversion(AssignedServiceCapabilityGrant grant) =>
            new(grant.Assignment, grant.AssignmentVersion + 1,
                new ManagedPolicyVersion(grant.Assignment.PolicyVersion, grant.Assignment.Model,
                    ServiceAuthenticationTestFixture.InitialTime),
                new ManagedPolicyStatement(grant.StatementId, grant.Assignment.PolicyVersion,
                    grant.Assignment.Model, grant.Pattern));

        private static ServiceOperationAuthorizationGate Gate(ServiceAccessTokenService service,
            RegisteredApplicationSecurityModel catalog, IServiceAssignedCapabilityReader reader,
            IRbacAuthorizationAdapter adapter, IEnumerable<ServiceOperationDefinition> definitions,
            IServiceAuthorizationAuditWriter? audit = null) =>
            new(service, new ServiceCapabilityAuthorizationEvaluator(new ServicePrincipalTestCatalogStore(catalog),
                reader, new RbacTrnCompiler(), adapter), definitions, audit ?? new ServiceAuthorizationAuditWriterFake());
    }
}
