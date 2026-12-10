using IdentityAccess.Application.Authentication;
using IdentityAccess.Application.Routing;
using IdentityAccess.Application.Storage;
using IdentityAccess.Domain;

namespace IdentityAccess.Infrastructure.Authentication
{
    /// <summary>
    /// Isolated trusted service-authentication composition. Not wired to a public endpoint
    /// or production DI. The explicitly selected inventory pin and issuer must come from
    /// deployment authority, never from request input or an assertion.
    /// </summary>
    internal sealed class ServiceClientAuthenticationService
    {
        private readonly string issuer;
        private readonly long inventoryRevision;
        private readonly string inventorySha256;
        private readonly ServiceClientRouteLocator locator;
        private readonly IServicePrincipalDirectoryStore principals;
        private readonly IServiceClientDirectoryStore clients;
        private readonly IServiceAssertionReplayStore replay;
        private readonly RsaServiceClientAssertionVerifier verifier;
        private readonly TimeProvider clock;

        public ServiceClientAuthenticationService(OidcOptions options,
            ServiceClientInventorySnapshot inventory, long expectedRevision, string expectedSha256,
            IAuthenticationClientRegistry humanClients, IDatabaseRouteResolver routes,
            IServicePrincipalDirectoryStore principals, IServiceClientDirectoryStore clients,
            IServiceAssertionReplayStore replay, TimeProvider clock)
        {
            ArgumentNullException.ThrowIfNull(options);
            ArgumentNullException.ThrowIfNull(inventory);
            ArgumentNullException.ThrowIfNull(humanClients);
            ArgumentNullException.ThrowIfNull(routes);
            ArgumentNullException.ThrowIfNull(principals);
            ArgumentNullException.ThrowIfNull(clients);
            ArgumentNullException.ThrowIfNull(replay);
            ArgumentNullException.ThrowIfNull(clock);

            issuer = options.Validate().CanonicalIssuer;
            var registry = inventory.CreatePinnedRegistry(issuer, expectedRevision, expectedSha256, humanClients);
            inventoryRevision = expectedRevision;
            inventorySha256 = expectedSha256;
            locator = new ServiceClientRouteLocator(registry, routes);
            this.principals = principals;
            this.clients = clients;
            this.replay = replay;
            this.clock = clock;
            verifier = new RsaServiceClientAssertionVerifier(options);
        }

        /// <summary>
        /// Returns null for rejected credentials. Technical failures and cancellation
        /// propagate without an admission. Only a committed replay consumption followed
        /// by a fresh local validity check can produce an admission.
        /// </summary>
        public async Task<ServiceAuthenticationAdmission?> TryAuthenticateAsync(
            string? clientId, string? assertion, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (clientId is null || clientId.Length != 36 ||
                RsaServiceClientAssertionVerifier.ReadKeyHint(assertion) is not { } keyId)
                return null;

            var located = await locator.LocateAsync(clientId, cancellationToken).ConfigureAwait(false);
            if (located is not { } location)
                return null;

            var (placement, route) = location;
            var principal = await principals.GetAsync(route, placement.Principal, cancellationToken)
                .ConfigureAwait(false);
            if (principal is null)
                return null;

            if (principal.Version <= 0 || principal.Value.Reference != placement.Principal ||
                principal.Value.Application != placement.Application)
                throw new InvalidOperationException("Service principal directory provenance mismatch.");

            if (principal.Value.Status != ServicePrincipalStatus.Active)
                return null;

            var client = await clients.GetClientAsync(route, placement, cancellationToken).ConfigureAwait(false);
            if (client is null)
                return null;

            if (client.Version <= 0 || client.Value.RegistrationId != placement.RegistrationId ||
                client.Value.Principal != placement.Principal || client.Value.Application != placement.Application)
                throw new InvalidOperationException("Service client directory provenance mismatch.");

            if (client.Value.Status != ServiceClientStatus.Active)
                return null;

            var foundKey = await clients.GetKeyAsync(route, placement, keyId, cancellationToken)
                .ConfigureAwait(false);
            if (foundKey is not { } key)
                return null;

            if (key.Record.Version <= 0 || key.Record.Value.ClientRegistrationId != placement.RegistrationId ||
                key.Record.Value.Principal != placement.Principal ||
                key.Record.Value.Application != placement.Application || key.Record.Value.KeyId != keyId)
                throw new InvalidOperationException("Service key directory provenance mismatch.");

            cancellationToken.ThrowIfCancellationRequested();
            var proof = verifier.Verify(assertion, placement, principal.Value, client.Value,
                key.Record.Value, key.PublicKeyDer, clock.GetUtcNow());
            if (proof is null)
                return null;

            var reservation = new ServiceAssertionReplayReservation(proof.Placement, proof.KeyId,
                proof.PublicKeySha256, proof.AssertionId, proof.IssuedAt, proof.ExpiresAt,
                principal.Version, client.Version, key.Record.Version, proof.NotBefore);

            cancellationToken.ThrowIfCancellationRequested();
            if (!await replay.TryConsumeAsync(route, reservation, cancellationToken).ConfigureAwait(false))
                return null;

            // Never return a stale admission if the database committed but the response was delayed,
            // or if cancellation arrived after commit. The receipt remains consumed.
            cancellationToken.ThrowIfCancellationRequested();
            var admittedAt = clock.GetUtcNow();
            if (admittedAt < proof.NotBefore || admittedAt >= proof.ExpiresAt)
                return null;

            return new ServiceAuthenticationAdmission(issuer, inventoryRevision, inventorySha256,
                route, proof.Placement, proof.KeyId, proof.PublicKeySha256, proof.AssertionId,
                proof.IssuedAt, proof.NotBefore, proof.ExpiresAt, principal.Version, client.Version,
                key.Record.Version, admittedAt);
        }
    }
}
