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
using IdentityAccess.Rbac.MultiplexedAdapter;

namespace IdentityAccess.Api.Security
{
    /// <summary>
    /// All-or-nothing startup preparation. No automatic migrations, inventory publishing,
    /// endpoint mapping or mutation of the existing human authentication registration.
    /// </summary>
    internal sealed class ServiceIdentityHostPreparation(IServiceProvider services, IConfigurationSection section)
    {
        private int attempted;
        private ServiceIdentityHostRuntime? runtime;

        internal ServiceIdentityHostRuntime Runtime =>
            Volatile.Read(ref runtime) ?? throw new InvalidOperationException("Service identity host has not been prepared.");

        internal async Task PrepareAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (Interlocked.Exchange(ref attempted, 1) != 0)
                throw new InvalidOperationException("Service identity host preparation may run only once.");

            var oidc = services.GetRequiredService<OidcOptions>();
            var humans = services.GetRequiredService<IAuthenticationClientRegistry>();
            var options = services.GetRequiredService<AdministrationAuthorizationOptions>();
            var configuration = ServiceIdentityHostConfiguration.Load(section, oidc, humans, options);
            var adapter = services.GetRequiredService<IRbacAuthorizationAdapter>();
            if (adapter is not MultiplexedRbacAuthorizationAdapter realAdapter)
                throw new InvalidOperationException("Service identity requires the real configured Multiplexed RBAC adapter.");
            var compatibility = realAdapter.ProbeCompatibility();
            if (!compatibility.IsCompatible || compatibility.CoreAssemblySha256 != configuration.CoreSha256 ||
                compatibility.AbstractionsAssemblySha256 != configuration.AbstractionsSha256)
                throw new InvalidOperationException("Service identity RBAC compatibility or fingerprint pin mismatch.");

            var resolver = services.GetRequiredService<IDatabaseRouteResolver>();
            var readiness = services.GetRequiredService<IServiceIdentitySchemaReadinessProbe>();
            var catalogs = services.GetRequiredService<IApplicationSecurityCatalogStore>();
            var clock = services.GetRequiredService<TimeProvider>();
            var humanContext = services.GetRequiredService<IAdministrationRequestContextResolver>();
            var scopeAuthorization = services.GetRequiredService<IIdentityScopeAuthorizationService>()
                as IRouteBoundIdentityScopeAuthorizationService
                ?? throw new InvalidOperationException("Service identity requires route-bound human scope authorization.");

            var snapshots = new List<ResolvedDatabaseRoute>();
            var fingerprint = new ApplicationSecurityManifestFingerprint();
            foreach (var definition in configuration.Routes)
            {
                var route = await resolver.ResolveAsync(definition.Request, cancellationToken).ConfigureAwait(false);
                if (route.Request != definition.Request)
                    throw new InvalidOperationException("Service identity route resolution provenance mismatch.");
                await readiness.VerifyAsync(route, cancellationToken).ConfigureAwait(false);

                var catalog = await catalogs.GetAsync(route, definition.Model, cancellationToken).ConfigureAwait(false);
                ValidateCatalog(definition, catalog, options, fingerprint);
                if (definition.AdministrationModel is not null)
                {
                    var administrationCatalog = await catalogs.GetAsync(route, definition.AdministrationModelPin, cancellationToken)
                        .ConfigureAwait(false);
                    ValidateAdministrationCatalog(definition, administrationCatalog, options, fingerprint);
                }
                snapshots.Add(route);
            }

            var pinnedResolver = new ServiceIdentityPinnedRouteResolver(resolver, snapshots);
            // Catch drift during multi-route preflight before publishing any runtime.
            foreach (var route in snapshots)
                _ = await pinnedResolver.ResolveAsync(route.Request, cancellationToken).ConfigureAwait(false);

            var inventory = configuration.Inventory.CreatePinnedRegistry(configuration.Profile.Issuer,
                configuration.ExpectedInventoryRevision, configuration.ExpectedInventorySha256, humans);
            var principals = services.GetRequiredService<IServicePrincipalDirectoryStore>();
            var clients = services.GetRequiredService<IServiceClientDirectoryStore>();
            var replay = services.GetRequiredService<IServiceAssertionReplayStore>();
            var tokens = services.GetRequiredService<IServiceAccessTokenStore>();
            var assignments = services.GetRequiredService<IServicePolicyAssignmentStore>();
            var tokenAdministration = services.GetRequiredService<IServiceAccessTokenAdministrationStore>();
            var publicKeys = services.GetRequiredService<IServiceClientPublicKeyValidator>();
            var tokenService = new ServiceAccessTokenService(oidc, configuration.Inventory,
                configuration.ExpectedInventoryRevision, configuration.ExpectedInventorySha256,
                humans, pinnedResolver, principals, clients, replay, tokens, clock,
                configuration.Profile.Audience, configuration.Profile.LifetimeSeconds);
            var gate = new ServiceOperationAuthorizationGate(tokenService,
                new ServiceCapabilityAuthorizationEvaluator(catalogs,
                    services.GetRequiredService<IServiceAssignedCapabilityReader>(),
                    services.GetRequiredService<RbacTrnCompiler>(), adapter),
                configuration.Routes.SelectMany(definition => definition.Operations),
                services.GetRequiredService<IServiceAuthorizationAuditWriter>());

            var registry = configuration.UsesMandateRegistry
                ? new ServiceOperationMandateRegistry(services.GetRequiredService<IServiceOperationMandateStore>(), clock)
                : null;
            var mandateMutations = configuration.UsesMandateRegistry
                ? services.GetRequiredService<IServiceOperationMandateAdministrationStore>() : null;

            var administration = configuration.Routes.Select(definition =>
            {
                var guard = new ServicePrincipalAdministrationGuard(humanContext, scopeAuthorization, pinnedResolver,
                    catalogs, definition.RouteAuthorization ?? options, definition.AdministrationModelPin,
                    definition.AdministrationFingerprint, clock);
                return new ServiceIdentityAdministration(definition.Request,
                    new ServicePrincipalAdministrationOperations(guard, principals),
                    new ServiceClientAdministrationOperations(guard, inventory, principals, clients, publicKeys),
                    new ServicePolicyAssignmentAdministrationOperations(guard, assignments),
                    new ServiceAccessTokenAdministrationOperations(guard, inventory, tokenAdministration),
                    registry is not null && mandateMutations is not null
                        ? new ServiceOperationMandateAdministrationOperations(guard, registry, mandateMutations, configuration.Mandates)
                        : null);
            }).ToArray();

            cancellationToken.ThrowIfCancellationRequested();
            if (configuration.Mandates.Count > 0)
                _ = services.GetRequiredService<IResourceScopeStore>();
            Volatile.Write(ref runtime, new ServiceIdentityHostRuntime(tokenService, gate, administration, configuration.Mandates, registry));
        }

        internal static void ValidateAdministrationCatalog(ServiceIdentityRouteDefinition definition,
            RegisteredApplicationSecurityModel? catalog, AdministrationAuthorizationOptions options,
            ApplicationSecurityManifestFingerprint fingerprint)
        {
            if (definition.AdministrationModel is null || definition.AdministrationManifestSha256 is null ||
                definition.AdministrationModelPin.IdentityScopeId != definition.Model.IdentityScopeId ||
                definition.AdministrationModelPin.Application != definition.Model.Application ||
                definition.AdministrationModelPin.Version == definition.Model.Version)
                throw new InvalidOperationException("A separate service administration model must pin a distinct version on the same logical route.");

            ValidateCatalog(new ServiceIdentityRouteDefinition(definition.AdministrationModelPin,
                definition.AdministrationFingerprint, [], definition.RouteAuthorization), catalog, options, fingerprint);
        }

        internal static void ValidateCatalog(ServiceIdentityRouteDefinition definition,
            RegisteredApplicationSecurityModel? catalog, AdministrationAuthorizationOptions options,
            ApplicationSecurityManifestFingerprint fingerprint)
        {
            options = definition.RouteAuthorization ?? options;
            if (catalog is null || catalog.Reference != definition.Model ||
                catalog.ManifestSha256 != definition.ManifestSha256 ||
                fingerprint.Compute(catalog.Manifest) != definition.ManifestSha256 ||
                catalog.Manifest.RbacProject != options.RbacProject ||
                !catalog.Manifest.RbacNamespaces.Contains(options.RbacNamespace, StringComparer.Ordinal))
                throw new InvalidOperationException("Service identity pinned catalog does not match the prepared model.");

            // Require all administrative declarations; a declaration is not itself an actor grant.
            var features = new[]
            {
                ServicePrincipalAdministrationGuard.Feature, ServicePrincipalAdministrationGuard.ClientFeature,
                ServicePrincipalAdministrationGuard.KeyFeature, ServicePrincipalAdministrationGuard.AssignmentFeature,
                ServicePrincipalAdministrationGuard.TokenFeature
            };
            var declared = catalog.Capabilities.Where(c => c.Model == definition.Model).Select(c => c.Key).ToHashSet();
            // A separately pinned administration catalog is checked independently before
            // runtime publication. Existing business models need not be reversioned merely
            // to introduce service-directory administration declarations.
            if (definition.AdministrationModel is null)
                foreach (var feature in features)
                    foreach (var action in new[] { IdentityAccessAdministrationCapabilities.Read, IdentityAccessAdministrationCapabilities.Write })
                        if (!declared.Contains(new CapabilityKey(IdentityAccessAdministrationCapabilities.Resource, feature, action)))
                            throw new InvalidOperationException("Service identity administration capability is missing from the pinned model.");

            foreach (var operation in definition.Operations)
                if (operation.Model != definition.Model || operation.ManifestSha256 != definition.ManifestSha256 ||
                    operation.RbacProject != options.RbacProject || operation.RbacNamespace != options.RbacNamespace ||
                    !declared.Contains(operation.Capability))
                    throw new InvalidOperationException("Service eligible operation does not match the pinned model.");
        }
    }
}
