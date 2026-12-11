using IdentityAccess.Api.Security;
using IdentityAccess.Application.Administration;
using IdentityAccess.Application.Authentication;
using IdentityAccess.Application.Routing;
using IdentityAccess.Application.Storage;
using IdentityAccess.Domain;
using IdentityAccess.Infrastructure.Authentication;
using IdentityAccess.Tests.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace IdentityAccess.Tests.Authorization
{
    public sealed class ServiceIdentityHostPreparationTests
    {
        private static readonly Guid Scope = Guid.NewGuid();
        private static readonly ApplicationKey App = new("prepared-worker");
        private static readonly ServiceClientPlacement Placement = new(Guid.NewGuid(),
            new ServicePrincipalReference(Scope, Guid.NewGuid()), App);
        private static readonly OidcOptions Oidc = new() { Issuer = ServiceIdentityHostTestConfiguration.Issuer };
        private const string Prefix = ServiceIdentityHostTestConfiguration.Prefix;
        private static readonly string CorePin = new('A', 64);
        private static readonly string AbstractionsPin = new('B', 64);

        [Theory]
        [InlineData("absent")]
        [InlineData("false")]
        public void Disabled_host_does_not_register_service_stores_or_preparation(string variant)
        {
            var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Testing", Args = [] });
            builder.Configuration.AddInMemoryCollection(variant == "false" ?
                new Dictionary<string, string?> { [Prefix + "Enabled"] = "false" } :
                new Dictionary<string, string?>());
            builder.AddServiceIdentityPreparation();
            Assert.DoesNotContain(builder.Services, d => d.ServiceType == typeof(ServiceIdentityHostPreparation));
            Assert.DoesNotContain(builder.Services, d => d.ServiceType == typeof(IServiceAccessTokenStore));
            Assert.DoesNotContain(builder.Services, d => d.ServiceType == typeof(IServiceIdentitySchemaReadinessProbe));
        }

        [Theory]
        [InlineData("Testing")]
        [InlineData("Production")]
        public void Enabled_preparation_requires_trusted_dependencies_and_supported_environment(string environment)
        {
            var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = environment, Args = [] });
            builder.Configuration.AddInMemoryCollection(Values());
            Assert.Throws<InvalidOperationException>(() => builder.AddServiceIdentityPreparation());
            Assert.DoesNotContain(builder.Services, d => d.ServiceType == typeof(ServiceIdentityHostPreparation));
        }

        [Fact]
        public void Valid_configuration_has_exact_pins_and_distinct_service_profile()
        {
            var values = Values();
            var configuration = Load(values);
            Assert.Equal(1L, configuration.ExpectedInventoryRevision);
            Assert.Equal(values[Prefix + "ExpectedInventorySha256"], configuration.ExpectedInventorySha256);
            Assert.Equal(CorePin, configuration.CoreSha256);
            Assert.Equal(AbstractionsPin, configuration.AbstractionsSha256);
            Assert.Equal(ServiceAccessTokenProfile.DefaultAudience, configuration.Profile.Audience);
            Assert.NotEqual(Oidc.AccessTokenAudience, configuration.Profile.Audience);
            Assert.Equal(300, configuration.Profile.LifetimeSeconds);
            Assert.Equal(Placement, Assert.Single(configuration.Inventory.Placements));
            var route = Assert.Single(configuration.Routes);
            Assert.Equal(new DatabaseRouteRequest(App, Scope), route.Request);
            var operation = Assert.Single(route.Operations);
            Assert.Equal("read-asset", operation.OperationKey);
            Assert.Equal(new CapabilityKey("asset", "registry", "read"), operation.Capability);
            Assert.False(operation.RequiresResource);
        }

        [Fact]
        public void Route_specific_rbac_is_pinned_without_changing_global_administration_coordinates()
        {
            var catalog = ServiceIdentityHostTestConfiguration.Catalog(Scope, App,
                project: "consumer-project", rbacNamespace: "consumer-namespace");
            var values = Values();
            ServiceIdentityHostTestConfiguration.AddRoute(values, 0, catalog);
            values[Prefix + "Routes:0:RbacProject"] = "consumer-project";
            values[Prefix + "Routes:0:RbacNamespace"] = "consumer-namespace";
            var route = Assert.Single(Load(values).Routes);
            Assert.NotNull(route.RouteAuthorization);
            Assert.Equal("consumer-project", route.RouteAuthorization.RbacProject);
            Assert.Equal("consumer-namespace", route.RouteAuthorization.RbacNamespace);
            var operation = Assert.Single(route.Operations);
            Assert.Equal("consumer-project", operation.RbacProject);
            Assert.Equal("consumer-namespace", operation.RbacNamespace);
            var fingerprint = new ApplicationSecurityManifestFingerprint();
            ServiceIdentityHostPreparation.ValidateCatalog(route, catalog,
                ServiceIdentityHostTestConfiguration.Options, fingerprint);
            // The independently pinned catalog must match both explicit coordinates.
            values[Prefix + "Routes:0:RbacNamespace"] = "different-namespace";
            Assert.Throws<InvalidOperationException>(() =>
                ServiceIdentityHostPreparation.ValidateCatalog(Assert.Single(Load(values).Routes),
                    catalog, ServiceIdentityHostTestConfiguration.Options, fingerprint));
        }

        [Fact]
        public void Separate_service_administration_catalog_preserves_the_existing_business_model()
        {
            var fingerprint = new ApplicationSecurityManifestFingerprint();
            var businessManifest = new ApplicationSecurityManifest(1, App, 1, "fixture", ["services"],
                [new ApplicationSecurityManifestCapability(new CapabilityKey("asset", "registry", "read"), "Read assets")]);
            var business = new RegisteredApplicationSecurityModel(Scope, businessManifest, fingerprint.Compute(businessManifest));
            var adminManifest = new ApplicationSecurityManifest(1, App, 2, "fixture", ["services"],
                Catalog().Manifest.Capabilities);
            var admin = new RegisteredApplicationSecurityModel(Scope, adminManifest, fingerprint.Compute(adminManifest));
            var values = Values();
            ServiceIdentityHostTestConfiguration.AddRoute(values, 0, business);
            values[Prefix + "Routes:0:AdministrationModelVersion"] = "2";
            values[Prefix + "Routes:0:AdministrationManifestSha256"] = admin.ManifestSha256;
            var route = Assert.Single(Load(values).Routes);
            Assert.Equal(business.Reference, route.Model);
            Assert.Equal(admin.Reference, route.AdministrationModelPin);
            Assert.Equal(business.Reference, Assert.Single(route.Operations).Model);
            ServiceIdentityHostPreparation.ValidateCatalog(route, business, ServiceIdentityHostTestConfiguration.Options, fingerprint);
            ServiceIdentityHostPreparation.ValidateAdministrationCatalog(route, admin, ServiceIdentityHostTestConfiguration.Options, fingerprint);
            Assert.Throws<InvalidOperationException>(() => ServiceIdentityHostPreparation.ValidateAdministrationCatalog(route,
                business, ServiceIdentityHostTestConfiguration.Options, fingerprint));
            var wrongPin = new RegisteredApplicationSecurityModel(Scope, adminManifest, new string('c', 64));
            Assert.Throws<InvalidOperationException>(() => ServiceIdentityHostPreparation.ValidateAdministrationCatalog(route,
                wrongPin, ServiceIdentityHostTestConfiguration.Options, fingerprint));
        }

        [Fact]
        public void Complete_append_only_inventory_history_is_supported()
        {
            var values = Values();
            var old = ServiceClientInventorySnapshot.Create(Oidc.CanonicalIssuer, 1, [Placement]);
            var next = new ServiceClientPlacement(Guid.NewGuid(), Placement.Principal, App);
            var inventory = ServiceClientInventorySnapshot.Create(Oidc.CanonicalIssuer, 2, [Placement, next], old);
            values[Prefix + "ExpectedInventoryRevision"] = "2";
            values[Prefix + "ExpectedInventorySha256"] = inventory.Sha256;
            values[Prefix + "InventoryHistory:1:Revision"] = "2";
            ServiceIdentityHostTestConfiguration.AddPlacement(values, 1, 0, Placement);
            ServiceIdentityHostTestConfiguration.AddPlacement(values, 1, 1, next);
            Assert.Equal(2, Load(values).Inventory.Placements.Count);
        }

        [Theory]
        [InlineData("disabled-with-options")]
        [InlineData("bad-enabled")]
        [InlineData("unknown-field")]
        [InlineData("missing-pin")]
        [InlineData("wrong-pin")]
        [InlineData("wrong-revision")]
        [InlineData("wrong-core-pin-case")]
        [InlineData("wrong-abstractions-pin-case")]
        [InlineData("bad-lifetime")]
        [InlineData("unreserved-route")]
        [InlineData("duplicate-placement")]
        [InlineData("duplicate-route")]
        [InlineData("noncontiguous-route")]
        [InlineData("removed-placement")]
        [InlineData("duplicate-operation")]
        [InlineData("unknown-operation-field")]
        [InlineData("bad-resource-requirement")]
        [InlineData("route-project-only")]
        [InlineData("route-namespace-only")]
        [InlineData("admin-model-only")]
        [InlineData("admin-fingerprint-only")]
        [InlineData("same-admin-model")]
        public void Invalid_or_ambiguous_configuration_is_refused(string variant)
        {
            var values = Values();
            switch (variant)
            {
                case "disabled-with-options": values[Prefix + "Enabled"] = "false"; break;
                case "bad-enabled": values[Prefix + "Enabled"] = "yes"; break;
                case "unknown-field": values[Prefix + "ConnectionString"] = "not-used"; break;
                case "missing-pin": values.Remove(Prefix + "ExpectedInventorySha256"); break;
                case "wrong-pin": values[Prefix + "ExpectedInventorySha256"] = new string('a', 64); break;
                case "wrong-revision": values[Prefix + "ExpectedInventoryRevision"] = "2"; break;
                case "wrong-core-pin-case": values[Prefix + "RbacCoreSha256"] = new string('a', 64); break;
                case "wrong-abstractions-pin-case": values[Prefix + "RbacAbstractionsSha256"] = new string('b', 64); break;
                case "bad-lifetime": values[Prefix + "TokenLifetimeSeconds"] = "0"; break;
                case "unreserved-route": values[Prefix + "Routes:0:IdentityScopeId"] = Guid.NewGuid().ToString("D"); break;
                case "duplicate-placement": ServiceIdentityHostTestConfiguration.AddPlacement(values, 0, 1, Placement); break;
                case "duplicate-route": ServiceIdentityHostTestConfiguration.AddRoute(values, 1, Catalog()); break;
                case "noncontiguous-route": ServiceIdentityHostTestConfiguration.AddRoute(values, 2, Catalog()); break;
                case "removed-placement":
                    values[Prefix + "InventoryHistory:1:Revision"] = "2"; break;
                case "duplicate-operation":
                    foreach (var pair in values.Where(p => p.Key.Contains(":Operations:0:", StringComparison.Ordinal)).ToArray())
                        values[pair.Key.Replace(":Operations:0:", ":Operations:1:", StringComparison.Ordinal)] = pair.Value;
                    break;
                case "unknown-operation-field": values[Prefix + "Routes:0:Operations:0:Scope"] = "caller"; break;
                case "bad-resource-requirement": values[Prefix + "Routes:0:Operations:0:RequiresResource"] = "maybe"; break;
                case "route-project-only": values[Prefix + "Routes:0:RbacProject"] = "other-project"; break;
                case "route-namespace-only": values[Prefix + "Routes:0:RbacNamespace"] = "other-namespace"; break;
                case "admin-model-only": values[Prefix + "Routes:0:AdministrationModelVersion"] = "2"; break;
                case "admin-fingerprint-only": values[Prefix + "Routes:0:AdministrationManifestSha256"] = new string('c', 64); break;
                case "same-admin-model":
                    values[Prefix + "Routes:0:AdministrationModelVersion"] = "1";
                    values[Prefix + "Routes:0:AdministrationManifestSha256"] = new string('c', 64);
                    break;
            }

            Assert.Throws<InvalidOperationException>(() => Load(values));
        }

        [Theory]
        [InlineData("human-admin")]
        [InlineData("wildcard")]
        [InlineData("human-audience")]
        public void Service_profile_cannot_admit_human_administration_or_wildcard_operations(string variant)
        {
            var values = Values();
            var oidc = Oidc;
            if (variant == "human-admin")
                values[Prefix + "Routes:0:Operations:0:Resource"] = "identity-access";
            if (variant == "wildcard")
                values[Prefix + "Routes:0:Operations:0:Action"] = "*";
            if (variant == "human-audience")
                oidc = new OidcOptions { Issuer = Oidc.Issuer, AccessTokenAudience = ServiceAccessTokenProfile.DefaultAudience };
            Assert.ThrowsAny<ArgumentException>(() => Load(values, oidc));
        }

        [Fact]
        public void Human_client_collision_is_refused()
        {
            Assert.Throws<InvalidOperationException>(() => ServiceIdentityHostConfiguration.Load(
                ServiceIdentityHostTestConfiguration.Section(Values()), Oidc,
                Humans(Placement.ClientId), ServiceIdentityHostTestConfiguration.Options));
        }

        [Fact]
        public async Task Runtime_is_not_published_before_successful_preparation()
        {
            using var provider = new ServiceCollection().BuildServiceProvider();
            var preparation = new ServiceIdentityHostPreparation(provider,
                ServiceIdentityHostTestConfiguration.Section(Values()));
            Assert.Throws<InvalidOperationException>(() => preparation.Runtime);
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                preparation.PrepareAsync(TestContext.Current.CancellationToken));
            Assert.Throws<InvalidOperationException>(() => preparation.Runtime);
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                preparation.PrepareAsync(TestContext.Current.CancellationToken));
        }

        [Fact]
        public void Exact_catalog_and_operation_are_accepted()
        {
            var configuration = Load(Values());
            ServiceIdentityHostPreparation.ValidateCatalog(Assert.Single(configuration.Routes), Catalog(),
                ServiceIdentityHostTestConfiguration.Options, new ApplicationSecurityManifestFingerprint());
        }

        [Theory]
        [InlineData("missing")]
        [InlineData("foreign-model")]
        [InlineData("stored-pin")]
        [InlineData("computed-pin")]
        [InlineData("missing-admin")]
        [InlineData("foreign-project")]
        [InlineData("foreign-namespace")]
        [InlineData("undeclared-operation")]
        public void Invalid_catalog_cannot_prepare_a_route(string variant)
        {
            var catalog = Catalog();
            var definition = Assert.Single(Load(Values()).Routes);
            RegisteredApplicationSecurityModel? observed = variant switch
            {
                "missing" => null,
                "foreign-model" => ServiceIdentityHostTestConfiguration.Catalog(Guid.NewGuid(), App),
                "stored-pin" => new RegisteredApplicationSecurityModel(Scope, catalog.Manifest, new string('a', 64)),
                "computed-pin" => new RegisteredApplicationSecurityModel(Scope,
                    ServiceIdentityHostTestConfiguration.Manifest(App, omittedFeature: "service-client"), catalog.ManifestSha256),
                "missing-admin" => ServiceIdentityHostTestConfiguration.Catalog(Scope, App, omittedFeature: "service-client"),
                "foreign-project" => ServiceIdentityHostTestConfiguration.Catalog(Scope, App, project: "other-project"),
                "foreign-namespace" => ServiceIdentityHostTestConfiguration.Catalog(Scope, App, rbacNamespace: "other-namespace"),
                _ => catalog
            };
            if (variant is "missing-admin" or "foreign-project" or "foreign-namespace")
                definition = new ServiceIdentityRouteDefinition(observed!.Reference, observed.ManifestSha256, []);
            if (variant == "undeclared-operation")
                definition = new ServiceIdentityRouteDefinition(catalog.Reference, catalog.ManifestSha256,
                    [new ServiceOperationDefinition("write-asset", catalog.Reference, catalog.ManifestSha256,
                        "fixture", "services", new CapabilityKey("asset", "registry", "write"), false)]);

            Assert.Throws<InvalidOperationException>(() => ServiceIdentityHostPreparation.ValidateCatalog(definition,
                observed, ServiceIdentityHostTestConfiguration.Options, new ApplicationSecurityManifestFingerprint()));
        }

        [Fact]
        public async Task Pinned_route_returns_the_original_verified_snapshot()
        {
            using var fixture = new ServiceAuthenticationTestFixture();
            var pinned = new ServiceIdentityPinnedRouteResolver(fixture, [fixture.Route]);
            var original = fixture.Route;
            fixture.ResolvedRoute = new ResolvedDatabaseRoute(original.Request, original.DestinationKey,
                original.ConnectionSecretReference, original.ConfigurationRevision, original.RouteVersion);
            Assert.Same(original, await pinned.ResolveAsync(original.Request, TestContext.Current.CancellationToken));
        }

        [Theory]
        [InlineData("unknown")]
        [InlineData("scope")]
        [InlineData("application")]
        [InlineData("destination")]
        [InlineData("secret")]
        [InlineData("revision")]
        [InlineData("version")]
        public async Task Route_drift_is_refused_without_switching_database(string variant)
        {
            using var fixture = new ServiceAuthenticationTestFixture();
            var original = fixture.Route;
            var pinned = new ServiceIdentityPinnedRouteResolver(fixture, [original]);
            var otherRequest = variant switch
            {
                "scope" => new DatabaseRouteRequest(original.Request.Application, Guid.NewGuid()),
                "application" => new DatabaseRouteRequest(new ApplicationKey("other-worker"), original.Request.IdentityScopeId),
                _ => original.Request
            };
            fixture.ResolvedRoute = new ResolvedDatabaseRoute(otherRequest,
                variant == "destination" ? "other-database" : original.DestinationKey,
                variant == "secret" ? new ConnectionSecretReference("env:OTHER_DATABASE") : original.ConnectionSecretReference,
                variant == "revision" ? original.ConfigurationRevision + 1 : original.ConfigurationRevision,
                variant == "version" ? original.RouteVersion + 1 : original.RouteVersion);
            var requested = variant == "unknown" ? new DatabaseRouteRequest(new ApplicationKey("unknown-worker"),
                original.Request.IdentityScopeId) : original.Request;
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                pinned.ResolveAsync(requested, TestContext.Current.CancellationToken).AsTask());
            Assert.Equal(variant == "unknown" ? 0 : 1, fixture.RouteCalls);
        }

        [Fact]
        public async Task Cancelled_route_lookup_does_not_resolve()
        {
            using var fixture = new ServiceAuthenticationTestFixture();
            using var cancelled = new CancellationTokenSource();
            cancelled.Cancel();
            var pinned = new ServiceIdentityPinnedRouteResolver(fixture, [fixture.Route]);
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                pinned.ResolveAsync(fixture.Route.Request, cancelled.Token).AsTask());
            Assert.Equal(0, fixture.RouteCalls);
        }

        private static RegisteredApplicationSecurityModel Catalog() =>
            ServiceIdentityHostTestConfiguration.Catalog(Scope, App);
        private static Dictionary<string, string?> Values() =>
            ServiceIdentityHostTestConfiguration.Values(Catalog(), Placement, CorePin, AbstractionsPin);
        private static ConfiguredAuthenticationClientRegistry Humans(string clientId = "fixture-human") =>
            new([new AuthenticationClientRegistration(clientId, App, "login-context",
                ["https://fixture.example.test/callback"])]);
        private static ServiceIdentityHostConfiguration Load(Dictionary<string, string?> values, OidcOptions? oidc = null) =>
            ServiceIdentityHostConfiguration.Load(ServiceIdentityHostTestConfiguration.Section(values),
                oidc ?? Oidc, Humans(), ServiceIdentityHostTestConfiguration.Options);
    }
}
