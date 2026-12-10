using IdentityAccess.Application.Authentication;
using IdentityAccess.Application.Routing;
using IdentityAccess.Application.Storage;

namespace IdentityAccess.Infrastructure.Authentication
{
    /// <summary>
    /// Isolated, server-owned composition of signed admission, durable issuance and online
    /// bearer authentication. No production DI, HTTP endpoint, user session or RBAC grant.
    /// </summary>
    internal sealed class ServiceAccessTokenService
    {
        private readonly ServiceAccessTokenProfile profile;
        private readonly long inventoryRevision;
        private readonly string inventorySha256;
        private readonly ServiceClientRouteLocator locator;
        private readonly ServiceClientAuthenticationService authentication;
        private readonly IServicePrincipalDirectoryStore principals;
        private readonly IServiceClientDirectoryStore clients;
        private readonly IServiceAccessTokenStore tokens;
        private readonly TimeProvider clock;

        internal ServiceAccessTokenService(OidcOptions options, ServiceClientInventorySnapshot inventory,
            long expectedRevision, string expectedSha256, IAuthenticationClientRegistry humanClients,
            IDatabaseRouteResolver routes, IServicePrincipalDirectoryStore principals,
            IServiceClientDirectoryStore clients, IServiceAssertionReplayStore replay,
            IServiceAccessTokenStore tokens, TimeProvider clock,
            string audience = ServiceAccessTokenProfile.DefaultAudience,
            int lifetimeSeconds = ServiceAccessTokenProfile.DefaultLifetimeSeconds)
        {
            ArgumentNullException.ThrowIfNull(tokens);
            ArgumentNullException.ThrowIfNull(clock);
            ArgumentNullException.ThrowIfNull(inventory);
            profile = new ServiceAccessTokenProfile(options, audience, lifetimeSeconds);
            var registry = inventory.CreatePinnedRegistry(profile.Issuer, expectedRevision,
                expectedSha256, humanClients);
            locator = new ServiceClientRouteLocator(registry, routes);
            authentication = new ServiceClientAuthenticationService(options, inventory, expectedRevision,
                expectedSha256, humanClients, routes, principals, clients, replay, clock);
            inventoryRevision = expectedRevision;
            inventorySha256 = expectedSha256;
            this.principals = principals;
            this.clients = clients;
            this.tokens = tokens;
            this.clock = clock;
        }

        /// <summary>
        /// Only a fresh signed assertion may enter the issuance path. The exact trusted route
        /// and observed versions are preserved. Never reveal material before a confirmed
        /// commit and subsequent current-state lookup; errors and cancellation propagate.
        /// </summary>
        internal async Task<IssuedServiceAccessToken?> TryIssueAsync(string? clientId, string? assertion,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var admission = await authentication.TryAuthenticateAsync(clientId, assertion, cancellationToken)
                .ConfigureAwait(false);
            if (admission is null)
                return null;

            var route = admission.Route;
            var placement = admission.Placement;

            // Fresh observations on the very same route. The store independently rechecks
            // the versions and receipt under its transaction; no read grants authority.
            var principal = await principals.GetAsync(route, placement.Principal, cancellationToken)
                .ConfigureAwait(false);
            var client = await clients.GetClientAsync(route, placement, cancellationToken)
                .ConfigureAwait(false);
            var key = await clients.GetKeyAsync(route, placement, admission.KeyId, cancellationToken)
                .ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();

            var candidate = ServiceAccessTokenCandidateFactory.Prepare(profile, admission,
                principal, client, key?.Record, clock.GetUtcNow());
            if (candidate is null)
                return null;

            var registration = candidate.Registration;
            var digest = candidate.Material.Lookup.TokenSha256;
            if (!await tokens.TryIssueAsync(route, profile, registration, digest, cancellationToken)
                .ConfigureAwait(false))
                return null;

            cancellationToken.ThrowIfCancellationRequested();
            if (!MayRelease(admission, registration, clock.GetUtcNow()))
                return null;

            // Commit is necessary, but a delayed response or intervening revocation can
            // still withhold the bearer. Never reissue or reveal an older token on failure.
            var current = await tokens.FindCurrentAsync(route, profile, placement, digest, cancellationToken)
                .ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            if (current is null)
                return null;
            if (current != registration)
                throw new InvalidOperationException("Service token issuance readback provenance mismatch.");

            if (!MayRelease(admission, registration, clock.GetUtcNow()))
                return null;

            return new IssuedServiceAccessToken(registration.TokenId, registration.ExpiresAt, candidate.Material);
        }

        /// <summary>
        /// Authenticates only a service-profile bearer. The untrusted client hint selects
        /// a trusted inventory entry, never a database. Every use performs a new online lookup.
        /// </summary>
        internal async Task<AuthenticatedServiceTokenContext?> TryAuthenticateAsync(string? bearer,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var lookup = CryptographicServiceAccessTokenService.ReadLookup(bearer);
            if (lookup is null)
                return null;

            var located = await locator.LocateAsync(lookup.ClientId, cancellationToken).ConfigureAwait(false);
            if (located is not { } location)
                return null;

            var (placement, route) = location;
            var current = await tokens.FindCurrentAsync(route, profile, placement,
                lookup.TokenSha256, cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            if (current is null)
                return null;

            if (!HasExpectedMetadata(current, placement))
                throw new InvalidOperationException("Service token lookup provenance mismatch.");

            // An older inventory revision may have issued a token for a retained placement.
            // A newer revision or a conflicting pin for the same revision is not admissible.
            if (current.InventoryRevision > inventoryRevision ||
                (current.InventoryRevision == inventoryRevision && current.InventorySha256 != inventorySha256))
                return null;

            var validatedAt = clock.GetUtcNow();
            if (validatedAt < current.IssuedAt || validatedAt >= current.ExpiresAt)
                return null;

            return new AuthenticatedServiceTokenContext(current, route,
                inventoryRevision, inventorySha256, validatedAt);
        }

        /// <summary>
        /// Rechecks the same credential on the original operation route after authorization.
        /// No route re-resolution, cached positive result or replacement of the identity.
        /// The prior context must originate from this trusted service, not request data.
        /// </summary>
        internal async Task<AuthenticatedServiceTokenContext?> RevalidateOnRouteAsync(string? bearer,
            AuthenticatedServiceTokenContext previous, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(previous);
            cancellationToken.ThrowIfCancellationRequested();

            var lookup = CryptographicServiceAccessTokenService.ReadLookup(bearer);
            var placement = previous.Registration.Placement;
            if (lookup is null || lookup.ClientId != placement.ClientId ||
                previous.CurrentInventoryRevision != inventoryRevision ||
                previous.CurrentInventorySha256 != inventorySha256 ||
                previous.Route.Request != new DatabaseRouteRequest(placement.Application, placement.Principal.IdentityScopeId) ||
                !HasExpectedMetadata(previous.Registration, placement))
                return null;

            var current = await tokens.FindCurrentAsync(previous.Route, profile, placement,
                lookup.TokenSha256, cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            if (current is null)
                return null;

            if (current != previous.Registration || !HasExpectedMetadata(current, placement))
                throw new InvalidOperationException("Service token revalidation provenance mismatch.");

            var now = clock.GetUtcNow();
            if (now < previous.ValidatedAt || now < current.IssuedAt || now >= current.ExpiresAt)
                return null;

            return new AuthenticatedServiceTokenContext(current, previous.Route,
                inventoryRevision, inventorySha256, now);
        }

        private bool HasExpectedMetadata(ServiceAccessTokenRegistration registration,
            ServiceClientPlacement placement) =>
            registration.Placement == placement &&
            registration.Issuer == profile.Issuer && registration.Audience == profile.Audience &&
            registration.TokenId != Guid.Empty && registration.AssertionId != Guid.Empty &&
            registration.KeyId != Guid.Empty && registration.InventoryRevision > 0 &&
            registration.PrincipalVersion > 0 && registration.ClientVersion > 0 &&
            registration.KeyVersion > 0 &&
            IsDigest(registration.PublicKeySha256) && IsDigest(registration.InventorySha256) &&
            IsStorageTime(registration.IssuedAt) && IsStorageTime(registration.ExpiresAt) &&
            registration.ExpiresAt > registration.IssuedAt &&
            registration.ExpiresAt - registration.IssuedAt <= TimeSpan.FromSeconds(profile.LifetimeSeconds);

        private static bool MayRelease(ServiceAuthenticationAdmission admission,
            ServiceAccessTokenRegistration registration, DateTimeOffset now) =>
            now >= admission.AdmittedAt && now >= registration.IssuedAt &&
            now < admission.ExpiresAt && now < registration.ExpiresAt;

        private static bool IsDigest(string? value) =>
            value is { Length: 64 } && value.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f');

        private static bool IsStorageTime(DateTimeOffset value) =>
            value.Offset == TimeSpan.Zero && value != DateTimeOffset.MinValue &&
            value != DateTimeOffset.MaxValue && value.Ticks % 10 == 0;
    }
}
