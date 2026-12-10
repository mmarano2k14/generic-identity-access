namespace IdentityAccess.Infrastructure.Authentication
{
    /// <summary>
    /// An untrusted routing hint plus the digest of a syntactically valid opaque bearer.
    /// Neither value is evidence of a registered token or permission.
    /// </summary>
    internal sealed record ServiceAccessTokenLookup(string ClientId, string TokenSha256)
    {
        public override string ToString() => "ServiceAccessTokenLookup [redacted]";
    }
}
