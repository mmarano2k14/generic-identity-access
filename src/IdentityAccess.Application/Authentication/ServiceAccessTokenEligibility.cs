using IdentityAccess.Application.Storage;
using IdentityAccess.Domain;

namespace IdentityAccess.Application.Authentication
{
    /// <summary>
    /// Necessary metadata eligibility checks only. Does not verify a bearer secret, find a
    /// token, establish persistence or revocation state, or authorize a resource.
    /// All current directory values and placement must be obtained by trusted composition.
    /// </summary>
    public static class ServiceAccessTokenEligibility
    {
        public static bool IsEligible(ServiceAccessTokenProfile profile, ServiceAccessTokenRegistration registration,
            ServiceClientPlacement currentPlacement, VersionedRecord<ServicePrincipal>? principal,
            VersionedRecord<ServiceClientRegistration>? client, VersionedRecord<ServiceClientKeyRegistration>? key,
            DateTimeOffset now)
        {
            ArgumentNullException.ThrowIfNull(profile);
            ArgumentNullException.ThrowIfNull(registration);
            ArgumentNullException.ThrowIfNull(currentPlacement);

            if (principal is null || client is null || key is null ||
                registration.TokenId == Guid.Empty || registration.AssertionId == Guid.Empty ||
                registration.KeyId == Guid.Empty || registration.InventoryRevision <= 0 ||
                !IsFingerprint(registration.InventorySha256) || !IsFingerprint(registration.PublicKeySha256) ||
                registration.Issuer != profile.Issuer || registration.Audience != profile.Audience ||
                registration.Placement != currentPlacement ||
                registration.PrincipalVersion <= 0 || registration.ClientVersion <= 0 || registration.KeyVersion <= 0 ||
                principal.Version != registration.PrincipalVersion || client.Version != registration.ClientVersion ||
                key.Version != registration.KeyVersion ||
                currentPlacement.RegistrationId != client.Value.RegistrationId ||
                currentPlacement.Principal != client.Value.Principal ||
                currentPlacement.Application != client.Value.Application ||
                registration.KeyId != key.Value.KeyId ||
                registration.PublicKeySha256 != key.Value.PublicKeySha256)
                return false;

            var issued = registration.IssuedAt;
            var expires = registration.ExpiresAt;
            if (!IsStorageTime(issued) || !IsStorageTime(expires) ||
                issued > now || expires <= now || expires <= issued ||
                expires - issued > TimeSpan.FromSeconds(profile.LifetimeSeconds) ||
                issued < key.Value.NotBefore || expires > key.Value.ExpiresAt)
                return false;

            return ServiceClientCredentialEligibility.IsEligible(principal.Value, client.Value, key.Value, now);
        }

        private static bool IsFingerprint(string? value) =>
            value is { Length: 64 } && value.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f');

        private static bool IsStorageTime(DateTimeOffset value) =>
            value.Offset == TimeSpan.Zero && value != DateTimeOffset.MinValue &&
            value != DateTimeOffset.MaxValue && value.Ticks % 10 == 0;
    }
}
