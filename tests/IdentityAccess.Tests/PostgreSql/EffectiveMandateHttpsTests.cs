#if SERVICE_IDENTITY_NATIVE_QUALIFICATION && SERVICE_OPERATION_MANDATE_NATIVE_QUALIFICATION
using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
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
using IdentityAccess.Infrastructure.PostgreSql;
using IdentityAccess.Infrastructure.PostgreSql.Directory;
using IdentityAccess.Infrastructure.PostgreSql.Security;
using IdentityAccess.Rbac;
using IdentityAccess.Rbac.MultiplexedAdapter;
using IdentityAccess.Tests.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace IdentityAccess.Tests.PostgreSql
{
    public sealed class EffectiveMandateHttpsTests(ITestOutputHelper output)
    {
        private const string Issuer = ServiceOperationNativeScenario.Issuer;
        private static readonly string[] Operations = ["submit", "map", "materialize", "plan", "capture", "publish"];

        [Fact]
        public Task Machine_checks_use_isolated_governed_targets() => RunAsync(false);

        [Fact]
        public Task Machine_checks_survive_host_restart_and_registry_outage() => RunAsync(true);

        [Fact]
        public Task Machine_checks_use_typescript_sdk_after_recovery() => RunAsync(true, true);

        [Fact]
        public Task Machine_checks_isolate_applications_in_one_tenant() => RunAsync(false, applications: true);

        private async Task RunAsync(bool recovery, bool sdk = false, bool applications = false)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
            timeout.CancelAfter(TimeSpan.FromMinutes(6));
            var ct = timeout.Token;
            var settings = await MandateHttpsFixture.LoadAsync(ct);
            var rbac = ServiceExternalRbacQualification.Create(output, settings.Directory, settings.Core, settings.Abstractions);
            var scope = Guid.NewGuid();
            var app = new ApplicationKey("mandate-worker");
            var route = new ResolvedDatabaseRoute(new DatabaseRouteRequest(app, scope),
                ServicePrincipalQualificationConnectionFactory.Destination,
                new ConnectionSecretReference("qualification:mandate-https"), 1, 1);
            await using var factory = await settings.CreateStoreAsync(route, ct);
            output.WriteLine("Disposable PostgreSQL attested and migrated.");
            var tenant = new TenantReference(scope, Guid.NewGuid());
            var foreign = new TenantReference(scope, Guid.NewGuid());
            var tenants = new PostgreSqlTenantDirectoryStore(factory);
            await tenants.CreateAsync(route, new Tenant(tenant, "First tenant"), ct);
            await tenants.CreateAsync(route, new Tenant(foreign, "Second tenant"), ct);
            await RunApplicationAsync(factory, route, tenant, foreign, settings, rbac, recovery, sdk, applications, null, ct);
        }

        private async Task RunApplicationAsync(PostgreSqlConnectionFactory factory, ResolvedDatabaseRoute route,
            TenantReference tenant, TenantReference foreign, MandateHttpsFixture settings,
            MultiplexedRbacAuthorizationAdapter rbac, bool recovery, bool sdk, bool applications,
            ApplicationProbe? peer, CancellationToken ct)
        {
            var app = route.Request.Application;
            var scope = route.Request.IdentityScopeId;
            var principal = new ServicePrincipalReference(scope, Guid.NewGuid());
            var type = new ResourceScopeTypeKey("business");
            var catalog = await SeedAsync(factory, route, principal, type, ct);
            var definitions = Operations.Select(name => new ServiceOperationDefinition(name, catalog.Reference,
                catalog.ManifestSha256, "fixture", "services", new CapabilityKey("asset", "registry", name), true)).ToArray();
            using var rsa = RSA.Create(2048);
            var machine = await ServiceOperationNativeScenario.PrepareClientAsync(factory, route, principal, rsa, ct);
            var placement = machine.Placement;
            using var siblingKey = RSA.Create(2048);
            var sibling = await ServiceOperationNativeScenario.PrepareClientAsync(factory, route, principal, siblingKey, ct, placement);
            var targets = new Dictionary<string, ResourceScopeReference>();
            var resources = new PostgreSqlResourceScopeStore(factory);
            foreach (var name in new[] { "A", "B", "C", "D", "E", "F" })
            {
                var target = new ResourceScopeReference(name == "D" ? foreign : tenant, app, Guid.NewGuid());
                await resources.CreateAsync(route, new ResourceScope(target, 1, type, name, "Business " + name, null), ct);
                targets.Add(name, target);
            }
            await GrantAsync(factory, route, principal, catalog, targets, ct);
            var start = DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.ToUnixTimeSeconds() - 5);
            var direct = new List<ServiceOperationMandate>();
            var registry = new ServiceOperationMandateRegistry(new PostgreSqlServiceOperationMandateStore(factory), TimeProvider.System);
            var imports = new PostgreSqlServiceOperationMandateAdministrationStore(factory);
            var store = new PostgreSqlServiceMandateReviewStore(factory);
            var resolver = new PostgreSqlServiceMandateResolver(factory);
            var human = new AdministrationRequestContext(new SubjectReference(scope, Guid.NewGuid()), Guid.NewGuid(),
                "fixture-human", app, "local-session", start.AddMinutes(10));
            ServiceOperationMandateMutationActor Attribute(Activity activity)
            {
                var correlation = Guid.NewGuid().ToString("D");
                activity.SetTag(SecurityAuditActivityTagNames.CorrelationId, correlation);
                AdministrationAuditActivityContext.Apply(human);
                return new(human.Subject, human.SessionId, human.Application, human.ClientId,
                    human.AuthenticationContextKey, correlation, human.ExpiresAt);
            }
            foreach (var operation in definitions)
            {
                foreach (var name in new[] { "A", "B" })
                {
                    if (name == "B" && operation.OperationKey is not ("capture" or "publish")) continue;
                    var template = new ServiceOperationMandate(Guid.NewGuid(), 1, true, placement, operation,
                        targets[name], type, name, start, null);
                    var head = new ServiceOperationMandateHead(template.MandateId, 1, 1,
                        ServiceOperationMandateEventKind.Imported, placement, operation.OperationKey, catalog.Reference,
                        catalog.ManifestSha256, template.Target, type, name, start, null, start);
                    using var activity = new Activity("fixture-direct-import").Start();
                    await imports.AppendGovernedAsync(route, head, ServiceOperationMandateEventKind.Imported,
                        null, Attribute(activity), ct);
                    direct.Add(template);
                }
            }
            var bindings = new List<ServiceMandateBinding>();
            var policies = new List<ServiceMandatePolicy>();
            foreach (var op in definitions)
            {
                var policy = new ServiceMandatePolicy(placement, tenant, op, type, Guid.NewGuid(), direct,
                    registry, resources, TimeProvider.System, resolver.ResolveAsync);
                policies.Add(policy);
                var policyId = Guid.NewGuid();
                foreach (var pair in targets.Where(p => p.Value.Tenant == tenant))
                    bindings.Add(new(policyId, policy, pair.Value, pair.Key));
            }
            async Task<ServiceMandateReview> ApplyAsync(ServiceMandatePolicy policy, string stream, string action,
                params string[] names)
            {
                var change = new ServiceMandateChange(Guid.NewGuid(), stream, action,
                    stream == "parent" ? policy.ParentId : null, action == "issue" ? start : null);
                var plan = ServiceMandatePlan.Prepare(store, change, policy, bindings,
                    names.Select(name => targets[name].ResourceScopeId).ToHashSet());
                var preview = await plan.RunAsync(route, null, null, ct);
                Assert.NotNull(preview);
                using var activity = new Activity("fixture-approval").Start();
                var approved = await plan.RunAsync(route, preview.Digest, Attribute(activity), ct);
                Assert.NotNull(approved);
                Assert.Equal(preview.Digest, approved.Digest);
                return approved;
            }

            var reached = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var release = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var armed = 0;
            var adapter = new ServiceOperationNativeRbacGate(rbac, async token =>
            {
                if (Interlocked.Exchange(ref armed, 0) == 0) return;
                reached.TrySetResult(true);
                await release.Task.WaitAsync(TimeSpan.FromSeconds(30), token);
            });
            using var tlsKey = RSA.Create(2048);
            using var certificate = Certificate(tlsKey);
            var wrongExternal = new ServiceMandateBinding(Guid.NewGuid(), policies[0], targets["B"], "A");
            WebApplication BuildHost()
            {
                var authentication = sibling.CreateTokens();
                var gate = new ServiceOperationAuthorizationGate(authentication, new ServiceCapabilityAuthorizationEvaluator(
                    new PostgreSqlApplicationSecurityCatalogStore(factory), new PostgreSqlServiceAssignedCapabilityReader(factory),
                    new RbacTrnCompiler(), adapter), definitions, new PostgreSqlServiceAuthorizationAuditWriter(factory));
                var liveRegistry = new ServiceOperationMandateRegistry(new PostgreSqlServiceOperationMandateStore(factory), TimeProvider.System);
                var liveResolver = new PostgreSqlServiceMandateResolver(factory);
                var liveResources = new PostgreSqlResourceScopeStore(factory);
                var prepared = policies.ToDictionary(p => p, p => new ServiceMandatePolicy(placement, tenant,
                    p.Operation, type, p.ParentId, direct, liveRegistry, liveResources, TimeProvider.System, liveResolver.ResolveAsync));
                var runtime = new ServiceIdentityHostRuntime(authentication, gate, [], direct, liveRegistry);
                var builder = WebApplication.CreateEmptyBuilder(new WebApplicationOptions { Args = [] });
                builder.Logging.ClearProviders();
                builder.Services.AddRouting();
                builder.WebHost.UseKestrel(k => k.Listen(IPAddress.Loopback, 0, listen => listen.UseHttps(certificate)));
                var application = builder.Build();
                ServiceTokenHttpEndpoints.Map(application, runtime, TimeProvider.System);
                new EffectiveServiceMandateEndpoint(gate, bindings.Append(wrongExternal)
                    .Select(b => b with { Policy = prepared[b.Policy] })).Map(application);
                return application;
            }

            HttpClient Connect(WebApplication application)
            {
                var address = new Uri(Assert.Single(application.Urls));
                Assert.True(address.Scheme == "https" && address.Host == "127.0.0.1" && address.Port > 0);
                var handler = new HttpClientHandler
                {
                    UseProxy = false, UseCookies = false, AllowAutoRedirect = false,
                    ServerCertificateCustomValidationCallback = (request, cert, _, _) =>
                        request.RequestUri?.Authority == address.Authority && cert is not null &&
                        cert.RawData.AsSpan().SequenceEqual(certificate.RawData)
                };
                return new HttpClient(handler) { BaseAddress = address, Timeout = TimeSpan.FromSeconds(45) };
            }
            await using var host = BuildHost();
            await host.StartAsync(ct);
            using var http = Connect(host);
            async Task<(string Bearer, Guid Id)> ExchangeAsync(RSA signingKey, Guid keyId, string clientId)
            {
                var time = DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.ToUnixTimeSeconds());
                var assertion = ServiceAssertionTestSigner.Sign(signingKey, keyId, clientId, Issuer,
                    Guid.NewGuid(), time.AddSeconds(-5), time.AddSeconds(-2), time.AddSeconds(100));
                using var form = new FormUrlEncodedContent(new Dictionary<string,string>
                {
                    ["grant_type"] = "client_credentials", ["client_id"] = clientId,
                    ["client_assertion_type"] = ServiceTokenHttpEndpoints.AssertionType, ["client_assertion"] = assertion
                });
                using var exchange = await http.PostAsync(ServiceTokenHttpEndpoints.TokenPath, form, ct);
                Assert.Equal(HttpStatusCode.OK, exchange.StatusCode);
                using var issuance = JsonDocument.Parse(await exchange.Content.ReadAsStringAsync(ct));
                var access = issuance.RootElement.GetProperty("access_token").GetString();
                Assert.False(string.IsNullOrWhiteSpace(access));
                var issuedId = issuance.RootElement.GetProperty("token_id").GetGuid();
                using var replay = await http.PostAsync(ServiceTokenHttpEndpoints.TokenPath, form, ct);
                Assert.Equal(HttpStatusCode.Unauthorized, replay.StatusCode);
                return (access!, issuedId);
            }
            var (bearer, tokenId) = await ExchangeAsync(rsa, machine.Key.KeyId, placement.ClientId);
            var otherToken = await ExchangeAsync(siblingKey, sibling.Key.KeyId, sibling.Placement.ClientId);
            Assert.NotEqual(tokenId, otherToken.Id);
            output.WriteLine("HTTPS service exchange verified. Replayed assertion refused.");
            var audits = new System.Collections.Concurrent.ConcurrentDictionary<Guid, byte>();
            var client = http;
            async Task CheckAsync(ServiceMandatePolicy policy, string name, string? source, string? alternate = null, Guid? bindingId = null,
                bool unavailable = false)
            {
                var policyId = bindingId ?? bindings.First(b => ReferenceEquals(b.Policy, policy)).PolicyId;
                var resourceId = targets[name].ResourceScopeId;
                using var request = new HttpRequestMessage(HttpMethod.Post,
                    $"/api/v2/service-identity/policies/{policyId:D}/resources/{resourceId:D}/check");
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", alternate ?? bearer);
                using var response = await client.SendAsync(request, ct);
                if (unavailable)
                {
                    Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
                    using var failure = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
                    Assert.Single(failure.RootElement.EnumerateObject());
                    Assert.Equal("temporarily_unavailable", failure.RootElement.GetProperty("error").GetString());
                    return;
                }
                Assert.True(response.StatusCode == (source is null ? HttpStatusCode.Forbidden : HttpStatusCode.OK),
                    $"Unexpected status {(int)response.StatusCode} on {name}/{policy.Operation.OperationKey}, expected {source ?? "denied"}.");
                using var payload = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
                var row = payload.RootElement;
                if (source is null)
                {
                    Assert.Equal("mandate_denied", row.GetProperty("error").GetString());
                    Assert.Single(row.EnumerateObject());
                    return;
                }
                Assert.Equal("SERVICE_OPERATION_CHECK_V2", row.GetProperty("kind").GetString());
                Assert.Equal("allowed", row.GetProperty("decision").GetString());
                Assert.Equal(source, row.GetProperty("source").GetString());
                Assert.Equal(app.Value, row.GetProperty("applicationKey").GetString());
                Assert.Equal(scope, row.GetProperty("identityScopeId").GetGuid());
                Assert.Equal(principal.ServicePrincipalId, row.GetProperty("servicePrincipalId").GetGuid());
                Assert.Equal(placement.ClientId, row.GetProperty("clientId").GetString());
                Assert.Equal(catalog.ManifestSha256, row.GetProperty("manifestSha256").GetString());
                Assert.Equal(tenant.TenantId, row.GetProperty("tenantId").GetGuid());
                Assert.Equal(resourceId, row.GetProperty("resourceScopeId").GetGuid());
                Assert.Equal(name, row.GetProperty("externalResourceId").GetString());
                Assert.Equal(policyId, row.GetProperty("policyId").GetGuid());
                Assert.Equal(policy.Operation.OperationKey, row.GetProperty("operationKey").GetString());
                Assert.Equal(tokenId, row.GetProperty("tokenId").GetGuid());
                var expected = source == "Tenant" ? policy.ParentId!.Value :
                    direct.Single(t => t.Target == targets[name] && t.Operation == policy.Operation).MandateId;
                Assert.Equal(expected, row.GetProperty("mandateId").GetGuid());
                Assert.True(audits.TryAdd(row.GetProperty("auditEventId").GetGuid(), 0));
            }

            foreach (var policy in policies)
            {
                await CheckAsync(policy, "A", "Exact");
                await CheckAsync(policy, "B", policy.Operation.OperationKey is "capture" or "publish" ? "Exact" : null);
                await ApplyAsync(policy, "parent", "issue");
            }
            output.WriteLine("Baseline A=6 direct, B=2 direct and 4 denied.");
            var first = policies[0];
            await CheckAsync(first, "B", null);
            var impact = await ApplyAsync(first, "membership", "enroll", "B", "E", "F");
            Assert.Equal(16, impact.Added);
            foreach (var policy in policies)
            {
                await CheckAsync(policy, "A", "Exact");
                await CheckAsync(policy, "B", policy.Operation.OperationKey is "capture" or "publish" ? "Exact" : "Tenant");
                await CheckAsync(policy, "C", null);
                await CheckAsync(policy, "D", null);
                await CheckAsync(policy, "E", "Tenant");
                await CheckAsync(policy, "F", "Tenant");
            }
            output.WriteLine("A unchanged, B=2 direct + 4 inherited, C and D refused, E and F fully inherited.");
            await CheckAsync(first, "B", null, otherToken.Bearer);
            await CheckAsync(first, "A", null, otherToken.Bearer);
            await CheckAsync(first, "B", null, bindingId: wrongExternal.PolicyId);
            output.WriteLine("Sibling client and false external target refused.");
            if (applications)
            {
                var probe = new ApplicationProbe(http, bearer, bindings.First(b => ReferenceEquals(b.Policy, first)).PolicyId,
                    targets["B"].ResourceScopeId, () => CheckAsync(first, "B", "Tenant"));
                if (peer is null)
                {
                    var second = new ResolvedDatabaseRoute(new DatabaseRouteRequest(new ApplicationKey("mandate-secondary"), scope),
                        ServicePrincipalQualificationConnectionFactory.Destination, route.ConnectionSecretReference, 1, 1);
                    await RunApplicationAsync(factory, second, tenant, foreign, settings, rbac, false, false, true, probe, ct);
                    await probe.CheckOwnAsync();
                }
                else
                {
                    await using var shared = (NpgsqlConnection)await factory.OpenAsync(route, ct);
                    await ApplicationProbe.VerifyIsolationAsync(peer, probe, shared, ct);
                    output.WriteLine("Two live applications, same tenant. Crossed tokens, policies and resources refused both ways.");
                }
            }
            await ApplyAsync(first, "service", "exclude", "B");
            await CheckAsync(first, "B", null);
            await CheckAsync(policies[^1], "B", null);
            await ApplyAsync(first, "service", "clear", "B");
            await CheckAsync(first, "B", "Tenant");
            Interlocked.Exchange(ref armed, 1);
            var pending = CheckAsync(first, "B", null);
            try
            {
                var boundary = await Task.WhenAny(reached.Task, pending).WaitAsync(TimeSpan.FromSeconds(20), ct);
                if (boundary == pending) await pending;
                Assert.Same(reached.Task, boundary);
                await ApplyAsync(first, "parent", "revoke");
            }
            finally { release.TrySetResult(true); }
            await pending;
            await CheckAsync(first, "B", null);
            if (peer is not null)
            {
                await peer.CheckOwnAsync();
                output.WriteLine("Revoking the second application parent preserved the first application admission.");
            }
            await CheckAsync(first, "A", "Exact");
            await CheckAsync(policies[^1], "B", "Exact");
            await resources.UpdateAsync(route, new ResourceScope(targets["E"], 1, type, "E", "Business E", null,
                ResourceScopeStatus.Disabled), 1, ct);
            await CheckAsync(policies[1], "E", null);
            await resources.UpdateAsync(route, new ResourceScope(targets["E"], 1, type, "E", "Business E", null,
                ResourceScopeStatus.Active), 2, ct);
            await CheckAsync(policies[1], "E", null);
            output.WriteLine("Disabled and reactivated resource denied without re-enrollment.");
            await using var db = (NpgsqlConnection)await factory.OpenAsync(route, ct);
            await host.StopAsync(ct);
            if (recovery)
            {
                await using var restarted = BuildHost();
                await restarted.StartAsync(ct);
                using var next = Connect(restarted);
                client = next;
                async Task CheckBurstAsync()
                {
                    var before = audits.Count;
                    await Task.WhenAll(
                        CheckAsync(first, "A", "Exact"), CheckAsync(first, "B", null),
                        CheckAsync(policies[1], "B", "Tenant"), CheckAsync(policies[1], "E", null),
                        CheckAsync(policies[1], "F", "Tenant"), CheckAsync(policies[1], "D", null),
                        CheckAsync(policies[^1], "B", "Exact"), CheckAsync(first, "A", null, otherToken.Bearer));
                    Assert.Equal(before + 4, audits.Count);
                }
                await CheckBurstAsync();
                output.WriteLine("Rebuilt HTTPS host accepted the persisted token and enforced prior revocations.");
                async Task<long> AllowedAsync()
                {
                    await using var count = new NpgsqlCommand("""
                        SELECT count(*) FROM identity_access.service_authorization_events WHERE decision=4
                        """, db);
                    return (long)(await count.ExecuteScalarAsync(ct))!;
                }
                Assert.StartsWith(ServicePrincipalQualificationConnectionFactory.DatabasePrefix, db.Database);
                var connected = new NpgsqlConnectionStringBuilder(db.ConnectionString);
                Assert.Equal(settings.Port, connected.Port);
                Assert.Equal("127.0.0.1", connected.Host);
                var beforeFailure = await AllowedAsync();
                await using var interrupt = new NpgsqlCommand("""
                    ALTER TABLE identity_access.service_governance_events RENAME TO interrupted_governance_events
                    """, db);
                await interrupt.ExecuteNonQueryAsync(ct);
                try
                {
                    await Task.WhenAll(CheckAsync(first, "A", null, unavailable: true),
                        CheckAsync(policies[1], "B", null, unavailable: true));
                    Assert.Equal(beforeFailure, await AllowedAsync());
                }
                finally
                {
                    await using var restore = new NpgsqlCommand("""
                        ALTER TABLE identity_access.interrupted_governance_events RENAME TO service_governance_events
                        """, db);
                    await restore.ExecuteNonQueryAsync(ct);
                }
                await CheckBurstAsync();
                Assert.Equal(beforeFailure + 4, await AllowedAsync());
                if (sdk)
                {
                    object Target(ServiceMandatePolicy policy, string name, bool exact)
                    {
                        var resource = targets[name];
                        return new
                        {
                            policyId = bindings.First(b => ReferenceEquals(b.Policy, policy)).PolicyId,
                            source = exact ? "Exact" : "Tenant",
                            mandateId = exact ? direct.Single(t => t.Target == resource && t.Operation == policy.Operation).MandateId
                                : policy.ParentId!.Value,
                            mandateVersion = 1, operationKey = policy.Operation.OperationKey, identityScopeId = scope,
                            applicationKey = app.Value, servicePrincipalId = principal.ServicePrincipalId,
                            clientId = placement.ClientId, tenantId = tenant.TenantId, resourceScopeId = resource.ResourceScopeId,
                            scopeType = type.Value, externalResourceId = name, modelVersion = policy.Operation.Model.Version,
                            manifestSha256 = catalog.ManifestSha256, resourceVersion = 1
                        };
                    }
                    var now = DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.ToUnixTimeSeconds());
                    var input = new
                    {
                        address = next.BaseAddress, certificate = certificate.ExportCertificatePem(),
                        assertion = ServiceAssertionTestSigner.Sign(rsa, machine.Key.KeyId, placement.ClientId, Issuer,
                            Guid.NewGuid(), now.AddSeconds(-5), now.AddSeconds(-2), now.AddSeconds(100)),
                        exact = Target(first, "A", true), inherited = Target(policies[1], "B", false),
                        revoked = Target(first, "B", false), unregistered = Target(policies[1], "C", false)
                    };
                    var prior = await AllowedAsync();
                    await VerifySdkAsync(settings.Schema, input, db, tokenId, app.Value, ct);
                    Assert.Equal(prior + 2, await AllowedAsync());
                    output.WriteLine("TypeScript SDK verified exact and inherited admissions, revoked parent and missing enrollment.");
                }
                await restarted.StopAsync(ct);
                output.WriteLine("Registry outage returned two 503 responses with zero new admissions. Concurrent checks recovered.");
            }
            await VerifyAdmissionsAsync(db, tokenId, audits.Keys.ToArray(), app.Value, ct);
            output.WriteLine($"Confirmed {audits.Count} distinct persisted admissions. In-flight and subsequent checks denied after revocation.");
        }

        private static async Task VerifySdkAsync(string schema, object input, NpgsqlConnection db, Guid original, string application, CancellationToken ct)
        {
            var script = Path.GetFullPath(Path.Combine(schema, "..", "..", "..", "scripts", "service-identity", "mandate-sdk-https.mjs"));
            var start = new ProcessStartInfo("node")
            {
                UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true,
                StandardInputEncoding = new System.Text.UTF8Encoding(false)
            };
            start.ArgumentList.Add(script);
            using var process = Process.Start(start) ?? throw new InvalidOperationException("Node unavailable.");
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(TimeSpan.FromSeconds(45));
            string result;
            try
            {
                await process.StandardInput.WriteAsync(JsonSerializer.Serialize(input).AsMemory(), limit.Token);
                process.StandardInput.Close();
                result = await process.StandardOutput.ReadToEndAsync(limit.Token);
                await process.WaitForExitAsync(limit.Token);
                Assert.Equal(0, process.ExitCode);
            }
            finally
            {
                if (!process.HasExited) process.Kill();
            }
            using var receipt = JsonDocument.Parse(result);
            var issued = receipt.RootElement.GetProperty("token").GetGuid();
            Assert.NotEqual(original, issued);
            var ids = receipt.RootElement.GetProperty("ids").EnumerateArray().Select(x => x.GetGuid()).ToArray();
            Assert.Collection(ids, id => Assert.NotEqual(Guid.Empty, id), id => Assert.NotEqual(Guid.Empty, id));
            Assert.NotEqual(ids[0], ids[1]);
            await VerifyAdmissionsAsync(db, issued, ids, application, ct);
        }

        private static async Task VerifyAdmissionsAsync(NpgsqlConnection db, Guid issued, Guid[] ids, string application, CancellationToken ct)
        {
            await using var query = new NpgsqlCommand("""
                SELECT count(*) FROM identity_access.service_authorization_events e
                JOIN identity_access.service_mandate_audit_details d USING(event_id)
                WHERE e.token_id=@token AND e.decision=4 AND e.event_id=ANY(@ids)
                  AND e.application_key=@application
                """, db);
            query.Parameters.AddWithValue("application", application);
            query.Parameters.AddWithValue("token", issued);
            query.Parameters.AddWithValue("ids", ids);
            Assert.Equal(ids.LongLength, (long)(await query.ExecuteScalarAsync(ct))!);
        }

        private static X509Certificate2 Certificate(RSA key)
        {
            var request = new CertificateRequest("CN=localhost", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            var names = new SubjectAlternativeNameBuilder();
            names.AddIpAddress(IPAddress.Loopback);
            request.CertificateExtensions.Add(names.Build());
            request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(
                new OidCollection { new Oid("1.3.6.1.5.5.7.3.1") }, false));
            using var cert = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-1), DateTimeOffset.UtcNow.AddHours(1));
            return X509CertificateLoader.LoadPkcs12(cert.Export(X509ContentType.Pfx), null, X509KeyStorageFlags.DefaultKeySet);
        }

        private static async Task<RegisteredApplicationSecurityModel> SeedAsync(PostgreSqlConnectionFactory factory,
            ResolvedDatabaseRoute route, ServicePrincipalReference principal,
            ResourceScopeTypeKey type, CancellationToken token)
        {
            var app = route.Request.Application;
            var scope = route.Request.IdentityScopeId;
            var manifest = new ApplicationSecurityManifest(1, app, 1, "fixture", ["services"],
                Operations.Select(name => new ApplicationSecurityManifestCapability(
                    new CapabilityKey("asset", "registry", name), "Fixture " + name)).ToArray());
            var registered = await new PostgreSqlApplicationSecurityCatalogStore(factory).RegisterAsync(route,
                new RegisteredApplicationSecurityModel(scope, manifest, new ApplicationSecurityManifestFingerprint().Compute(manifest)), token);
            var principals = new PostgreSqlServicePrincipalDirectoryStore(factory);
            await principals.CreateAsync(route, new ServicePrincipal(principal, app, "Service fixture"), token);
            await principals.TransitionAsync(route, principal, ServicePrincipalStatus.Pending, ServicePrincipalStatus.Active, 1, token);
            await using var db = (NpgsqlConnection)await factory.OpenAsync(route, token);
            await using var seed = new NpgsqlCommand("""
                INSERT INTO identity_access.application_scope_types
                (identity_scope_id, application_key, model_version, scope_type_key, display_name, can_attach_to_tenant)
                VALUES (@scope, @app, 1, @type, 'Fixture business', TRUE)
                """, db);
            seed.Parameters.AddWithValue("scope", scope);
            seed.Parameters.AddWithValue("app", app.Value);
            seed.Parameters.AddWithValue("type", type.Value);
            await seed.ExecuteNonQueryAsync(token);
            return registered;
        }

        private static async Task GrantAsync(PostgreSqlConnectionFactory factory, ResolvedDatabaseRoute route,
            ServicePrincipalReference principal, RegisteredApplicationSecurityModel catalog,
            Dictionary<string, ResourceScopeReference> targets, CancellationToken token)
        {
            var app = route.Request.Application;
            var policy = new ManagedPolicyReference(route.Request.IdentityScopeId, app, Guid.NewGuid());
            var versions = new PostgreSqlManagedPolicyVersionStore(factory);
            var statements = new PostgreSqlManagedPolicyStatementStore(factory);
            var version = new ManagedPolicyVersionReference(policy, 1);
            await new PostgreSqlManagedPolicyStore(factory).CreateAsync(route, new ManagedPolicy(policy,
                new ManagedPolicyKey("mandate-fixture"), "Fixture operations"), token);
            await versions.CreateAsync(route, new ManagedPolicyVersion(version, catalog.Reference), token);
            foreach (var name in Operations)
                await statements.AddAsync(route, new ManagedPolicyStatement(Guid.NewGuid(), version, catalog.Reference,
                    new CapabilityPattern(new CapabilityKey("asset", "registry", name))), token);
            Assert.NotNull(await versions.PublishAsync(route, version, token));
            var store = new PostgreSqlServicePolicyAssignmentStore(factory);
            foreach (var target in targets.Values)
            {
                var assignment = new ServicePolicyAssignment(Guid.NewGuid(), principal, target.Tenant, app, version,
                    catalog.Reference, target);
                Assert.Equal(1L, await store.CreateAsync(route, assignment, token));
                Assert.Equal(2L, await store.TransitionAsync(route, assignment, ServicePolicyAssignmentStatus.Pending,
                    ServicePolicyAssignmentStatus.Active, 1, token));
            }
        }
    }
}
#endif
