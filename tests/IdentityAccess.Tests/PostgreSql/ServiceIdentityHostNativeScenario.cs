#if SERVICE_IDENTITY_NATIVE_QUALIFICATION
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
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace IdentityAccess.Tests.PostgreSql
{
    /// <summary>
    /// Real prepared host composition on the staged scratch database.
    /// Human authentication context and OIDC validation remain explicit test fixtures.
    /// No HTTP endpoint is started or mapped.
    /// </summary>
    internal static class ServiceIdentityHostNativeScenario
    {
        internal static async Task RunAsync(PostgreSqlConnectionFactory factory,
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

            // A fresh assertion traverses the newly prepared runtime and its actual stores.
            var issued = await runtime.Authentication.TryIssueAsync(placement.ClientId, assertion(), token);
            Assert.NotNull(issued);
            var authenticated = await runtime.Authentication.TryAuthenticateAsync(issued.RevealBearer(), token);
            Assert.NotNull(authenticated);
            Assert.Equal(placement.Principal, authenticated.Principal);
            Assert.Same(route, authenticated.Route);

            var tenant = new TenantReference(route.Request.IdentityScopeId, Guid.NewGuid());
            await new PostgreSqlTenantDirectoryStore(factory).CreateAsync(route, new Tenant(tenant, "Prepared tenant"), token);
            var denied = await runtime.Authorization.AuthorizeAsync(issued.RevealBearer(), "read-asset", tenant, null, token);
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
            var allowed = await runtime.Authorization.AuthorizeAsync(issued.RevealBearer(), "read-asset", tenant, null, token);
            Assert.Equal(ServiceOperationAuthorizationDecision.Allowed, allowed.Decision);
            var admission = Assert.IsType<ServiceOperationAdmission>(allowed.Admission);
            Assert.Equal(issued.TokenId, admission.Actor.TokenId);
            Assert.NotEqual(Guid.Empty, admission.AuditEventId);
            Assert.Equal(AdministrationAccessDecision.Denied, (await runtime.FindAdministration(route.Request)!.Principals
                .GetAsync(Request(route), placement.Principal.ServicePrincipalId, token)).Access.Decision);
            var tokenMetadata = await runtime.FindAdministration(route.Request)!.Tokens
                .GetAsync(Request(route), placement.ClientId, issued.TokenId, token);
            Assert.Equal(AdministrationAccessDecision.Allowed, tokenMetadata.Access.Decision);
            Assert.NotNull(tokenMetadata.Value);
            Assert.Equal(issued.TokenId, tokenMetadata.Value.TokenId);

            // Read-only startup must not mutate migration history or mint administrative authority.
            await using var native = (NpgsqlConnection)await factory.OpenAsync(route, token);
            await using var evidence = new NpgsqlCommand("""
                SELECT count(*) FROM identity_access.service_authorization_events
                WHERE event_id = @event AND token_id = @token AND decision = 4;
                """, native);
            evidence.Parameters.AddWithValue("event", admission.AuditEventId);
            evidence.Parameters.AddWithValue("token", issued.TokenId);
            Assert.Equal(1L, (long)(await evidence.ExecuteScalarAsync(token)
                ?? throw new InvalidOperationException("Missing prepared runtime audit evidence.")));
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
