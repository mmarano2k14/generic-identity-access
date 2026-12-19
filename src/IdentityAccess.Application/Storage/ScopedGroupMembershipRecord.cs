namespace IdentityAccess.Application.Storage
{
    /// <summary>Readback of an exact resource assignment; not an authorization receipt.</summary>
    public sealed record ScopedGroupMembershipRecord(Guid GroupId, Guid TenantMembershipId, Guid UserId,
        Guid ResourceScopeId, int ScopeModelVersion);
}
