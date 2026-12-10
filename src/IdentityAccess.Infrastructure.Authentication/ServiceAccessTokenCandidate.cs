using IdentityAccess.Application.Authentication;

namespace IdentityAccess.Infrastructure.Authentication
{
    /// <summary>
    /// In-memory issuance candidate. There is no access token until the future durable
    /// issuance transaction is confirmed. No public response or authenticated actor.
    /// </summary>
    internal sealed class ServiceAccessTokenCandidate(
        ServiceAccessTokenRegistration registration, ServiceAccessTokenMaterial material)
    {
        internal ServiceAccessTokenRegistration Registration { get; } = registration;
        internal ServiceAccessTokenMaterial Material { get; } = material;

        public override string ToString() => "ServiceAccessTokenCandidate [not issued]";
    }
}
