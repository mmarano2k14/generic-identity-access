using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using IdentityAccess.Application.Authentication;
using IdentityAccess.Domain;

namespace IdentityAccess.Infrastructure.Authentication
{
    /// <summary>
    /// Isolated private_key_jwt proof verification. Uses the existing trusted issuer and
    /// canonical registered RSA public material. No replay admission, token issuance,
    /// endpoint, routing decision or authenticated service context is provided.
    /// </summary>
    internal sealed class RsaServiceClientAssertionVerifier
    {
        internal const int MaximumAssertionLength = 8192;
        internal const int MaximumLifetimeSeconds = 120;

        private static readonly UTF8Encoding StrictUtf8 = new(false, true);
        private readonly string issuer;

        public RsaServiceClientAssertionVerifier(OidcOptions options)
        {
            ArgumentNullException.ThrowIfNull(options);
            issuer = options.Validate().CanonicalIssuer;
        }

        /// <summary>
        /// The placement, registration metadata, key bytes and time must come from
        /// trusted server composition. A non-null proof cannot be used as admission.
        /// </summary>
        public ServiceClientAssertionProof? Verify(string? assertion, ServiceClientPlacement placement,
            ServicePrincipal principal, ServiceClientRegistration client,
            ServiceClientKeyRegistration key, ReadOnlySpan<byte> publicKeyDer, DateTimeOffset now)
        {
            ArgumentNullException.ThrowIfNull(placement);
            ArgumentNullException.ThrowIfNull(principal);
            ArgumentNullException.ThrowIfNull(client);
            ArgumentNullException.ThrowIfNull(key);

            if (placement.RegistrationId != client.RegistrationId ||
                placement.Principal != client.Principal || placement.Application != client.Application ||
                !ServiceClientCredentialEligibility.IsEligible(principal, client, key, now))
                return null;

            if (string.IsNullOrEmpty(assertion) || assertion.Length > MaximumAssertionLength)
                return null;

            var parts = assertion.Split('.');
            if (parts.Length != 3 ||
                !TryDecodeCanonical(parts[0], out var headerBytes) ||
                !TryDecodeCanonical(parts[1], out var payloadBytes) ||
                !TryDecodeCanonical(parts[2], out var signature))
                return null;

            ServiceClientAssertionProof proof;
            try
            {
                using var header = ParseObject(headerBytes);
                var root = header.RootElement;
                if (!HasProperties(root, ["alg", "kid"], ["typ"]) ||
                    ReadString(root, "alg") != "RS256" ||
                    ReadString(root, "kid") != key.KeyId.ToString("N") ||
                    (root.TryGetProperty("typ", out _) && ReadString(root, "typ") != "JWT"))
                    return null;

                using var payload = ParseObject(payloadBytes);
                root = payload.RootElement;
                if (!HasProperties(root, ["iss", "sub", "aud", "iat", "exp", "jti"], ["nbf"]) ||
                    ReadString(root, "iss") != client.ClientId ||
                    ReadString(root, "sub") != client.ClientId ||
                    !HasExactAudience(root.GetProperty("aud")) ||
                    !TryReadTime(root, "iat", out var issuedAt) ||
                    !TryReadTime(root, "exp", out var expiresAt))
                    return null;

                if (issuedAt > now || expiresAt <= now || expiresAt <= issuedAt ||
                    expiresAt - issuedAt > TimeSpan.FromSeconds(MaximumLifetimeSeconds) ||
                    issuedAt < key.NotBefore || expiresAt > key.ExpiresAt)
                    return null;

                var notBefore = issuedAt;
                if (root.TryGetProperty("nbf", out _) &&
                    (!TryReadTime(root, "nbf", out notBefore) ||
                        notBefore < issuedAt || notBefore > now || notBefore >= expiresAt))
                    return null;

                var assertionId = ReadString(root, "jti");
                if (!Guid.TryParseExact(assertionId, "N", out var jti) ||
                    jti == Guid.Empty || assertionId != jti.ToString("N"))
                    return null;

                proof = new ServiceClientAssertionProof(placement, key.KeyId, key.PublicKeySha256,
                    jti, issuedAt, notBefore, expiresAt);
            }
            catch (JsonException)
            {
                return null;
            }
            catch (DecoderFallbackException)
            {
                return null;
            }
            catch (InvalidOperationException)
            {
                // Malformed escaped JSON strings must remain a controlled rejection.
                return null;
            }

            var publicKey = ServiceClientPublicKey.FromDer(publicKeyDer);
            if (!publicKey.Matches(key))
                throw new InvalidOperationException("Registered service public-key integrity mismatch.");

            using var rsa = RSA.Create();
            rsa.ImportSubjectPublicKeyInfo(publicKey.ExportDer(), out _);
            if (signature.Length != rsa.KeySize / 8)
                return null;

            bool signatureValid;
            try
            {
                signatureValid = rsa.VerifyData(Encoding.ASCII.GetBytes(parts[0] + "." + parts[1]),
                    signature, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            }
            catch (CryptographicException)
            {
                return null;
            }

            return signatureValid ? proof : null;
        }

        /// <summary>
        /// Reads an untrusted key-selection hint only. Never use this value as evidence
        /// of authentication; Verify independently rechecks the header and signature.
        /// </summary>
        internal static Guid? ReadKeyHint(string? assertion)
        {
            if (string.IsNullOrEmpty(assertion) || assertion.Length > MaximumAssertionLength)
                return null;

            var parts = assertion.Split('.');
            if (parts.Length != 3 ||
                !TryDecodeCanonical(parts[0], out var headerBytes) ||
                !TryDecodeCanonical(parts[1], out _) ||
                !TryDecodeCanonical(parts[2], out _))
                return null;

            try
            {
                using var header = ParseObject(headerBytes);
                var root = header.RootElement;
                if (!HasProperties(root, ["alg", "kid"], ["typ"]) ||
                    ReadString(root, "alg") != "RS256" ||
                    (root.TryGetProperty("typ", out _) && ReadString(root, "typ") != "JWT"))
                    return null;

                var hint = ReadString(root, "kid");
                return Guid.TryParseExact(hint, "N", out var keyId) && keyId != Guid.Empty &&
                    hint == keyId.ToString("N") ? keyId : null;
            }
            catch (JsonException)
            {
                return null;
            }
            catch (DecoderFallbackException)
            {
                return null;
            }
            catch (InvalidOperationException)
            {
                return null;
            }
        }

        private bool HasExactAudience(JsonElement audience)
        {
            if (audience.ValueKind == JsonValueKind.String)
                return audience.GetString() == issuer;

            return audience.ValueKind == JsonValueKind.Array && audience.GetArrayLength() == 1 &&
                audience[0].ValueKind == JsonValueKind.String && audience[0].GetString() == issuer;
        }

        private static bool TryDecodeCanonical(string encoded, out byte[] bytes) =>
            OidcBase64Url.TryDecode(encoded, out bytes) && OidcBase64Url.Encode(bytes) == encoded;

        private static JsonDocument ParseObject(byte[] bytes) =>
            JsonDocument.Parse(StrictUtf8.GetString(bytes), new JsonDocumentOptions
            {
                AllowTrailingCommas = false,
                CommentHandling = JsonCommentHandling.Disallow,
                MaxDepth = 4
            });

        private static bool HasProperties(JsonElement element, string[] required, string[] optional)
        {
            if (element.ValueKind != JsonValueKind.Object)
                return false;

            var observed = new HashSet<string>(StringComparer.Ordinal);
            foreach (var property in element.EnumerateObject())
            {
                if (!observed.Add(property.Name) ||
                    (!required.Contains(property.Name, StringComparer.Ordinal) &&
                        !optional.Contains(property.Name, StringComparer.Ordinal)))
                    return false;
            }

            return required.All(observed.Contains);
        }

        private static string? ReadString(JsonElement element, string name) =>
            element.TryGetProperty(name, out var property) && property.ValueKind == JsonValueKind.String
                ? property.GetString()
                : null;

        private static bool TryReadTime(JsonElement element, string name, out DateTimeOffset instant)
        {
            instant = default;
            if (!element.TryGetProperty(name, out var property) ||
                property.ValueKind != JsonValueKind.Number || !property.TryGetInt64(out var seconds))
                return false;

            try
            {
                instant = DateTimeOffset.FromUnixTimeSeconds(seconds);
                return true;
            }
            catch (ArgumentOutOfRangeException)
            {
                return false;
            }
        }
    }
}
