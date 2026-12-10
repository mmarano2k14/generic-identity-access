namespace IdentityAccess.Application.Authentication
{
    /// <summary>
    /// Safe retained token lifecycle metadata for authorized administration.
    /// A non-revoked registration is not proof of current authentication eligibility.
    /// No bearer, digest, assertion, fingerprint or connection data is exposed.
    /// </summary>
    public sealed record ServiceAccessTokenAdministrationRecord
    {
        public Guid TokenId { get; }
        public ServiceClientPlacement Placement { get; }
        public Guid KeyId { get; }
        public DateTimeOffset IssuedAt { get; }
        public DateTimeOffset ExpiresAt { get; }
        public DateTimeOffset? RevokedAt { get; }

        public ServiceAccessTokenAdministrationRecord(Guid tokenId, ServiceClientPlacement placement,
            Guid keyId, DateTimeOffset issuedAt, DateTimeOffset expiresAt, DateTimeOffset? revokedAt)
        {
            ArgumentNullException.ThrowIfNull(placement);
            if (tokenId == Guid.Empty || keyId == Guid.Empty)
                throw new ArgumentException("Nonempty token and key identifiers are required.");
            if (!IsStorageTime(issuedAt) || !IsStorageTime(expiresAt) || expiresAt <= issuedAt ||
                expiresAt - issuedAt > TimeSpan.FromSeconds(300) ||
                (revokedAt is { } revoked && (!IsStorageTime(revoked) || revoked < issuedAt)))
                throw new ArgumentException("Invalid service token lifecycle timestamps.");

            TokenId = tokenId;
            Placement = placement;
            KeyId = keyId;
            IssuedAt = issuedAt;
            ExpiresAt = expiresAt;
            RevokedAt = revokedAt;
        }

        private static bool IsStorageTime(DateTimeOffset value) =>
            value.Offset == TimeSpan.Zero && value != DateTimeOffset.MinValue &&
            value != DateTimeOffset.MaxValue && value.Ticks % 10 == 0;

        public override string ToString() => "ServiceAccessTokenAdministrationRecord [identifier-only lifecycle metadata]";
    }
}
