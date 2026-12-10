namespace IdentityAccess.Domain
{
    /// <summary>
    /// Metadata pin for one registered public verification key. A fingerprint is not the key itself
    /// and cannot prove possession of the corresponding private key.
    /// </summary>
    public sealed class ServiceClientKeyRegistration
    {
        public Guid ClientRegistrationId { get; }
        public ServicePrincipalReference Principal { get; }
        public ApplicationKey Application { get; }
        public Guid KeyId { get; }
        public string PublicKeySha256 { get; }
        public DateTimeOffset NotBefore { get; }
        public DateTimeOffset ExpiresAt { get; }
        public ServiceClientKeyStatus Status { get; }

        public ServiceClientKeyRegistration(Guid clientRegistrationId, ServicePrincipalReference principal,
            ApplicationKey application, Guid keyId, string publicKeySha256,
            DateTimeOffset notBefore, DateTimeOffset expiresAt,
            ServiceClientKeyStatus status = ServiceClientKeyStatus.Pending)
        {
            ClientRegistrationId = ModelGuard.Identifier(clientRegistrationId, nameof(clientRegistrationId));
            KeyId = ModelGuard.Identifier(keyId, nameof(keyId));
            ArgumentNullException.ThrowIfNull(principal);
            ArgumentNullException.ThrowIfNull(application);
            ArgumentNullException.ThrowIfNull(publicKeySha256);
            if (publicKeySha256.Length != 64 ||
                publicKeySha256.Any(c => !((c >= '0' && c <= '9') || (c >= 'a' && c <= 'f'))))
                throw new ArgumentException("The public-key pin must be a lowercase SHA-256 digest.", nameof(publicKeySha256));
            if (expiresAt <= notBefore)
                throw new ArgumentOutOfRangeException(nameof(expiresAt), "Key expiry must follow its validity start.");

            Principal = principal;
            Application = application;
            PublicKeySha256 = publicKeySha256;
            NotBefore = notBefore.ToUniversalTime();
            ExpiresAt = expiresAt.ToUniversalTime();
            Status = ModelGuard.DefinedEnum(status, nameof(status));
        }
    }
}
