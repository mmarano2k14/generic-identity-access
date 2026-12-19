using IdentityAccess.Api.Security;
using IdentityAccess.Application.Administration;
using IdentityAccess.Application.Authentication;
using IdentityAccess.Application.Authorization;
using IdentityAccess.Application.Routing;
using IdentityAccess.Application.Security;
using IdentityAccess.Application.Storage;
using IdentityAccess.Authorization;
using IdentityAccess.Domain;
using IdentityAccess.Infrastructure.Authentication;
using IdentityAccess.Rbac;
using IdentityAccess.Tests.Authentication;
using Microsoft.AspNetCore.Http;

namespace IdentityAccess.Tests.Authorization
{
    public sealed class ServiceOperationMandateTests
    {
        private const string Prefix = ServiceIdentityHostTestConfiguration.Prefix;
        private const string MandatePrefix = Prefix + "OperationMandates:0:";
        private static readonly CapabilityKey Read = new("asset", "registry", "read");

        private static ConfiguredAuthenticationClientRegistry Humans() => new([
            new AuthenticationClientRegistration("fixture-human", new ApplicationKey("human-app"),
                "login-context", ["https://fixture.example.test/callback"])
        ]);

        private static ServiceIdentityHostConfiguration Load(Dictionary<string, string?> values) =>
            ServiceIdentityHostConfiguration.Load(ServiceIdentityHostTestConfiguration.Section(values),
                new OidcOptions { Issuer = ServiceIdentityHostTestConfiguration.Issuer },
                Humans(), ServiceIdentityHostTestConfiguration.Options);

        private static Dictionary<string, string?> Values(ServiceAuthenticationTestFixture f)
        {
            var catalog = ServiceIdentityHostTestConfiguration.Catalog(f.Placement.Principal.IdentityScopeId, f.Placement.Application);
            var values = ServiceIdentityHostTestConfiguration.Values(catalog, f.Placement, new string('A', 64), new string('B', 64));
            values[Prefix + "Routes:0:Operations:0:RequiresResource"] = "true";
            foreach (var (key, value) in new Dictionary<string, string>
            {
                ["MandateId"] = Guid.NewGuid().ToString("D"), ["Version"] = "1", ["Status"] = "active",
                ["RegistrationId"] = f.Placement.RegistrationId.ToString("D"),
                ["IdentityScopeId"] = f.Placement.Principal.IdentityScopeId.ToString("D"),
                ["ServicePrincipalId"] = f.Placement.Principal.ServicePrincipalId.ToString("D"),
                ["ApplicationKey"] = f.Placement.Application.Value, ["OperationKey"] = "read-asset",
                ["ModelVersion"] = "1", ["ManifestSha256"] = catalog.ManifestSha256,
                ["TenantId"] = Guid.NewGuid().ToString("D"), ["ResourceScopeId"] = Guid.NewGuid().ToString("D"),
                ["ResourceScopeType"] = "business", ["ExternalResourceId"] = "fixture-enterprise",
                ["NotBefore"] = "2026-12-10T11:00:00.000Z", ["ExpiresAt"] = "2026-12-10T13:00:00.000Z"
            })
                values[MandatePrefix + key] = value;
            return values;
        }

        [Fact]
        public void Configuration_binds_mandate_to_exact_reserved_client_and_prepared_operation()
        {
            using var f = new ServiceAuthenticationTestFixture();
            var values = Values(f);
            var configuration = Load(values);
            var mandate = Assert.Single(configuration.Mandates);
            Assert.Equal(f.Placement, mandate.Placement);
            Assert.Same(Assert.Single(Assert.Single(configuration.Routes).Operations), mandate.Operation);
            Assert.Equal(Guid.Parse(values[MandatePrefix + "TenantId"]!), mandate.Target.Tenant.TenantId);
            Assert.Equal(Guid.Parse(values[MandatePrefix + "ResourceScopeId"]!), mandate.Target.ResourceScopeId);
            Assert.Equal("fixture-enterprise", mandate.ExternalResourceId);
            Assert.True(mandate.IsCurrent(f.Now));
            Assert.False(mandate.IsCurrent(mandate.ExpiresAt!.Value));
            values[MandatePrefix + "Status"] = "revoked";
            Assert.False(Assert.Single(Load(values).Mandates).IsCurrent(f.Now));
        }

        [Theory]
        [InlineData("foreign-client")]
        [InlineData("foreign-principal")]
        [InlineData("model")]
        [InlineData("manifest")]
        [InlineData("unknown-operation")]
        [InlineData("tenant-operation")]
        [InlineData("status")]
        [InlineData("expiry")]
        [InlineData("non-utc")]
        [InlineData("missing-resource")]
        [InlineData("unexpected-field")]
        [InlineData("duplicate")]
        public void Invalid_or_unbound_mandate_is_rejected_at_preparation(string variant)
        {
            using var f = new ServiceAuthenticationTestFixture();
            var values = Values(f);
            switch (variant)
            {
                case "foreign-client": values[MandatePrefix + "RegistrationId"] = Guid.NewGuid().ToString("D"); break;
                case "foreign-principal": values[MandatePrefix + "ServicePrincipalId"] = Guid.NewGuid().ToString("D"); break;
                case "model": values[MandatePrefix + "ModelVersion"] = "2"; break;
                case "manifest": values[MandatePrefix + "ManifestSha256"] = new string('a', 64); break;
                case "unknown-operation": values[MandatePrefix + "OperationKey"] = "other-operation"; break;
                case "tenant-operation": values[Prefix + "Routes:0:Operations:0:RequiresResource"] = "false"; break;
                case "status": values[MandatePrefix + "Status"] = "pending"; break;
                case "expiry": values[MandatePrefix + "ExpiresAt"] = "2026-12-12T13:00:00.000Z"; break;
                case "non-utc": values[MandatePrefix + "NotBefore"] = "2026-12-10T11:00:00+01:00"; break;
                case "missing-resource": values.Remove(MandatePrefix + "ResourceScopeId"); break;
                case "unexpected-field": values[MandatePrefix + "Capability"] = "*"; break;
                case "duplicate":
                    foreach (var pair in values.Where(p => p.Key.StartsWith(MandatePrefix, StringComparison.Ordinal)).ToArray())
                        values[Prefix + "OperationMandates:1:" + pair.Key[MandatePrefix.Length..]] = pair.Value;
                    break;
            }
            Assert.Throws<InvalidOperationException>(() => Load(values));
        }

        [Theory]
        [InlineData("allowed")]
        [InlineData("expired")]
        [InlineData("revoked")]
        [InlineData("foreign-client")]
        [InlineData("wrong-external-id")]
        [InlineData("wrong-model")]
        [InlineData("wrong-type")]
        [InlineData("scope-disabled")]
        [InlineData("scope-missing")]
        [InlineData("same-tenant-other-resource")]
        [InlineData("other-tenant-same-resource-id")]
        [InlineData("scope-replaced-after-audit")]
        [InlineData("scope-changed")]
        [InlineData("scope-failure")]
        [InlineData("rbac-denied")]
        [InlineData("no-grants")]
        [InlineData("audit-failure")]
        [InlineData("token-revoked-after-audit")]
        [InlineData("expired-after-audit")]
        [InlineData("registry-allowed")]
        [InlineData("registry-missing")]
        [InlineData("registry-before-audit")]
        [InlineData("registry-after-audit")]
        [InlineData("registry-final")]
        [InlineData("registry-failure")]
        [InlineData("effective-https-allowed")]
        [InlineData("effective-https-insecure")]
        [InlineData("effective-https-foreign")]
        [InlineData("effective-https-cookie")]
        [InlineData("effective-https-denied")]
        [InlineData("effective-https-audit-failure")]
        [InlineData("effective-allowed")]
        [InlineData("effective-exact")]
        [InlineData("effective-same-token")]
        [InlineData("effective-lookup-failure")]
        [InlineData("effective-detail-failure")]
        [InlineData("effective-audit-failure")]
        [InlineData("effective-revoked-before-audit")]
        [InlineData("effective-reenrolled-after-audit")]
        [InlineData("effective-excluded-final")]
        [InlineData("effective-scope-changed")]
        [InlineData("effective-foreign-row")]
        [InlineData("effective-wrong-parent")]
        [InlineData("effective-pending-import")]
        [InlineData("effective-token-revoked-after-audit")]
        [InlineData("effective-expired-after-audit")]
        [InlineData("effective-rbac-denied")]
        [InlineData("effective-no-grants")]
        public async Task Mandate_checks_exact_live_resource_and_reuses_existing_rbac_gate(string variant)
        {
            var effective = variant.StartsWith("effective-", StringComparison.Ordinal);
            if (effective) variant = variant["effective-".Length..];
            using var f = new ServiceAuthenticationTestFixture();
            var token = TestContext.Current.CancellationToken;
            var tokens = new ServiceAccessTokenCompositionTestStore();
            var service = new ServiceAccessTokenService(new OidcOptions { Issuer = ServiceAuthenticationTestFixture.Issuer },
                f.Inventory, f.Inventory.Revision, f.Inventory.Sha256, Humans(), f, f, f, f, tokens, f);
            var issued = await service.TryIssueAsync(f.Placement.ClientId, f.Assertion(), token);
            Assert.NotNull(issued);

            var catalog = ServiceIdentityHostTestConfiguration.Catalog(f.Placement.Principal.IdentityScopeId, f.Placement.Application);
            var operation = new ServiceOperationDefinition("read-asset", catalog.Reference, catalog.ManifestSha256,
                "fixture", "services", Read, true);
            var tenant = new TenantReference(f.Placement.Principal.IdentityScopeId, Guid.NewGuid());
            var target = new ResourceScopeReference(tenant, f.Placement.Application, Guid.NewGuid());
            var scopeType = new ResourceScopeTypeKey("business");
            var mandate = new ServiceOperationMandate(Guid.NewGuid(), 1, variant != "revoked",
                variant == "foreign-client" ? new ServiceClientPlacement(Guid.NewGuid(), f.Placement.Principal, f.Placement.Application) : f.Placement,
                operation, target, scopeType, "fixture-enterprise", f.Now.AddMinutes(-5),
                variant == "expired" ? f.Now : f.Now.AddSeconds(120));
            // Hold type, external id and model constant. Only the authoritative reference differs.
            var sibling = new ResourceScopeReference(tenant, f.Placement.Application, Guid.NewGuid());
            var observedTarget = variant switch
            {
                "same-tenant-other-resource" => sibling,
                "other-tenant-same-resource-id" => new ResourceScopeReference(
                    new TenantReference(f.Placement.Principal.IdentityScopeId, Guid.NewGuid()),
                    f.Placement.Application, target.ResourceScopeId),
                _ => target
            };
            var record = new ResourceScope(observedTarget, variant == "wrong-model" ? 2 : catalog.Reference.Version,
                variant == "wrong-type" ? new ResourceScopeTypeKey("other") : scopeType,
                variant == "wrong-external-id" ? "other-enterprise" : mandate.ExternalResourceId, "Fixture", null,
                variant == "scope-disabled" ? ResourceScopeStatus.Disabled : ResourceScopeStatus.Active);
            var scopes = new ScopeStore(variant == "scope-missing" ? null : new VersionedRecord<ResourceScope>(record, 1))
            {
                Failure = variant == "scope-failure" ? new IOException("fixture scope failure") : null
            };
            var policy = new ManagedPolicyVersionReference(new ManagedPolicyReference(catalog.Reference.IdentityScopeId,
                catalog.Reference.Application, Guid.NewGuid()), 1);
            var assignment = new ServicePolicyAssignment(Guid.NewGuid(), f.Placement.Principal, tenant,
                catalog.Reference.Application, policy, catalog.Reference, target);
            var grant = new AssignedServiceCapabilityGrant(assignment, 2, new ManagedPolicyVersion(policy, catalog.Reference, f.Now),
                new ManagedPolicyStatement(Guid.NewGuid(), policy, catalog.Reference, new CapabilityPattern(Read)));
            var reader = new ServiceAssignedCapabilityReaderFake(() => variant == "no-grants" ? [] : [grant]);
            var adapter = new AdapterFake(_ => variant == "rbac-denied" ? RbacAuthorizationResult.Deny() : RbacAuthorizationResult.Allow());
            var audit = new ServiceAuthorizationAuditWriterFake
            {
                Result = variant != "audit-failure",
                AfterWrite = () =>
                {
                    if (variant == "scope-replaced-after-audit")
                    {
                        var other = new ResourceScope(sibling, catalog.Reference.Version, scopeType,
                            mandate.ExternalResourceId, "Fixture", null, ResourceScopeStatus.Active);
                        scopes.Current = new VersionedRecord<ResourceScope>(other, 1);
                    }
                    if (variant == "scope-changed") scopes.Current = new VersionedRecord<ResourceScope>(record, 2);
                    if (variant == "token-revoked-after-audit") tokens.SuppressLookup = true;
                    if (variant == "expired-after-audit") f.Now = mandate.ExpiresAt!.Value;
                }
            };
            var gate = new ServiceOperationAuthorizationGate(service,
                new ServiceCapabilityAuthorizationEvaluator(new ServicePrincipalTestCatalogStore(catalog), reader,
                    new RbacTrnCompiler(), adapter), [operation], audit);

            if (effective)
            {
                var parentId = Guid.NewGuid();
                var direct = variant == "exact";
                var calls = 0;
                var revoked = false;
                var details = audit.Details;
                audit.DetailResult = variant != "detail-failure";
                var head = new ServiceOperationMandateHead(mandate.MandateId, 1, 1,
                    ServiceOperationMandateEventKind.Imported, f.Placement, operation.OperationKey,
                    operation.Model, operation.ManifestSha256, target, scopeType, mandate.ExternalResourceId,
                    mandate.NotBefore, mandate.ExpiresAt, f.Now);
                Task<ServiceMandateResolution> Resolve(ResolvedDatabaseRoute route, ServiceMandateCoordinate coordinate,
                    CancellationToken ct)
                {
                    ct.ThrowIfCancellationRequested();
                    Assert.Same(f.Route, route);
                    calls++;
                    if (variant == "lookup-failure") throw new IOException("Unavailable");
                    var parent = new ServiceMandateObservation("issue", 1, true, parentId, 1, true)
                    {
                        NotBefore = mandate.NotBefore, ExpiresAt = mandate.ExpiresAt
                    };
                    if (revoked || (variant == "revoked-before-audit" && calls >= 2))
                        parent = parent with { Action = "revoke", Revision = 2 };
                    var member = new ServiceMandateObservation("enroll", 1, true, null, null, false);
                    if (variant == "reenrolled-after-audit" && calls >= 3)
                        member = member with { Revision = 3 };
                    var row = new ServiceMandateSnapshot(coordinate, 1, parent, member,
                        variant == "excluded-final" && calls == 4 ? new("exclude", 1, true, null, null, false) : null,
                        null, direct ? [new("imported", 1, true, mandate.MandateId, 1, true)] : []);
                    if (variant == "foreign-row") row = row with { Coordinate = coordinate with { Resource = Guid.NewGuid() } };
                    return Task.FromResult(ServiceMandateResolver.Resolve(coordinate, row));
                }
                var policyForService = new ServiceMandatePolicy(f.Placement, tenant, operation, scopeType,
                    variant == "wrong-parent" ? Guid.NewGuid() : parentId,
                    direct || variant == "pending-import" ? [mandate] : [],
                    new ServiceOperationMandateRegistry(new ExactHeadStore(head), f), scopes, f, Resolve);
                var bearer = issued.RevealBearer();
                if (variant.StartsWith("https-", StringComparison.Ordinal))
                {
                    var policyId = Guid.NewGuid();
                    var endpoint = new EffectiveServiceMandateEndpoint(gate,
                        [new ServiceMandateBinding(policyId, policyForService, target, mandate.ExternalResourceId)]);
                    var http = new DefaultHttpContext();
                    http.Request.Scheme = variant == "https-insecure" ? "http" : "https";
                    http.Request.Headers.Authorization = "Bearer " + bearer;
                    if (variant == "https-cookie") http.Request.Headers.Cookie = "session=fixture";
                    audit.DetailResult = variant != "https-audit-failure";
                    revoked = variant == "https-denied";
                    var response = await endpoint.CheckAsync(http, policyId,
                        variant == "https-foreign" ? sibling.ResourceScopeId : target.ResourceScopeId, token);
                    var status = variant switch
                    {
                        "https-allowed" => 200,
                        "https-cookie" or "https-insecure" => 400,
                        "https-audit-failure" => 503,
                        _ => 403
                    };
                    Assert.Equal(status, Assert.IsAssignableFrom<IStatusCodeHttpResult>(response).StatusCode);
                    Assert.Equal("no-store", http.Response.Headers.CacheControl.ToString());
                    if (status == 200)
                    {
                        var body = Assert.IsAssignableFrom<IValueHttpResult>(response).Value;
                        var json = System.Text.Json.JsonSerializer.SerializeToElement(body);
                        Assert.Equal("SERVICE_OPERATION_CHECK_V2", json.GetProperty("kind").GetString());
                        Assert.Equal("Tenant", json.GetProperty("source").GetString());
                        Assert.Equal(target.ResourceScopeId, json.GetProperty("resourceScopeId").GetGuid());
                        Assert.Equal(Assert.Single(audit.Events).EventId, json.GetProperty("auditEventId").GetGuid());
                        Assert.Equal(1L, json.GetProperty("membershipRevision").GetInt64());
                        Assert.DoesNotContain(bearer, json.GetRawText(), StringComparison.Ordinal);
                    }
                    else if (variant is "https-cookie" or "https-insecure" or "https-foreign")
                    {
                        Assert.Equal(0, calls);
                        Assert.Empty(audit.Events);
                    }
                    return;
                }
                Task<EffectiveMandateResult> Check() => gate.AuthorizeEffectiveMandateAsync(bearer, policyForService,
                    target, scopeType, mandate.ExternalResourceId, token);
                var outcome = await Check();
                var decision = variant switch
                {
                    "allowed" or "exact" or "same-token" => ServiceOperationAuthorizationDecision.Allowed,
                    "token-revoked-after-audit" => ServiceOperationAuthorizationDecision.Unauthenticated,
                    "lookup-failure" or "detail-failure" or "audit-failure" => ServiceOperationAuthorizationDecision.TechnicalFailure,
                    _ => ServiceOperationAuthorizationDecision.Denied
                };
                Assert.Equal(decision, outcome.Authorization.Decision);
                if (decision == ServiceOperationAuthorizationDecision.Allowed)
                {
                    Assert.Equal(4, calls);
                    var proof = Assert.IsType<EffectiveMandateProof>(outcome.Proof);
                    Assert.Equal(direct ? ServiceMandatePath.Exact : ServiceMandatePath.Tenant, proof.Source);
                    Assert.Equal(direct ? mandate.MandateId : parentId, proof.MandateId);
                    Assert.Equal(target.ResourceScopeId, proof.Coordinate.Resource);
                    Assert.Equal(tenant.TenantId, proof.Coordinate.Tenant);
                    Assert.Equal(Assert.Single(audit.Events).EventId, proof.AuditEventId);
                    var retained = Assert.Single(details);
                    Assert.Equal(proof.Source, retained.Source);
                    Assert.Equal(proof.MandateId, retained.MandateId);
                    Assert.Equal(proof.MembershipRevision, retained.MembershipRevision);
                    Assert.Equal(proof.AuditEventId, outcome.Authorization.Admission!.AuditEventId);
                    Assert.Equal(1, adapter.CallCount);
                    if (variant == "same-token")
                    {
                        revoked = true;
                        var second = await Check();
                        Assert.Equal(ServiceOperationAuthorizationDecision.Denied, second.Authorization.Decision);
                        Assert.Null(second.Proof);
                        Assert.Equal(1, adapter.CallCount);
                        Assert.Equal(ServiceMandateReason.ParentRequired, details.Last().Reason);
                    }
                }
                else
                {
                    Assert.Null(outcome.Authorization.Admission);
                    Assert.Null(outcome.Proof);
                    if (variant is "detail-failure" or "audit-failure")
                    {
                        Assert.Empty(details);
                        Assert.Empty(audit.Events);
                    }
                    if (variant is "pending-import" or "foreign-row" or "wrong-parent")
                        Assert.Equal(0, reader.Calls);
                    if (variant is "reenrolled-after-audit" or "excluded-final" or "scope-changed")
                    {
                        Assert.Equal(2, details.Count);
                        Assert.Equal(ServiceAuthorizationAuditDecision.Denied, audit.Events[1].Decision);
                    }
                }
                return;
            }

            var registryCalls = 0;
            Task<bool> ConfirmRegistry(AuthenticatedServiceTokenContext actor, CancellationToken ct)
            {
                ct.ThrowIfCancellationRequested();
                Assert.Same(f.Route, actor.Route);
                Assert.Equal(issued.TokenId, actor.TokenId);
                registryCalls++;
                if (variant == "registry-failure") throw new IOException("Fixture registry unavailable.");
                return Task.FromResult(variant switch
                {
                    "registry-missing" => false,
                    "registry-before-audit" => registryCalls < 2,
                    "registry-after-audit" => registryCalls < 3,
                    "registry-final" => registryCalls < 4,
                    _ => true
                });
            }
            var result = await gate.AuthorizeMandateAsync(issued.RevealBearer(), mandate, scopes, f, token,
                variant.StartsWith("registry-", StringComparison.Ordinal) ? ConfirmRegistry : null);
            if (variant.StartsWith("registry-", StringComparison.Ordinal))
                Assert.Equal(variant switch
                {
                    "registry-missing" or "registry-failure" => 1,
                    "registry-before-audit" => 2,
                    "registry-after-audit" => 3,
                    _ => 4
                }, registryCalls);
            var expected = variant switch
            {
                "allowed" or "registry-allowed" => ServiceOperationAuthorizationDecision.Allowed,
                "scope-failure" or "audit-failure" or "registry-failure" => ServiceOperationAuthorizationDecision.TechnicalFailure,
                "token-revoked-after-audit" => ServiceOperationAuthorizationDecision.Unauthenticated,
                _ => ServiceOperationAuthorizationDecision.Denied
            };
            Assert.Equal(expected, result.Decision);
            Assert.All(scopes.Routes, route => Assert.Same(f.Route, route));
            Assert.All(audit.Routes, route => Assert.Same(f.Route, route));
            Assert.All(tokens.Routes, route => Assert.Same(f.Route, route));
            Assert.Equal(2, f.RouteCalls);
            if (variant is "allowed" or "registry-allowed")
            {
                var admission = Assert.IsType<ServiceOperationAdmission>(result.Admission);
                Assert.Equal(issued.TokenId, admission.Actor.TokenId);
                Assert.Equal(target, admission.Request.ResourceScope);
                Assert.Equal(2, scopes.Routes.Count);
                Assert.Equal(2, reader.Calls);
                Assert.Equal(1, adapter.CallCount);
                Assert.Equal(Assert.Single(audit.Events).EventId, admission.AuditEventId);
            }
            else Assert.Null(result.Admission);
            if (variant is "expired" or "revoked" or "foreign-client")
            {
                Assert.Empty(scopes.Routes);
                Assert.Equal(0, reader.Calls);
            }
            if (variant is "same-tenant-other-resource" or "other-tenant-same-resource-id")
            {
                Assert.Single(scopes.Routes);
                Assert.Equal(0, reader.Calls);
                Assert.Equal(0, adapter.CallCount);
            }
            if (variant is "scope-changed" or "scope-replaced-after-audit")
            {
                Assert.Equal(2, scopes.Routes.Count);
                Assert.Equal(2, audit.Events.Count);
                Assert.Equal(ServiceAuthorizationAuditDecision.Denied, audit.Events[1].Decision);
            }
        }

        [Fact]
        public void Standing_requires_explicit_registry_configuration_and_no_expiry()
        {
            using var f = new ServiceAuthenticationTestFixture();
            var values = Values(f);
            values[MandatePrefix + "ValidityMode"] = "standing";
            values.Remove(MandatePrefix + "ExpiresAt");
            // Missing source defaults to configuration. Both static paths must fail
            // at preparation, rather than merely relying on a later runtime check.
            var implicitStatic = Assert.Throws<InvalidOperationException>(() => Load(values));
            Assert.Contains("Standing mandates require the durable registry", implicitStatic.Message);
            values[Prefix + "OperationMandateSource"] = "configuration";
            var explicitStatic = Assert.Throws<InvalidOperationException>(() => Load(values));
            Assert.Contains("Standing mandates require the durable registry", explicitStatic.Message);
            values[Prefix + "OperationMandateSource"] = "registry";
            var mandate = Assert.Single(Load(values).Mandates);
            Assert.True(mandate.IsStanding);
            Assert.Null(mandate.ExpiresAt);
            Assert.False(mandate.IsCurrent(mandate.NotBefore.AddTicks(-1)));
            Assert.True(mandate.IsCurrent(mandate.NotBefore.AddYears(20)));
            values[MandatePrefix + "ExpiresAt"] = "2026-12-10T13:00:00.000Z";
            Assert.Throws<InvalidOperationException>(() => Load(values));
            values.Remove(MandatePrefix + "ExpiresAt");
            values[MandatePrefix + "ValidityMode"] = "temporary";
            Assert.Throws<InvalidOperationException>(() => Load(values));
        }

        [Theory]
        [InlineData("configuration", false)]
        [InlineData("registry", true)]
        public void Mandate_source_is_explicit_and_static_is_compatible(string mode, bool registryMode)
        {
            using var f = new ServiceAuthenticationTestFixture();
            var values = Values(f);
            Assert.False(Load(values).UsesMandateRegistry);
            values[Prefix + "OperationMandateSource"] = mode;
            Assert.Equal(registryMode, Load(values).UsesMandateRegistry);
            values[Prefix + "OperationMandateSource"] = "fallback";
            Assert.Throws<InvalidOperationException>(() => Load(values));
            values[Prefix + "OperationMandateSource"] = "registry";
            values[MandatePrefix + "Status"] = "revoked";
            Assert.Throws<InvalidOperationException>(() => Load(values));
        }

        [Theory]
        [InlineData("http")]
        [InlineData("query")]
        [InlineData("body")]
        [InlineData("cookie")]
        [InlineData("origin")]
        [InlineData("human-session")]
        [InlineData("chunked")]
        [InlineData("valid")]
        public void Mandate_transport_refuses_browser_mixed_credentials_and_caller_target_payload(string variant)
        {
            var request = new DefaultHttpContext().Request;
            request.Scheme = variant == "http" ? "http" : "https";
            switch (variant)
            {
                case "query": request.QueryString = new QueryString("?tenant=other"); break;
                case "body": request.ContentLength = 1; break;
                case "cookie": request.Headers["Cookie"] = "fixture"; break;
                case "origin": request.Headers["Origin"] = "https://fixture.example.test"; break;
                case "human-session": request.Headers["X-Identity-Access-Session"] = "fixture"; break;
                case "chunked": request.Headers["Transfer-Encoding"] = "chunked"; break;
            }
            Assert.Equal(variant == "valid", ServiceOperationMandateHttpEndpoints.IsHeadlessHttps(request));
        }

        private sealed class ExactHeadStore(ServiceOperationMandateHead head) : IServiceOperationMandateStore
        {
            public Task<ServiceOperationMandateHead?> GetHeadAsync(ResolvedDatabaseRoute route, Guid mandateId,
                CancellationToken cancellationToken)
            {
                cancellationToken.ThrowIfCancellationRequested();
                return Task.FromResult<ServiceOperationMandateHead?>(head.MandateId == mandateId ? head : null);
            }
        }

        private sealed class ScopeStore(VersionedRecord<ResourceScope>? current) : IResourceScopeStore
        {
            internal VersionedRecord<ResourceScope>? Current { get; set; } = current;
            internal Exception? Failure { get; init; }
            internal List<ResolvedDatabaseRoute> Routes { get; } = [];

            public Task<VersionedRecord<ResourceScope>?> GetAsync(ResolvedDatabaseRoute route,
                ResourceScopeReference reference, CancellationToken cancellationToken)
            {
                cancellationToken.ThrowIfCancellationRequested();
                Routes.Add(route);
                if (Failure is { } failure) throw failure;
                return Task.FromResult(Current);
            }

            public Task<IReadOnlyList<VersionedRecord<ResourceScope>>> ListAsync(ResolvedDatabaseRoute route,
                TenantReference tenant, ApplicationKey application, string? search, int offset, int limit,
                CancellationToken cancellationToken) => throw new NotSupportedException();
            public Task<VersionedRecord<ResourceScope>> CreateAsync(ResolvedDatabaseRoute route, ResourceScope scope,
                CancellationToken cancellationToken) => throw new NotSupportedException();
            public Task<VersionedRecord<ResourceScope>> UpdateAsync(ResolvedDatabaseRoute route, ResourceScope scope,
                long expectedVersion, CancellationToken cancellationToken) => throw new NotSupportedException();
        }
    }
}
