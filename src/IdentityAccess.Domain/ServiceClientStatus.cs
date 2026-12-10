namespace IdentityAccess.Domain
{
    /// <summary>Administrative status of a confidential service client; not proof of authentication.</summary>
    public enum ServiceClientStatus
    {
        Pending = 1,
        Active = 2,
        Suspended = 3,
        Retired = 4
    }
}
