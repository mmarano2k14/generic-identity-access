using IdentityAccess.Api.Security;
using IdentityAccess.Application.Administration;
using IdentityAccess.Application.Authentication;
using IdentityAccess.Domain;
using IdentityAccess.Infrastructure.Authentication;
using Microsoft.Extensions.Configuration;

namespace IdentityAccess.Tests.Authorization
{
    internal static class ServiceIdentityHostTestConfiguration
    {
        internal const string Prefix = "IdentityAccess:ServiceIdentity:";
        internal const string Issuer = "https://identity.example.test";
        internal static AdministrationAuthorizationOptions Options => new("fixture", "services");

        internal static ApplicationSecurityManifest Manifest(ApplicationKey app, string? omittedFeature = null,
            string project = "fixture", string rbacNamespace = "services")
        {
            var capabilities = new[] { "service-principal", "service-client", "service-client-key",
                    "service-policy-assignment", "service-access-token" }
                .Where(feature => feature != omittedFeature)
                .SelectMany(feature => new[] { "read", "write" }.Select(action =>
                    new ApplicationSecurityManifestCapability(new CapabilityKey("identity-access", feature, action),
                        feature + " " + action))).ToList();
            capabilities.Add(new ApplicationSecurityManifestCapability(
                new CapabilityKey("asset", "registry", "read"), "Read assets"));
            return new ApplicationSecurityManifest(1, app, 1, project, [rbacNamespace], capabilities);
        }

        internal static RegisteredApplicationSecurityModel Catalog(Guid scope, ApplicationKey app,
            string? omittedFeature = null, string project = "fixture", string rbacNamespace = "services")
        {
            var manifest = Manifest(app, omittedFeature, project, rbacNamespace);
            return new RegisteredApplicationSecurityModel(scope, manifest,
                new ApplicationSecurityManifestFingerprint().Compute(manifest));
        }

        internal static Dictionary<string, string?> Values(RegisteredApplicationSecurityModel catalog,
            ServiceClientPlacement placement, string corePin, string abstractionsPin)
        {
            var inventory = ServiceClientInventorySnapshot.Create(Issuer, 1, [placement]);
            var values = new Dictionary<string, string?>
            {
                [Prefix + "Enabled"] = "true",
                [Prefix + "ExpectedInventoryRevision"] = "1",
                [Prefix + "ExpectedInventorySha256"] = inventory.Sha256,
                [Prefix + "RbacCoreSha256"] = corePin,
                [Prefix + "RbacAbstractionsSha256"] = abstractionsPin,
                [Prefix + "InventoryHistory:0:Revision"] = "1"
            };
            AddPlacement(values, 0, 0, placement);
            AddRoute(values, 0, catalog);
            return values;
        }

        internal static void AddPlacement(Dictionary<string, string?> values, int revisionIndex,
            int index, ServiceClientPlacement placement)
        {
            var prefix = Prefix + $"InventoryHistory:{revisionIndex}:Placements:{index}:";
            values[prefix + "RegistrationId"] = placement.RegistrationId.ToString("D");
            values[prefix + "IdentityScopeId"] = placement.Principal.IdentityScopeId.ToString("D");
            values[prefix + "ServicePrincipalId"] = placement.Principal.ServicePrincipalId.ToString("D");
            values[prefix + "ApplicationKey"] = placement.Application.Value;
        }

        internal static void AddRoute(Dictionary<string, string?> values, int index,
            RegisteredApplicationSecurityModel catalog)
        {
            var prefix = Prefix + $"Routes:{index}:";
            values[prefix + "IdentityScopeId"] = catalog.Reference.IdentityScopeId.ToString("D");
            values[prefix + "ApplicationKey"] = catalog.Reference.Application.Value;
            values[prefix + "ModelVersion"] = catalog.Reference.Version.ToString(System.Globalization.CultureInfo.InvariantCulture);
            values[prefix + "ManifestSha256"] = catalog.ManifestSha256;
            values[prefix + "Operations:0:Key"] = "read-asset";
            values[prefix + "Operations:0:Resource"] = "asset";
            values[prefix + "Operations:0:Feature"] = "registry";
            values[prefix + "Operations:0:Action"] = "read";
            values[prefix + "Operations:0:RequiresResource"] = "false";
        }

        internal static IConfigurationSection Section(Dictionary<string, string?> values) =>
            new ConfigurationBuilder().AddInMemoryCollection(values).Build().GetSection("IdentityAccess:ServiceIdentity");
    }
}
