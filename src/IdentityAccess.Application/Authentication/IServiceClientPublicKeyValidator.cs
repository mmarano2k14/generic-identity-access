namespace IdentityAccess.Application.Authentication
{
    /// <summary>Server-owned public verification material validator. No private key or authentication result.</summary>
    public interface IServiceClientPublicKeyValidator
    {
        /// <summary>Validates the accepted canonical public-key profile and returns its lowercase SHA-256 pin.</summary>
        string ValidateAndGetFingerprint(ReadOnlySpan<byte> publicKeyDer);
    }
}
