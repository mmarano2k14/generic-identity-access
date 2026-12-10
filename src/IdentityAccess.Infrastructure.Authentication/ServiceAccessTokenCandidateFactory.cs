using IdentityAccess.Application.Authentication;
using IdentityAccess.Application.Storage;
using IdentityAccess.Domain;

namespace IdentityAccess.Infrastructure.Authentication
{
    /// <summary>
    /// Prepares an in-memory candidate from a typed admission and fresh directory observations.
    /// It neither persists nor returns a usable access token. The next gate must recheck all
    /// state and the committed assertion receipt atomically, enforcing one issuance per receipt.
    /// </summary>
    internal static class ServiceAccessTokenCandidateFactory
    {
        internal static ServiceAccessTokenCandidate? Prepare(ServiceAccessTokenProfile profile,
            ServiceAuthenticationAdmission admission, VersionedRecord<ServicePrincipal>? principal,
            VersionedRecord<ServiceClientRegistration>? client, VersionedRecord<ServiceClientKeyRegistration>? key,
            DateTimeOffset now)
        {
            ArgumentNullException.ThrowIfNull(profile);
            ArgumentNullException.ThrowIfNull(admission);

            if (admission.Issuer != profile.Issuer || admission.InventoryRevision <= 0 ||
                admission.Route.Request.IdentityScopeId != admission.Placement.Principal.IdentityScopeId ||
                admission.Route.Request.Application != admission.Placement.Application ||
                admission.IssuedAt > admission.NotBefore || admission.NotBefore >= admission.ExpiresAt ||
                admission.ExpiresAt - admission.IssuedAt > TimeSpan.FromSeconds(RsaServiceClientAssertionVerifier.MaximumLifetimeSeconds) ||
                admission.AdmittedAt < admission.NotBefore ||
                admission.AdmittedAt >= admission.ExpiresAt || now < admission.AdmittedAt ||
                now >= admission.ExpiresAt || key is null ||
                admission.IssuedAt < key.Value.NotBefore || admission.ExpiresAt > key.Value.ExpiresAt)
                return null;

            // Preserve PostgreSQL microsecond precision without creating a longer lifetime.
            var utc = now.ToUniversalTime();
            var issued = utc.AddTicks(-(utc.Ticks % 10));
            var remainingKeyLifetime = key.Value.ExpiresAt - issued;
            if (remainingKeyLifetime <= TimeSpan.Zero)
                return null;

            var maximumLifetime = TimeSpan.FromSeconds(profile.LifetimeSeconds);
            var expires = issued + (remainingKeyLifetime < maximumLifetime ? remainingKeyLifetime : maximumLifetime);
            expires = expires.AddTicks(-(expires.Ticks % 10));

            var registration = new ServiceAccessTokenRegistration(Guid.NewGuid(), profile.Issuer, profile.Audience,
                admission.Placement, admission.AssertionId, admission.KeyId, admission.PublicKeySha256,
                admission.InventoryRevision, admission.InventorySha256, admission.PrincipalVersion,
                admission.ClientVersion, admission.KeyVersion, issued, expires);

            if (!ServiceAccessTokenEligibility.IsEligible(profile, registration, admission.Placement,
                principal, client, key, now))
                return null;

            return new ServiceAccessTokenCandidate(registration,
                CryptographicServiceAccessTokenService.CreateCandidate(admission.Placement.RegistrationId));
        }
    }
}
