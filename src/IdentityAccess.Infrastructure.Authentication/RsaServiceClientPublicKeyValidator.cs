using IdentityAccess.Application.Authentication;

namespace IdentityAccess.Infrastructure.Authentication
{
    /// <summary>Adapter to the existing canonical RSA public verification material implementation.</summary>
    internal sealed class RsaServiceClientPublicKeyValidator : IServiceClientPublicKeyValidator
    {
        public string ValidateAndGetFingerprint(ReadOnlySpan<byte> publicKeyDer) =>
            ServiceClientPublicKey.FromDer(publicKeyDer).PublicKeySha256;
    }
}
