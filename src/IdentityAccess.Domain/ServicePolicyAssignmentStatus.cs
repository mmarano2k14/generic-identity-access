namespace IdentityAccess.Domain
{
    /// <summary>Explicit service assignment lifecycle. Revocation is terminal.</summary>
    public enum ServicePolicyAssignmentStatus
    {
        Pending = 1,
        Active = 2,
        Revoked = 3
    }
}
