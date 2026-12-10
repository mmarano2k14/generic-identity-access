using IdentityAccess.Application.Authentication;

namespace IdentityAccess.Infrastructure.PostgreSql.Directory
{
    /// <summary>
    /// Internal storage input, not cryptographic evidence or an authenticated actor.
    /// Trusted composition must supply this only from a verified assertion and the exact
    /// directory versions used for verification. Do not construct from HTTP input.
    /// </summary>
    internal sealed record ServiceAssertionReplayReservation(
        ServiceClientPlacement Placement,
        Guid KeyId,
        string PublicKeySha256,
        Guid AssertionId,
        DateTimeOffset IssuedAt,
        DateTimeOffset ExpiresAt,
        long PrincipalVersion,
        long ClientVersion,
        long KeyVersion);
}
