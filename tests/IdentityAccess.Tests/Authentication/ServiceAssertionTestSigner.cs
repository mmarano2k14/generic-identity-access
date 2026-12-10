using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using IdentityAccess.Infrastructure.Authentication;

namespace IdentityAccess.Tests.Authentication
{
    /// <summary>Signs only locally generated test fixtures; no application credentials are used.</summary>
    internal static class ServiceAssertionTestSigner
    {
        internal static string Sign(RSA key, Guid keyId, string clientId, string issuer,
            Guid assertionId, DateTimeOffset issuedAt, DateTimeOffset notBefore, DateTimeOffset expiresAt)
        {
            var header = new Dictionary<string, object>
            {
                ["alg"] = "RS256", ["typ"] = "JWT", ["kid"] = keyId.ToString("N")
            };
            var claims = new Dictionary<string, object>
            {
                ["iss"] = clientId, ["sub"] = clientId, ["aud"] = issuer,
                ["jti"] = assertionId.ToString("N"), ["iat"] = issuedAt.ToUnixTimeSeconds(),
                ["nbf"] = notBefore.ToUnixTimeSeconds(), ["exp"] = expiresAt.ToUnixTimeSeconds()
            };
            var input = OidcBase64Url.Encode(JsonSerializer.SerializeToUtf8Bytes(header)) + "." +
                OidcBase64Url.Encode(JsonSerializer.SerializeToUtf8Bytes(claims));
            return input + "." + OidcBase64Url.Encode(key.SignData(Encoding.ASCII.GetBytes(input),
                HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1));
        }
    }
}
