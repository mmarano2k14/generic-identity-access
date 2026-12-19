#if SERVICE_IDENTITY_NATIVE_QUALIFICATION && SERVICE_OPERATION_MANDATE_NATIVE_QUALIFICATION
using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using IdentityAccess.Api.Features;
using IdentityAccess.Api.Security;
using IdentityAccess.Application.Administration;
using IdentityAccess.Application.Authentication;
using IdentityAccess.Application.Authorization;
using IdentityAccess.Application.Routing;
using IdentityAccess.Application.Security;
using IdentityAccess.Authorization;
using IdentityAccess.Domain;
using IdentityAccess.Infrastructure.Authentication;
using IdentityAccess.Infrastructure.PostgreSql;
using IdentityAccess.Infrastructure.PostgreSql.Authentication;
using IdentityAccess.Infrastructure.PostgreSql.Directory;
using IdentityAccess.Infrastructure.PostgreSql.Security;
using IdentityAccess.Rbac;
using IdentityAccess.Rbac.MultiplexedAdapter;
using IdentityAccess.Tests.Authentication;
using IdentityAccess.Tests.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;

namespace IdentityAccess.Tests.PostgreSql
{
    internal sealed class MandateAdministrationScenario(PostgreSqlConnectionFactory factory, ResolvedDatabaseRoute route,
        RegisteredApplicationSecurityModel catalog, MultiplexedRbacAuthorizationAdapter adapter, ServiceMandatePlan plan)
    {
        private const string Client = "fixture-reviewer";
        private const string Redirect = "https://fixture.example.test/callback";
        private readonly string password = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        private readonly Guid reviewer = Guid.NewGuid();
        private readonly Guid administrator = Guid.NewGuid();
        private readonly AspNetCorePasswordHashingService hashing = new();
        private ILocalAuthenticationService? authentication;

        internal async Task SeedAsync(CancellationToken ct)
        {
            foreach (var user in new[] { reviewer, administrator })
            {
                var subject = new SubjectReference(route.Request.IdentityScopeId, user);
                var login = user == reviewer ? "reader" : "approver";
                await new PostgreSqlUserDirectoryStore(factory).CreateAsync(route, new User(subject, login), ct);
                await new PostgreSqlPasswordCredentialStore(factory).CreateAsync(route,
                    new PasswordCredential(subject, new LoginIdentifier(login), hashing.Hash(subject, password + login)), ct);
                await using var db = (NpgsqlConnection)await factory.OpenAsync(route, ct);
                await using var seed = new NpgsqlCommand("""
                    INSERT INTO identity_access.identity_scope_administration_groups
                        (identity_scope_id, application_key, group_id, display_name, status)
                    VALUES (@scope, @app, @group, @name, 1);
                    INSERT INTO identity_access.identity_scope_administration_group_memberships
                        (identity_scope_id, application_key, group_id, user_id)
                    VALUES (@scope, @app, @group, @user);
                    INSERT INTO identity_access.identity_scope_administration_policies
                        (identity_scope_id, application_key, policy_id, display_name, status)
                    VALUES (@scope, @app, @policy, @name, 1);
                    INSERT INTO identity_access.identity_scope_administration_policy_statements
                        (identity_scope_id, application_key, policy_id, statement_id, model_version,
                         capability_resource, capability_feature, capability_action)
                    SELECT @scope, @app, @policy, gen_random_uuid(), 1, 'identity-access','service-operation-mandate', action
                    FROM unnest(@actions::text[]) AS grant_action(action);
                    INSERT INTO identity_access.identity_scope_administration_group_policy_bindings
                        (identity_scope_id, application_key, group_id, policy_id)
                    VALUES (@scope, @app, @group, @policy);
                    """, db);
                seed.Parameters.AddWithValue("scope", subject.IdentityScopeId);
                seed.Parameters.AddWithValue("app", route.Request.Application.Value);
                seed.Parameters.AddWithValue("group", Guid.NewGuid());
                seed.Parameters.AddWithValue("user", user);
                seed.Parameters.AddWithValue("name", login);
                seed.Parameters.AddWithValue("policy", Guid.NewGuid());
                seed.Parameters.AddWithValue("actions", user == reviewer ? new[] { "read" } : new[] { "read", "write" });
                await seed.ExecuteNonQueryAsync(ct);
            }
        }

        internal ServiceIdentityAdministration Prepare(ServiceOperationMandateRegistry registry,
            IReadOnlyList<ServiceOperationMandate> direct, ServiceClientPlacement primary, ServiceClientPlacement sibling)
        {
            var clients = new ConfiguredAuthenticationClientRegistry([new AuthenticationClientRegistration(
                Client, route.Request.Application, "local-session", [Redirect])]);
            var inventory = ServiceClientInventorySnapshot.Create(ServiceOperationNativeScenario.Issuer, 1, [primary, sibling]);
            var placements = inventory.CreatePinnedRegistry(ServiceOperationNativeScenario.Issuer, 1, inventory.Sha256, clients);
            authentication = new LocalAuthenticationService(clients, new FixedDirectoryLocator(route),
                new PostgreSqlPasswordCredentialStore(factory), new PostgreSqlAuthenticationSessionStore(factory),
                hashing, new CryptographicSessionTokenService(), new AuthenticationOptions(), TimeProvider.System,
                new PostgreSqlSecurityAuditWriter(factory, NullLogger<PostgreSqlSecurityAuditWriter>.Instance));
            var routes = new ServicePrincipalTestRouteResolver(route);
            var guard = new ServicePrincipalAdministrationGuard(
                new LocalSessionAdministrationRequestContextResolver(new OptionalFeature<ILocalAuthenticationService>(authentication)),
                new IdentityScopeAuthorizationService(routes, new PostgreSqlIdentityScopeAssignedCapabilityReader(factory),
                    new RbacTrnCompiler(), adapter), routes, new PostgreSqlApplicationSecurityCatalogStore(factory),
                new AdministrationAuthorizationOptions("fixture", "services"), catalog.Reference, catalog.ManifestSha256, TimeProvider.System);
            var principals = new PostgreSqlServicePrincipalDirectoryStore(factory);
            var keys = new RsaServiceClientPublicKeyValidator();
            return new ServiceIdentityAdministration(route.Request,
                new ServicePrincipalAdministrationOperations(guard, principals),
                new ServiceClientAdministrationOperations(guard, placements, principals,
                    new PostgreSqlServiceClientDirectoryStore(factory, keys), keys),
                new ServicePolicyAssignmentAdministrationOperations(guard, new PostgreSqlServicePolicyAssignmentStore(factory)),
                new ServiceAccessTokenAdministrationOperations(guard, placements, new PostgreSqlServiceAccessTokenAdministrationStore(factory)),
                new ServiceOperationMandateAdministrationOperations(guard, registry,
                    new PostgreSqlServiceOperationMandateAdministrationStore(factory), direct));
        }

        internal void Map(WebApplication app, ServiceIdentityHostRuntime runtime)
        {
            var service = authentication ?? throw new InvalidOperationException("Missing local authentication.");
            app.Use(async (context, next) =>
            {
                using var activity = new Activity("mandate-review-request").Start();
                activity.SetTag(SecurityAuditActivityTagNames.CorrelationId, Guid.NewGuid().ToString("D"));
                await next(context);
            });
            app.MapPost("/fixture/login", async (HttpContext http, CancellationToken ct) =>
            {
                var body = await http.Request.ReadFromJsonAsync<JsonElement>(ct);
                var result = await service.LoginAsync(Client, body.GetProperty("login").GetString()!,
                    body.GetProperty("password").GetString()!, Redirect, ct);
                return result.Decision == PasswordLoginDecision.Succeeded
                    ? Results.Json(new { result.UserId, result.SessionId, result.SessionToken }) : Results.Unauthorized();
            });
            app.MapPost("/fixture/logout", async (HttpContext http, CancellationToken ct) =>
            {
                var body = await http.Request.ReadFromJsonAsync<JsonElement>(ct);
                var result = await service.LogoutAsync(Client, body.GetProperty("sessionId").GetGuid(),
                    body.GetProperty("sessionToken").GetString()!, null, ct);
                return result.Revoked ? Results.Ok() : Results.Unauthorized();
            });
            ServiceIdentityAdministrationHttpEndpoints.MapMandateReviews(app, runtime, [plan]);
        }

        internal async Task VerifyAsync(HttpClient http, Guid resource, Func<bool, Task> verifyAccess, CancellationToken ct)
        {
            var path = $"/api/v1/identity-scopes/{route.Request.IdentityScopeId:D}/applications/{route.Request.Application.Value}/service-identity/mandate-plans/{plan.Id:D}";
            async Task<(Guid Id, string Token)> LoginAsync(string login, Guid expected)
            {
                using var response = await http.PostAsJsonAsync("/fixture/login", new { login, password = password + login }, ct);
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                var body = await response.Content.ReadFromJsonAsync<JsonElement>(ct);
                Assert.Equal(expected, body.GetProperty("userId").GetGuid());
                var token = body.GetProperty("sessionToken").GetString();
                Assert.False(string.IsNullOrWhiteSpace(token));
                return (body.GetProperty("sessionId").GetGuid(), token!);
            }
            async Task<string?> ReviewAsync((Guid Id, string Token) session, string? digest, HttpStatusCode expected)
            {
                using var request = new HttpRequestMessage(HttpMethod.Post, path + (digest is null ? "/preview" : "/approve"));
                request.Headers.Authorization = new AuthenticationHeaderValue("IdentitySession", session.Token);
                request.Headers.Add("X-Identity-Access-Client", Client);
                request.Headers.Add("X-Identity-Access-Session", session.Id.ToString("D"));
                if (digest is not null)
                    request.Content = new StringContent(JsonSerializer.Serialize(new { expectedDigest = digest }),
                        System.Text.Encoding.UTF8, "application/json");
                using var response = await http.SendAsync(request, ct);
                Assert.Equal(expected, response.StatusCode);
                if (expected != HttpStatusCode.OK) return null;
                var result = await response.Content.ReadFromJsonAsync<JsonElement>(ct);
                Assert.Equal(digest is not null, result.GetProperty("approved").GetBoolean());
                Assert.Equal("NOT_GRANTED", result.GetProperty("executionAuthority").GetString());
                var review = result.GetProperty("review");
                Assert.Equal(plan.Id, review.GetProperty("planId").GetGuid());
                Assert.Equal("service", review.GetProperty("stream").GetString());
                Assert.Equal("exclude", review.GetProperty("action").GetString());
                Assert.Equal(6, review.GetProperty("removed").GetInt32());
                var impacts = review.GetProperty("impacts").EnumerateArray().ToArray();
                Assert.All(impacts, impact => Assert.Equal(resource, impact.GetProperty("resource").GetGuid()));
                var value = review.GetProperty("digest").GetString();
                Assert.Matches("^[A-F0-9]{64}$", value ?? string.Empty);
                return value;
            }
            var reader = await LoginAsync("reader", reviewer);
            var writer = await LoginAsync("approver", administrator);
            Assert.NotEqual(reader.Id, writer.Id);
            var preview = await ReviewAsync(reader, null, HttpStatusCode.OK);
            Assert.NotNull(preview);
            await ReviewAsync(reader, preview, HttpStatusCode.Forbidden);
            Assert.Equal(preview, await ReviewAsync(writer, null, HttpStatusCode.OK));
            var wrong = (preview[0] == '0' ? "1" : "0") + preview[1..];
            await ReviewAsync(writer, wrong, HttpStatusCode.Conflict);
            await verifyAccess(true);
            Assert.Equal(preview, await ReviewAsync(writer, preview, HttpStatusCode.OK));
            await ReviewAsync(writer, preview, HttpStatusCode.Conflict);
            await verifyAccess(false);
            using var logout = await http.PostAsJsonAsync("/fixture/logout",
                new { sessionId = writer.Id, sessionToken = writer.Token }, ct);
            Assert.Equal(HttpStatusCode.OK, logout.StatusCode);
            await ReviewAsync(writer, null, HttpStatusCode.Unauthorized);
            await ReviewAsync(writer, preview, HttpStatusCode.Unauthorized);
            await using var db = (NpgsqlConnection)await factory.OpenAsync(route, ct);
            await using var audit = new NpgsqlCommand("""
                SELECT count(*) FROM identity_access.service_governance_events g
                JOIN identity_access.security_mutation_events a ON a.record_key->>'event_id'=g.event_id::text
                WHERE g.resource_scope_id=@resource AND g.stream_kind='service' AND g.action='exclude'
                  AND g.revision=1 AND a.table_name='service_governance_events' AND a.operation='INSERT'
                  AND a.actor_identity_scope_id=g.identity_scope_id AND a.actor_application_key=g.application_key
                  AND a.actor_session_id=@session AND a.actor_user_id=@actor AND a.actor_client_id=@client
                  AND a.authentication_context_key='local-session'
                """, db);
            audit.Parameters.AddWithValue("resource", resource);
            audit.Parameters.AddWithValue("session", writer.Id);
            audit.Parameters.AddWithValue("actor", administrator);
            audit.Parameters.AddWithValue("client", Client);
            Assert.Equal(1L, (long)(await audit.ExecuteScalarAsync(ct))!);
        }
    }
}
#endif
