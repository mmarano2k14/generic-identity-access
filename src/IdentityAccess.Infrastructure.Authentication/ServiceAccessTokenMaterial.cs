namespace IdentityAccess.Infrastructure.Authentication
{
    /// <summary>
    /// Candidate opaque credential held only in server memory until an explicit issuance
    /// boundary confirms a durable registration. Do not log or serialize this object.
    /// </summary>
    internal sealed class ServiceAccessTokenMaterial
    {
        private readonly string bearer;
        internal ServiceAccessTokenLookup Lookup { get; }

        internal ServiceAccessTokenMaterial(string bearer, ServiceAccessTokenLookup lookup)
        {
            this.bearer = bearer;
            Lookup = lookup;
        }

        // Only the future committed issuance path may reveal this to a caller.
        internal string RevealBearer() => bearer;

        public override string ToString() => "ServiceAccessTokenMaterial [redacted]";
    }
}
