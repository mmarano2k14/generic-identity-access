#if SERVICE_IDENTITY_NATIVE_QUALIFICATION
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using IdentityAccess.Api.Security;
using IdentityAccess.Application.Authentication;
using IdentityAccess.Application.Routing;
using IdentityAccess.Application.Storage;
using IdentityAccess.Authorization;
using IdentityAccess.Domain;
using IdentityAccess.Infrastructure.Authentication;
using IdentityAccess.Infrastructure.PostgreSql;
using IdentityAccess.Infrastructure.PostgreSql.Directory;
using IdentityAccess.Rbac;
using IdentityAccess.Rbac.MultiplexedAdapter;
using IdentityAccess.Tests.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace IdentityAccess.Tests.PostgreSql
{
    /// <summary>
    /// Real prepared host composition on the staged scratch database.
    /// Human authentication context and OIDC validation remain explicit test fixtures.
    /// HTTP transport is exercised through TestServer; no network listener is opened.
    /// </summary>
    internal static class ServiceIdentityHostNativeScenario
    {
        internal static async Task<Guid> RunAsync(PostgreSqlConnectionFactory factory,
            ResolvedDatabaseRoute route, RegisteredApplicationSecurityModel catalog,
            ServiceClientInventorySnapshot inventory, ServiceClientPlacement placement,
            IAuthenticationClientRegistry humans, AdministrationRequestContext context,
            MultiplexedRbacAuthorizationAdapter adapter, Func<string> assertion,
            CancellationToken token)
        {
            var compatibility = adapter.ProbeCompatibility();
            Assert.True(compatibility.IsCompatible);
            var values = ServiceIdentityHostTestConfiguration.Values(catalog, placement,
                compatibility.CoreAssemblySha256!, compatibility.AbstractionsAssemblySha256!);
            var prefix = ServiceIdentityHostTestConfiguration.Prefix;
            values[prefix + "ExpectedInventorySha256"] = inventory.Sha256;
            for (var i = 0; i < inventory.Placements.Count; i++)
                ServiceIdentityHostTestConfiguration.AddPlacement(values, 0, i, inventory.Placements[i]);

            var builder = WebApplication.CreateBuilder(new WebApplicationOptions
                { EnvironmentName = "Testing", Args = [] });
            builder.Configuration.AddInMemoryCollection(values);
            builder.WebHost.UseTestServer();

            var services = builder.Services;
            var routes = new ServicePrincipalTestRouteResolver(route);
            var catalogs = new PostgreSqlApplicationSecurityCatalogStore(factory);
            services.AddSingleton<IDatabaseRouteResolver>(routes);
            services.AddSingleton<IIdentityDatabaseConnectionFactory>(factory);
            services.AddSingleton<IApplicationSecurityCatalogStore>(catalogs);
            services.AddSingleton(new OidcOptions { Issuer = inventory.Issuer });
            services.AddSingleton<IAuthenticationClientRegistry>(humans);
            services.AddSingleton<IOidcAccessTokenValidator, ServiceIdentityPreparationOidcValidatorFixture>();
            services.AddSingleton<IAdministrationRequestContextResolver>(
                new RbacAdministrationTestContextResolver(AdministrationAuthenticationResult.Authenticated(context)));
            services.AddSingleton(ServiceIdentityHostTestConfiguration.Options);
            services.AddSingleton<IRbacAuthorizationAdapter>(adapter);
            services.AddSingleton<RbacTrnCompiler>();
            services.AddSingleton(TimeProvider.System);
            services.AddSingleton<IIdentityScopeAuthorizationService>(new IdentityScopeAuthorizationService(
                routes, new PostgreSqlIdentityScopeAssignedCapabilityReader(factory), new RbacTrnCompiler(), adapter));

            builder.AddServiceIdentityPreparation();
            await using var app = builder.Build();
            var preparation = app.Services.GetRequiredService<ServiceIdentityHostPreparation>();
            Assert.Throws<InvalidOperationException>(() => preparation.Runtime);
            await app.PrepareServiceIdentityAsync(token);
            var runtime = preparation.Runtime;
            Assert.NotNull(runtime.FindAdministration(route.Request));
            Assert.Null(runtime.FindAdministration(new DatabaseRouteRequest(new ApplicationKey("other-worker"),
                route.Request.IdentityScopeId)));
            Assert.Same(humans, app.Services.GetRequiredService<IAuthenticationClientRegistry>());
            Assert.Same(adapter, app.Services.GetRequiredService<IRbacAuthorizationAdapter>());
            await Assert.ThrowsAsync<InvalidOperationException>(() => app.PrepareServiceIdentityAsync(token));

            // Failure to prepare one configured route must not expose a partially prepared runtime.
            var invalidValues = new Dictionary<string, string?>(values);
            var foreignCatalog = ServiceIdentityHostTestConfiguration.Catalog(Guid.NewGuid(),
                new ApplicationKey("foreign-preparation-worker"));
            ServiceIdentityHostTestConfiguration.AddRoute(invalidValues, 1, foreignCatalog);
            var invalid = new ServiceIdentityHostPreparation(app.Services,
                ServiceIdentityHostTestConfiguration.Section(invalidValues));
            await Assert.ThrowsAsync<InvalidOperationException>(() => invalid.PrepareAsync(token));
            Assert.Throws<InvalidOperationException>(() => invalid.Runtime);

            invalidValues = new Dictionary<string, string?>(values)
            {
                [prefix + "RbacCoreSha256"] = new string('0', 64)
            };
            var wrongEngine = new ServiceIdentityHostPreparation(app.Services,
                ServiceIdentityHostTestConfiguration.Section(invalidValues));
            await Assert.ThrowsAsync<InvalidOperationException>(() => wrongEngine.PrepareAsync(token));
            Assert.Throws<InvalidOperationException>(() => wrongEngine.Runtime);

            // The actual HTTPS request mapping uses the same prepared runtime and durable stores.
            ServiceTokenHttpEndpoints.Map(app, runtime, TimeProvider.System);
            ServiceIdentityAdministrationHttpEndpoints.Map(app, runtime);
            await app.StartAsync(token);
            using var http = app.GetTestClient();
            http.BaseAddress = new Uri("https://identity.example.test");

            FormUrlEncodedContent Form(string signed) => new(new Dictionary<string, string>
            {
                ["grant_type"] = "client_credentials",
                ["client_id"] = placement.ClientId,
                ["client_assertion_type"] = ServiceTokenHttpEndpoints.AssertionType,
                ["client_assertion"] = signed
            });

            var fresh = assertion();
            using var insecureRequest = new HttpRequestMessage(HttpMethod.Post,
                new Uri("http://identity.example.test" + ServiceTokenHttpEndpoints.TokenPath))
                { Content = Form(fresh) };
            using var insecure = await http.SendAsync(insecureRequest, token);
            Assert.Equal(HttpStatusCode.BadRequest, insecure.StatusCode);

            using var browserRequest = new HttpRequestMessage(HttpMethod.Post, ServiceTokenHttpEndpoints.TokenPath)
                { Content = Form(fresh) };
            browserRequest.Headers.Add("Origin", "https://browser.example.test");
            using var browser = await http.SendAsync(browserRequest, token);
            Assert.Equal(HttpStatusCode.BadRequest, browser.StatusCode);

            using var form = Form(fresh);
            using var issuance = await http.PostAsync(ServiceTokenHttpEndpoints.TokenPath, form, token);
            Assert.Equal(HttpStatusCode.OK, issuance.StatusCode);
            Assert.True(issuance.Headers.CacheControl?.NoStore);
            using var issued = JsonDocument.Parse(await issuance.Content.ReadAsStringAsync(token));
            var bearer = issued.RootElement.GetProperty("access_token").GetString();
            Assert.NotNull(bearer);
            var tokenId = issued.RootElement.GetProperty("token_id").GetGuid();
            Assert.NotEqual(Guid.Empty, tokenId);
            Assert.Equal("Bearer", issued.RootElement.GetProperty("token_type").GetString());
            Assert.InRange(issued.RootElement.GetProperty("expires_in").GetInt32(), 1, 300);
            Assert.False(issued.RootElement.TryGetProperty("refresh_token", out _));
            Assert.False(issued.RootElement.TryGetProperty("id_token", out _));

            using var replayForm = Form(fresh);
            using var replayResponse = await http.PostAsync(ServiceTokenHttpEndpoints.TokenPath, replayForm, token);
            Assert.Equal(HttpStatusCode.Unauthorized, replayResponse.StatusCode);

            using var sessionRequest = new HttpRequestMessage(HttpMethod.Get, ServiceTokenHttpEndpoints.SessionPath);
            sessionRequest.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
            using var sessionResponse = await http.SendAsync(sessionRequest, token);
            Assert.Equal(HttpStatusCode.OK, sessionResponse.StatusCode);
            using var session = JsonDocument.Parse(await sessionResponse.Content.ReadAsStringAsync(token));
            Assert.Equal(tokenId, session.RootElement.GetProperty("tokenId").GetGuid());
            Assert.Equal(placement.ClientId, session.RootElement.GetProperty("clientId").GetString());
            Assert.False(session.RootElement.TryGetProperty("access_token", out _));
            using var humanRequest = new HttpRequestMessage(HttpMethod.Get, ServiceTokenHttpEndpoints.SessionPath);
            humanRequest.Headers.Authorization = new AuthenticationHeaderValue("Bearer", "fixture.human.jwt");
            using var humanResponse = await http.SendAsync(humanRequest, token);
            Assert.Equal(HttpStatusCode.Unauthorized, humanResponse.StatusCode);

            var authenticated = await runtime.Authentication.TryAuthenticateAsync(bearer, token);
            Assert.NotNull(authenticated);
            Assert.Equal(placement.Principal, authenticated.Principal);
            Assert.Same(route, authenticated.Route);

            var tenant = new TenantReference(route.Request.IdentityScopeId, Guid.NewGuid());
            await new PostgreSqlTenantDirectoryStore(factory).CreateAsync(route, new Tenant(tenant, "Prepared tenant"), token);
            var denied = await runtime.Authorization.AuthorizeAsync(bearer, "read-asset", tenant, null, token);
            Assert.Equal(ServiceOperationAuthorizationDecision.Denied, denied.Decision);
            var policy = new ManagedPolicyReference(route.Request.IdentityScopeId, route.Request.Application, Guid.NewGuid());
            var version = new ManagedPolicyVersionReference(policy, 1);
            var policies = new PostgreSqlManagedPolicyStore(factory);
            var versions = new PostgreSqlManagedPolicyVersionStore(factory);
            var statements = new PostgreSqlManagedPolicyStatementStore(factory);
            await policies.CreateAsync(route, new ManagedPolicy(policy,
                new ManagedPolicyKey("fixture-" + policy.PolicyId.ToString("N")), "Prepared asset policy"), token);
            await versions.CreateAsync(route, new ManagedPolicyVersion(version, catalog.Reference), token);
            await statements.AddAsync(route, new ManagedPolicyStatement(Guid.NewGuid(), version, catalog.Reference,
                new CapabilityPattern("asset", "registry", "read")), token);
            Assert.NotNull(await versions.PublishAsync(route, version, token));
            var assignments = app.Services.GetRequiredService<IServicePolicyAssignmentStore>();
            var assignment = new ServicePolicyAssignment(Guid.NewGuid(), placement.Principal, tenant,
                route.Request.Application, version, catalog.Reference);
            Assert.Equal(1L, await assignments.CreateAsync(route, assignment, token));
            Assert.Equal(2L, await assignments.TransitionAsync(route, assignment, ServicePolicyAssignmentStatus.Pending,
                ServicePolicyAssignmentStatus.Active, 1, token));
            var allowed = await runtime.Authorization.AuthorizeAsync(bearer, "read-asset", tenant, null, token);
            Assert.Equal(ServiceOperationAuthorizationDecision.Allowed, allowed.Decision);
            var admission = Assert.IsType<ServiceOperationAdmission>(allowed.Admission);
            Assert.Equal(tokenId, admission.Actor.TokenId);
            Assert.NotEqual(Guid.Empty, admission.AuditEventId);
            Assert.Equal(AdministrationAccessDecision.Denied, (await runtime.FindAdministration(route.Request)!.Principals
                .GetAsync(Request(route), placement.Principal.ServicePrincipalId, token)).Access.Decision);
            var tokenMetadata = await runtime.FindAdministration(route.Request)!.Tokens
                .GetAsync(Request(route), placement.ClientId, tokenId, token);
            Assert.Equal(AdministrationAccessDecision.Allowed, tokenMetadata.Access.Decision);
            Assert.NotNull(tokenMetadata.Value);
            Assert.Equal(tokenId, tokenMetadata.Value.TokenId);

            var adminPath = "/api/v1/identity-scopes/" + route.Request.IdentityScopeId.ToString("D") +
                "/applications/" + route.Request.Application.Value + "/service-identity";
            var tokenPath = adminPath + "/clients/" + placement.ClientId + "/tokens/" + tokenId.ToString("D");
            using var serviceAdminRequest = new HttpRequestMessage(HttpMethod.Get, tokenPath);
            serviceAdminRequest.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
            using var serviceAdmin = await http.SendAsync(serviceAdminRequest, token);
            Assert.Equal(HttpStatusCode.Unauthorized, serviceAdmin.StatusCode);

            using var adminReadRequest = new HttpRequestMessage(HttpMethod.Get, tokenPath);
            adminReadRequest.Headers.Authorization = new AuthenticationHeaderValue("Bearer", "fixture-human");
            using var adminRead = await http.SendAsync(adminReadRequest, token);
            Assert.Equal(HttpStatusCode.OK, adminRead.StatusCode);
            using var metadata = JsonDocument.Parse(await adminRead.Content.ReadAsStringAsync(token));
            Assert.Equal(tokenId, metadata.RootElement.GetProperty("tokenId").GetGuid());
            Assert.False(metadata.RootElement.TryGetProperty("tokenSha256", out _));
            Assert.False(metadata.RootElement.TryGetProperty("accessToken", out _));

            using var deniedAdminRequest = new HttpRequestMessage(HttpMethod.Get, adminPath + "/principals");
            deniedAdminRequest.Headers.Authorization = new AuthenticationHeaderValue("Bearer", "fixture-human");
            using var deniedAdmin = await http.SendAsync(deniedAdminRequest, token);
            Assert.Equal(HttpStatusCode.Forbidden, deniedAdmin.StatusCode);

            using var revokeRequest = new HttpRequestMessage(HttpMethod.Post, tokenPath + "/revoke");
            revokeRequest.Headers.Authorization = new AuthenticationHeaderValue("Bearer", "fixture-human");
            using var revoked = await http.SendAsync(revokeRequest, token);
            Assert.Equal(HttpStatusCode.OK, revoked.StatusCode);
            using var revokedMetadata = JsonDocument.Parse(await revoked.Content.ReadAsStringAsync(token));
            Assert.Equal(tokenId, revokedMetadata.RootElement.GetProperty("tokenId").GetGuid());
            Assert.NotEqual(JsonValueKind.Null, revokedMetadata.RootElement.GetProperty("revokedAt").ValueKind);

            using var revokedSessionRequest = new HttpRequestMessage(HttpMethod.Get, ServiceTokenHttpEndpoints.SessionPath);
            revokedSessionRequest.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
            using var revokedSession = await http.SendAsync(revokedSessionRequest, token);
            Assert.Equal(HttpStatusCode.Unauthorized, revokedSession.StatusCode);

            // Read-only startup must not mutate migration history or mint administrative authority.
            await using var native = (NpgsqlConnection)await factory.OpenAsync(route, token);
            await using var evidence = new NpgsqlCommand("""
                SELECT count(*) FROM identity_access.service_authorization_events
                WHERE event_id = @event AND token_id = @token AND decision = 4;
                """, native);
            evidence.Parameters.AddWithValue("event", admission.AuditEventId);
            evidence.Parameters.AddWithValue("token", tokenId);
            Assert.Equal(1L, (long)(await evidence.ExecuteScalarAsync(token)
                ?? throw new InvalidOperationException("Missing prepared runtime audit evidence.")));

            await using var mutation = new NpgsqlCommand("""
                SELECT count(*) FROM identity_access.security_mutation_events
                WHERE table_name = 'service_access_tokens' AND operation = 'UPDATE'
                  AND record_key ->> 'token_id' = @token
                  AND actor_identity_scope_id = @scope AND actor_user_id = @user
                  AND actor_session_id = @session;
                """, native);
            mutation.Parameters.AddWithValue("token", tokenId.ToString("D"));
            mutation.Parameters.AddWithValue("scope", context.Subject.IdentityScopeId);
            mutation.Parameters.AddWithValue("user", context.Subject.UserId);
            mutation.Parameters.AddWithValue("session", context.SessionId);
            Assert.Equal(1L, (long)(await mutation.ExecuteScalarAsync(token)
                ?? throw new InvalidOperationException("Missing HTTP revocation audit evidence.")));
            await app.StopAsync(token);
            return tokenId;
        }

        private static DefaultHttpContext Request(ResolvedDatabaseRoute route)
        {
            var http = new DefaultHttpContext();
            http.Request.RouteValues["identityScopeId"] = route.Request.IdentityScopeId.ToString("D");
            http.Request.RouteValues["applicationKey"] = route.Request.Application.Value;
            return http;
        }
    }
}
#endif
