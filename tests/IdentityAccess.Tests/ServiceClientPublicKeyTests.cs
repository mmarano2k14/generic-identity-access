using System.Security.Cryptography;
using IdentityAccess.Domain;
using IdentityAccess.Infrastructure.Authentication;

namespace IdentityAccess.Tests
{
    public sealed class ServiceClientPublicKeyTests
    {
        [Fact]
        public void CanonicalRsaPublicKeyHasStableFingerprintAndDefensiveCopies()
        {
            using var rsa = RSA.Create(2048);
            var original = rsa.ExportSubjectPublicKeyInfo();
            var input = (byte[])original.Clone();
            var key = ServiceClientPublicKey.FromDer(input);
            var fingerprint = Convert.ToHexString(SHA256.HashData(original)).ToLowerInvariant();

            Assert.Equal("RS256", key.Algorithm);
            Assert.Equal(2048, key.KeySize);
            Assert.Equal(fingerprint, key.PublicKeySha256);
            Assert.Equal(original, key.ExportDer());

            input[0] ^= 1;
            var exported = key.ExportDer();
            exported[0] ^= 1;
            Assert.Equal(original, key.ExportDer());

            var start = new DateTimeOffset(2026, 12, 10, 0, 0, 0, TimeSpan.Zero);
            var principal = new ServicePrincipalReference(Guid.NewGuid(), Guid.NewGuid());
            var registration = new ServiceClientKeyRegistration(Guid.NewGuid(), principal,
                new ApplicationKey("example-worker"), Guid.NewGuid(), fingerprint, start, start.AddDays(1));
            Assert.True(key.Matches(registration));
            var different = new ServiceClientKeyRegistration(registration.ClientRegistrationId, principal,
                registration.Application, registration.KeyId, new string(fingerprint[0] == 'a' ? 'b' : 'a', 64),
                start, start.AddDays(1));
            Assert.False(key.Matches(different));
        }

        [Fact]
        public void WeakRsaKeyIsRejected()
        {
            using var rsa = RSA.Create(1024);
            Assert.Throws<ArgumentException>(() => ServiceClientPublicKey.FromDer(rsa.ExportSubjectPublicKeyInfo()));
        }

        [Fact]
        public void PrivateKeyEncodingAndNonSpkiEncodingAreRejected()
        {
            using var rsa = RSA.Create(1024);
            var privateDer = rsa.ExportPkcs8PrivateKey();
            try
            {
                Assert.Throws<ArgumentException>(() => ServiceClientPublicKey.FromDer(privateDer));
                Assert.Throws<ArgumentException>(() => ServiceClientPublicKey.FromDer(rsa.ExportRSAPublicKey()));
            }
            finally
            {
                CryptographicOperations.ZeroMemory(privateDer);
            }
        }

        [Fact]
        public void OtherKeyAlgorithmIsRejected()
        {
            using var ec = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            Assert.Throws<ArgumentException>(() => ServiceClientPublicKey.FromDer(ec.ExportSubjectPublicKeyInfo()));
        }

        [Fact]
        public void TrailingBytesAreRejected()
        {
            using var rsa = RSA.Create(2048);
            var valid = rsa.ExportSubjectPublicKeyInfo();
            var extended = new byte[valid.Length + 1];
            valid.CopyTo(extended, 0);
            Assert.Throws<ArgumentException>(() => ServiceClientPublicKey.FromDer(extended));
        }

        [Fact]
        public void InvalidOrOversizedPublicKeyEncodingIsRejected()
        {
            Assert.Throws<ArgumentException>(() => ServiceClientPublicKey.FromDer(Array.Empty<byte>()));
            Assert.Throws<ArgumentException>(() => ServiceClientPublicKey.FromDer(new byte[] { 1, 2, 3 }));
            Assert.Throws<ArgumentException>(() => ServiceClientPublicKey.FromDer(new byte[1025]));
        }
    }
}
