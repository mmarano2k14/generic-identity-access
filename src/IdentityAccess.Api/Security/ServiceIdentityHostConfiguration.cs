using System.Globalization;
using IdentityAccess.Application.Authentication;
using IdentityAccess.Application.Routing;
using IdentityAccess.Domain;
using IdentityAccess.Infrastructure.Authentication;

namespace IdentityAccess.Api.Security
{
    /// <summary>
    /// Strict immutable preparation input. Only the trusted host configuration is read.
    /// Publication pins are independently supplied, not inferred from candidate content.
    /// </summary>
    internal sealed class ServiceIdentityHostConfiguration
    {
        internal ServiceClientInventorySnapshot Inventory { get; }
        internal long ExpectedInventoryRevision { get; }
        internal string ExpectedInventorySha256 { get; }
        internal string CoreSha256 { get; }
        internal string AbstractionsSha256 { get; }
        internal ServiceAccessTokenProfile Profile { get; }
        internal IReadOnlyList<ServiceIdentityRouteDefinition> Routes { get; }
        internal IReadOnlyList<ServiceOperationMandate> Mandates { get; }
        internal bool UsesMandateRegistry { get; }

        private ServiceIdentityHostConfiguration(ServiceClientInventorySnapshot inventory,
            long expectedInventoryRevision, string expectedInventorySha256,
            string coreSha256, string abstractionsSha256, ServiceAccessTokenProfile profile,
            IReadOnlyList<ServiceIdentityRouteDefinition> routes, IReadOnlyList<ServiceOperationMandate> mandates, bool usesMandateRegistry)
        {
            Inventory = inventory;
            ExpectedInventoryRevision = expectedInventoryRevision;
            ExpectedInventorySha256 = expectedInventorySha256;
            CoreSha256 = coreSha256;
            AbstractionsSha256 = abstractionsSha256;
            Profile = profile;
            Routes = routes;
            Mandates = mandates;
            UsesMandateRegistry = usesMandateRegistry;
        }

        internal static bool IsEnabled(IConfigurationSection section)
        {
            Fields(section, "Enabled", "ExpectedInventoryRevision", "ExpectedInventorySha256",
                "RbacCoreSha256", "RbacAbstractionsSha256", "TokenLifetimeSeconds",
                "InventoryHistory", "Routes", "OperationMandates", "OperationMandateSource");
            var enabled = OptionalScalar(section, "Enabled");
            if (enabled is null or "false")
            {
                if (section.GetChildren().Any(child => !child.Key.Equals("Enabled", StringComparison.OrdinalIgnoreCase)))
                    throw new InvalidOperationException("Service identity configuration is not allowed while disabled.");
                return false;
            }
            if (enabled != "true")
                throw new InvalidOperationException("Service identity Enabled must be true or false.");
            return true;
        }

        internal static ServiceIdentityHostConfiguration Load(IConfigurationSection section, OidcOptions oidc,
            IAuthenticationClientRegistry humans, AdministrationAuthorizationOptions authorization)
        {
            if (!IsEnabled(section))
                throw new InvalidOperationException("Service identity preparation is disabled.");
            ArgumentNullException.ThrowIfNull(oidc);
            ArgumentNullException.ThrowIfNull(humans);
            ArgumentNullException.ThrowIfNull(authorization);

            var revision = PositiveLong(Required(section, "ExpectedInventoryRevision"));
            var pin = Digest(Required(section, "ExpectedInventorySha256"), upper: false);
            var core = Digest(Required(section, "RbacCoreSha256"), upper: true);
            var abstractions = Digest(Required(section, "RbacAbstractionsSha256"), upper: true);
            var lifetime = OptionalScalar(section, "TokenLifetimeSeconds");
            var profile = new ServiceAccessTokenProfile(oidc, lifetimeSeconds: lifetime is null ?
                ServiceAccessTokenProfile.DefaultLifetimeSeconds : PositiveInt(lifetime));

            ServiceClientInventorySnapshot? inventory = null;
            foreach (var snapshot in Sequence(section.GetSection("InventoryHistory"), 64, required: true))
            {
                Fields(snapshot, "Revision", "Placements");
                var entries = Sequence(snapshot.GetSection("Placements"), 100_000, required: false)
                    .Select(entry =>
                    {
                        Fields(entry, "RegistrationId", "IdentityScopeId", "ServicePrincipalId", "ApplicationKey");
                        return new ServiceClientPlacement(Identifier(Required(entry, "RegistrationId")),
                            new ServicePrincipalReference(Identifier(Required(entry, "IdentityScopeId")),
                                Identifier(Required(entry, "ServicePrincipalId"))),
                            new ApplicationKey(Required(entry, "ApplicationKey")));
                    }).ToArray();
                inventory = ServiceClientInventorySnapshot.Create(profile.Issuer,
                    PositiveLong(Required(snapshot, "Revision")), entries, inventory);
            }

            if (inventory is null)
                throw new InvalidOperationException("A complete service inventory history is required.");
            // Also rejects collisions with registered human clients.
            _ = inventory.CreatePinnedRegistry(profile.Issuer, revision, pin, humans);

            var routes = new List<ServiceIdentityRouteDefinition>();
            var routeKeys = new HashSet<DatabaseRouteRequest>();
            foreach (var route in Sequence(section.GetSection("Routes"), 256, required: true))
            {
                Fields(route, "IdentityScopeId", "ApplicationKey", "ModelVersion", "ManifestSha256",
                    "RbacProject", "RbacNamespace", "AdministrationModelVersion", "AdministrationManifestSha256", "Operations");
                // Only trusted deployment configuration may select route-specific coordinates.
                // Keep the existing administration defaults when neither override is specified.
                var project = OptionalScalar(route, "RbacProject");
                var rbacNamespace = OptionalScalar(route, "RbacNamespace");
                if ((project is null) != (rbacNamespace is null) ||
                    (project is not null && (string.IsNullOrWhiteSpace(project) || string.IsNullOrWhiteSpace(rbacNamespace))))
                    throw new InvalidOperationException("Service identity route RBAC coordinates must be supplied together.");
                var routeAuthorization = project is null ? authorization :
                    new AdministrationAuthorizationOptions(project, rbacNamespace!);
                var model = new ApplicationSecurityModelReference(
                    Identifier(Required(route, "IdentityScopeId")),
                    new ApplicationKey(Required(route, "ApplicationKey")),
                    PositiveInt(Required(route, "ModelVersion")));
                var hash = Digest(Required(route, "ManifestSha256"), upper: false);
                var administrationVersion = OptionalScalar(route, "AdministrationModelVersion");
                var administrationSha = OptionalScalar(route, "AdministrationManifestSha256");
                if ((administrationVersion is null) != (administrationSha is null))
                    throw new InvalidOperationException("Service identity administration model pins must be supplied together.");
                ApplicationSecurityModelReference? administrationModel = null;
                string? administrationFingerprint = null;
                if (administrationVersion is not null)
                {
                    var version = PositiveInt(administrationVersion);
                    if (version == model.Version)
                        throw new InvalidOperationException("A separate service administration model must use a distinct version.");
                    administrationModel = new ApplicationSecurityModelReference(model.IdentityScopeId, model.Application, version);
                    administrationFingerprint = Digest(administrationSha!, upper: false);
                }
                var operations = new List<ServiceOperationDefinition>();
                var keys = new HashSet<string>(StringComparer.Ordinal);
                foreach (var entry in Sequence(route.GetSection("Operations"), 1024, required: false))
                {
                    Fields(entry, "Key", "Resource", "Feature", "Action", "RequiresResource");
                    var requires = Required(entry, "RequiresResource") switch
                    {
                        "true" => true,
                        "false" => false,
                        _ => throw new InvalidOperationException("Operation RequiresResource must be true or false.")
                    };
                    var definition = new ServiceOperationDefinition(Required(entry, "Key"), model, hash,
                        routeAuthorization.RbacProject, routeAuthorization.RbacNamespace,
                        new CapabilityKey(Required(entry, "Resource"), Required(entry, "Feature"), Required(entry, "Action")),
                        requires);
                    if (!keys.Add(definition.OperationKey))
                        throw new InvalidOperationException("Duplicate service operation definition.");
                    operations.Add(definition);
                }
                var definitionForRoute = new ServiceIdentityRouteDefinition(model, hash, operations.AsReadOnly(), routeAuthorization,
                    administrationModel, administrationFingerprint);
                if (!routeKeys.Add(definitionForRoute.Request))
                    throw new InvalidOperationException("Duplicate service identity route definition.");
                routes.Add(definitionForRoute);
            }

            if (inventory.Placements.Any(placement => !routeKeys.Contains(new DatabaseRouteRequest(
                placement.Application, placement.Principal.IdentityScopeId))))
                throw new InvalidOperationException("Every reserved service client requires an explicit prepared route.");

            var mandates = LoadMandates(section.GetSection("OperationMandates"), inventory, routes);
            var usesRegistry = OptionalScalar(section, "OperationMandateSource") switch
            {
                null or "configuration" => false,
                "registry" => true,
                _ => throw new InvalidOperationException("Unsupported service operation mandate source.")
            };
            if (usesRegistry && (mandates.Count == 0 || mandates.Any(mandate => !mandate.Active)))
                throw new InvalidOperationException("Registry mode requires explicitly prepared active baseline templates.");
            if (!usesRegistry && mandates.Any(mandate => mandate.IsStanding))
                throw new InvalidOperationException("Standing mandates require the durable registry; static standing authorization is forbidden.");
            return new ServiceIdentityHostConfiguration(inventory, revision, pin, core, abstractions,
                profile, routes.AsReadOnly(), mandates, usesRegistry);
        }

        private static IReadOnlyList<ServiceOperationMandate> LoadMandates(IConfigurationSection section,
            ServiceClientInventorySnapshot inventory, IReadOnlyList<ServiceIdentityRouteDefinition> routes)
        {
            var mandates = new List<ServiceOperationMandate>();
            var ids = new HashSet<Guid>();
            foreach (var entry in Sequence(section, 128, required: false))
            {
                Fields(entry, "MandateId", "Version", "Status", "RegistrationId", "IdentityScopeId",
                    "ServicePrincipalId", "ApplicationKey", "OperationKey", "ModelVersion", "ManifestSha256",
                    "TenantId", "ResourceScopeId", "ResourceScopeType", "ExternalResourceId",
                    "NotBefore", "ExpiresAt", "ValidityMode");
                var mandateId = Identifier(Required(entry, "MandateId"));
                if (!ids.Add(mandateId))
                    throw new InvalidOperationException("Duplicate service operation mandate.");
                var version = PositiveInt(Required(entry, "Version"));
                var active = Required(entry, "Status") switch
                {
                    "active" => true,
                    "revoked" => false,
                    _ => throw new InvalidOperationException("Unsupported service operation mandate status.")
                };
                var placement = new ServiceClientPlacement(Identifier(Required(entry, "RegistrationId")),
                    new ServicePrincipalReference(Identifier(Required(entry, "IdentityScopeId")),
                        Identifier(Required(entry, "ServicePrincipalId"))),
                    new ApplicationKey(Required(entry, "ApplicationKey")));
                if (!inventory.Placements.Contains(placement))
                    throw new InvalidOperationException("Service operation mandate has no matching reserved client.");
                var operationKey = new ApplicationKey(Required(entry, "OperationKey")).Value;
                var modelVersion = PositiveInt(Required(entry, "ModelVersion"));
                var manifestPin = Digest(Required(entry, "ManifestSha256"), upper: false);
                var operation = routes.SelectMany(route => route.Operations).SingleOrDefault(candidate =>
                    candidate.OperationKey == operationKey &&
                    candidate.Model.IdentityScopeId == placement.Principal.IdentityScopeId &&
                    candidate.Model.Application == placement.Application &&
                    candidate.Model.Version == modelVersion && candidate.ManifestSha256 == manifestPin);
                if (operation is null || !operation.RequiresResource)
                    throw new InvalidOperationException("Service operation mandate requires a matching pinned resource operation.");

                var tenant = new TenantReference(placement.Principal.IdentityScopeId,
                    Identifier(Required(entry, "TenantId")));
                var target = new ResourceScopeReference(tenant, placement.Application,
                    Identifier(Required(entry, "ResourceScopeId")));
                var scopeType = new ResourceScopeTypeKey(Required(entry, "ResourceScopeType"));
                var externalResourceId = Required(entry, "ExternalResourceId");
                if (externalResourceId.Length > 200 || externalResourceId != externalResourceId.Trim() ||
                    externalResourceId.Any(char.IsControl))
                    throw new InvalidOperationException("Invalid service mandate external resource identifier.");
                var notBefore = UtcTimestamp(Required(entry, "NotBefore"));
                var mode = OptionalScalar(entry, "ValidityMode") ?? "temporary";
                DateTimeOffset? expiresAt;
                if (mode == "standing")
                {
                    if (entry.GetChildren().Any(child => child.Key.Equals("ExpiresAt", StringComparison.OrdinalIgnoreCase)))
                        throw new InvalidOperationException("A standing mandate must omit ExpiresAt.");
                    expiresAt = null;
                }
                else if (mode == "temporary")
                {
                    var expiry = UtcTimestamp(Required(entry, "ExpiresAt"));
                    if (expiry <= notBefore || expiry - notBefore > TimeSpan.FromHours(24))
                        throw new InvalidOperationException("Temporary service mandates must have a positive validity window of at most 24 hours.");
                    expiresAt = expiry;
                }
                else throw new InvalidOperationException("Unsupported mandate validity mode.");

                mandates.Add(new ServiceOperationMandate(mandateId, version, active, placement,
                    operation, target, scopeType, externalResourceId, notBefore, expiresAt));
            }

            return mandates.AsReadOnly();
        }

        private static DateTimeOffset UtcTimestamp(string value) =>
            DateTimeOffset.TryParseExact(value, "yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var result)
                ? result : throw new InvalidOperationException("Canonical UTC service mandate timestamp required.");

        private static void Fields(IConfigurationSection section, params string[] allowed)
        {
            if (section.Value is not null || section.GetChildren().Any(child =>
                !allowed.Contains(child.Key, StringComparer.OrdinalIgnoreCase)))
                throw new InvalidOperationException("Unsupported service identity configuration shape.");
        }

        private static IConfigurationSection[] Sequence(IConfigurationSection section, int maximum, bool required)
        {
            var entries = section.GetChildren().ToArray();
            if (section.Value is not null || entries.Length > maximum || (required && entries.Length == 0))
                throw new InvalidOperationException("Invalid bounded service identity configuration sequence.");
            for (var i = 0; i < entries.Length; i++)
                if (entries[i].Key != i.ToString(CultureInfo.InvariantCulture))
                    throw new InvalidOperationException("Service identity configuration sequences must use contiguous indices.");
            return entries;
        }

        private static string? OptionalScalar(IConfigurationSection section, string key)
        {
            var child = section.GetSection(key);
            if (child.GetChildren().Any())
                throw new InvalidOperationException("Expected scalar service identity configuration.");
            return child.Value;
        }

        private static string Required(IConfigurationSection section, string key) =>
            OptionalScalar(section, key) is { } value && !string.IsNullOrWhiteSpace(value)
                ? value : throw new InvalidOperationException("Required service identity configuration is missing.");

        private static long PositiveLong(string value) =>
            long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var parsed) && parsed > 0
                ? parsed : throw new InvalidOperationException("A positive service identity configuration integer is required.");

        private static int PositiveInt(string value) =>
            int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var parsed) && parsed > 0
                ? parsed : throw new InvalidOperationException("A positive service identity configuration integer is required.");

        private static Guid Identifier(string value) =>
            Guid.TryParseExact(value, "D", out var parsed) && parsed != Guid.Empty &&
            value == parsed.ToString("D") ? parsed :
                throw new InvalidOperationException("A canonical nonempty service identity identifier is required.");

        private static string Digest(string value, bool upper) =>
            value.Length == 64 && value.All(c => c is >= '0' and <= '9' ||
                (upper ? c is >= 'A' and <= 'F' : c is >= 'a' and <= 'f')) ? value :
                throw new InvalidOperationException("A canonical service identity SHA-256 pin is required.");
    }
}
