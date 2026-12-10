using System.Security.Cryptography;
using IdentityAccess.Domain;

namespace IdentityAccess.Infrastructure.Authentication
{
    /// <summary>
    /// Validated public verification material for a future service client. Imports only canonical
    /// DER SubjectPublicKeyInfo using the platform RSA provider. Does not verify JWTs or grant access.
    /// </summary>
    internal sealed class ServiceClientPublicKey
    {
        private const int MaximumEncodedLength = 1024;
        private readonly byte[] canonicalDer;

        public string Algorithm => "RS256";
        public int KeySize { get; }
        public string PublicKeySha256 { get; }

        private ServiceClientPublicKey(byte[] canonicalDer, int keySize)
        {
            this.canonicalDer = canonicalDer;
            KeySize = keySize;
            PublicKeySha256 = Convert.ToHexString(SHA256.HashData(canonicalDer)).ToLowerInvariant();
        }

        public static ServiceClientPublicKey FromDer(ReadOnlySpan<byte> encoded)
        {
            if (encoded.IsEmpty || encoded.Length > MaximumEncodedLength)
                throw new ArgumentException("Invalid public key encoding length.", nameof(encoded));

            using var rsa = RSA.Create();
            try
            {
                rsa.ImportSubjectPublicKeyInfo(encoded, out var consumed);
                if (consumed != encoded.Length ||
                    rsa.KeySize is not (2048 or 3072 or 4096))
                    throw new ArgumentException("Unsupported public key encoding or size.", nameof(encoded));

                var parameters = rsa.ExportParameters(false);
                if (parameters.Exponent is not [1, 0, 1])
                    throw new ArgumentException("Unsupported RSA public exponent.", nameof(encoded));

                var canonical = rsa.ExportSubjectPublicKeyInfo();
                if (!encoded.SequenceEqual(canonical))
                    throw new ArgumentException("A canonical DER public key is required.", nameof(encoded));

                return new ServiceClientPublicKey(canonical, rsa.KeySize);
            }
            catch (CryptographicException)
            {
                throw new ArgumentException("Invalid RSA public verification material.", nameof(encoded));
            }
        }

        public byte[] ExportDer() => (byte[])canonicalDer.Clone();

        public bool Matches(ServiceClientKeyRegistration registration)
        {
            ArgumentNullException.ThrowIfNull(registration);
            return string.Equals(PublicKeySha256, registration.PublicKeySha256, StringComparison.Ordinal);
        }
    }
}
