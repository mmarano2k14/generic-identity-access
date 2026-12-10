namespace IdentityAccess.Application.Authentication
{
    /// <summary>
    /// Server-only storage input, not proof of identity or an authenticated actor.
    /// Trusted composition supplies it from a verified assertion and exact observed
    /// directory versions. Never bind this contract to an HTTP request.
    /// </summary>
    public sealed record ServiceAssertionReplayReservation(
        ServiceClientPlacement Placement,
        Guid KeyId,
        string PublicKeySha256,
        Guid AssertionId,
        DateTimeOffset IssuedAt,
        DateTimeOffset ExpiresAt,
        long PrincipalVersion,
        long ClientVersion,
        long KeyVersion,
        DateTimeOffset? NotBefore = null)
    {
        public DateTimeOffset EffectiveNotBefore => NotBefore ?? IssuedAt;
    }
}
