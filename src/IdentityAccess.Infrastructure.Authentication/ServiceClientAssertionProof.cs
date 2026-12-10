using IdentityAccess.Application.Authentication;

namespace IdentityAccess.Infrastructure.Authentication
{
    /// <summary>
    /// Internal evidence of one signed assertion against supplied registration metadata.
    /// Not an authenticated service context: current-state admission and durable replay
    /// consumption are still required. Never serialize as an access token or audit credential.
    /// </summary>
    internal sealed record ServiceClientAssertionProof(
        ServiceClientPlacement Placement,
        Guid KeyId,
        string PublicKeySha256,
        Guid AssertionId,
        DateTimeOffset IssuedAt,
        DateTimeOffset NotBefore,
        DateTimeOffset ExpiresAt);
}
