namespace IdentityAccess.Domain
{
    /// <summary>Public verification-key registration status; revocation is terminal in the future lifecycle service.</summary>
    public enum ServiceClientKeyStatus
    {
        Pending = 1,
        Active = 2,
        Revoked = 3
    }
}
