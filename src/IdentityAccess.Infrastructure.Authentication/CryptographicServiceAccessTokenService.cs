using System.Security.Cryptography;
using System.Text;

namespace IdentityAccess.Infrastructure.Authentication
{
    /// <summary>
    /// Candidate opaque service-token material. Platform cryptographic RNG and SHA-256,
    /// separate wire namespace from JWT and human session credentials.
    /// Parsing is syntax only; it does not authenticate or resolve an identity.
    /// </summary>
    internal static class CryptographicServiceAccessTokenService
    {
        private const string Prefix = "sat1_";
        private const int ClientIdLength = 32;
        private const int SecretLength = 32;
        private const int EncodedSecretLength = 43;
        private const int SeparatorIndex = 5 + ClientIdLength;
        internal const int WireLength = SeparatorIndex + 1 + EncodedSecretLength;

        internal static ServiceAccessTokenMaterial CreateCandidate(Guid clientRegistrationId)
        {
            if (clientRegistrationId == Guid.Empty)
                throw new ArgumentException("A service client registration is required.", nameof(clientRegistrationId));

            var secret = RandomNumberGenerator.GetBytes(SecretLength);
            try
            {
                var bearer = Prefix + clientRegistrationId.ToString("N") + "." + OidcBase64Url.Encode(secret);
                var lookup = ReadLookup(bearer)
                    ?? throw new InvalidOperationException("Generated service token violates its profile.");
                return new ServiceAccessTokenMaterial(bearer, lookup);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(secret);
            }
        }

        internal static ServiceAccessTokenLookup? ReadLookup(string? bearer)
        {
            if (bearer is null || bearer.Length != WireLength ||
                !bearer.StartsWith(Prefix, StringComparison.Ordinal) || bearer[SeparatorIndex] != '.')
                return null;

            var registration = bearer.Substring(Prefix.Length, ClientIdLength);
            if (!Guid.TryParseExact(registration, "N", out var registrationId) ||
                registrationId == Guid.Empty || registration != registrationId.ToString("N"))
                return null;

            var encodedSecret = bearer[(SeparatorIndex + 1)..];
            if (!OidcBase64Url.TryDecode(encodedSecret, out var secret))
                return null;

            try
            {
                if (secret.Length != SecretLength || OidcBase64Url.Encode(secret) != encodedSecret)
                    return null;

                var ascii = Encoding.ASCII.GetBytes(bearer);
                try
                {
                    return new ServiceAccessTokenLookup("svc-" + registration,
                        Convert.ToHexString(SHA256.HashData(ascii)).ToLowerInvariant());
                }
                finally
                {
                    CryptographicOperations.ZeroMemory(ascii);
                }
            }
            finally
            {
                CryptographicOperations.ZeroMemory(secret);
            }
        }
    }
}
