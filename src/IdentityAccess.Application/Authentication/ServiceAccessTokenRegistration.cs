namespace IdentityAccess.Application.Authentication
{
    /// <summary>
    /// Server-only metadata for a candidate service access-token registration.
    /// Does not contain the bearer secret, human subject, session, or permission.
    /// Constructing this record does not establish issuance, persistence or authentication.
    /// </summary>
    public sealed record ServiceAccessTokenRegistration(
        Guid TokenId,
        string Issuer,
        string Audience,
        ServiceClientPlacement Placement,
        Guid AssertionId,
        Guid KeyId,
        string PublicKeySha256,
        long InventoryRevision,
        string InventorySha256,
        long PrincipalVersion,
        long ClientVersion,
        long KeyVersion,
        DateTimeOffset IssuedAt,
        DateTimeOffset ExpiresAt)
    {
        public override string ToString() => "ServiceAccessTokenRegistration [server-only metadata]";
    }
}
