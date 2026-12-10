using IdentityAccess.Domain;

namespace IdentityAccess.Application.Authentication
{
    /// <summary>
    /// Server-owned candidate policy for service access tokens, distinct from human OIDC.
    /// A configured audience is not an authorization grant.
    /// </summary>
    public sealed class ServiceAccessTokenProfile
    {
        public const string DefaultAudience = "identity-access-service-api";
        public const int DefaultLifetimeSeconds = 300;

        public string Issuer { get; }
        public string Audience { get; }
        public int LifetimeSeconds { get; }

        public ServiceAccessTokenProfile(OidcOptions humanOidc, string audience = DefaultAudience,
            int lifetimeSeconds = DefaultLifetimeSeconds)
        {
            ArgumentNullException.ThrowIfNull(humanOidc);
            Issuer = humanOidc.Validate().CanonicalIssuer;
            Audience = new ApplicationKey(audience).Value;
            if (string.Equals(Audience, humanOidc.AccessTokenAudience, StringComparison.Ordinal))
                throw new ArgumentException("Service and human access-token audiences must be distinct.", nameof(audience));
            if (lifetimeSeconds is < 30 or > DefaultLifetimeSeconds)
                throw new ArgumentOutOfRangeException(nameof(lifetimeSeconds));
            LifetimeSeconds = lifetimeSeconds;
        }
    }
}
