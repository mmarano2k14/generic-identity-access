namespace IdentityAccess.Infrastructure.Authentication
{
    /// <summary>
    /// Internal result of confirmed service-token issuance. The credential is deliberately
    /// excluded from the public serialization surface and string representation.
    /// Only a future explicit, protected protocol response may reveal the bearer.
    /// </summary>
    internal sealed class IssuedServiceAccessToken(
        Guid tokenId, DateTimeOffset expiresAt, ServiceAccessTokenMaterial material)
    {
        internal Guid TokenId { get; } = tokenId;
        internal DateTimeOffset ExpiresAt { get; } = expiresAt;
        internal string RevealBearer() => material.RevealBearer();

        public override string ToString() => "IssuedServiceAccessToken [redacted]";
    }
}
