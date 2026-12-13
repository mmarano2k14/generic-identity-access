using IdentityAccess.Application.Routing;
using IdentityAccess.Domain;

namespace IdentityAccess.Application.Storage
{
    /// <summary>Readback of one exact resource-scoped group membership. Not an authorization receipt.</summary>
    public sealed record ScopedGroupMembershipRecord(Guid GroupId, Guid TenantMembershipId, Guid UserId,
        Guid ResourceScopeId, int ScopeModelVersion);

    /// <summary>Native shared group definition available for resource-scoped assignment.</summary>
    public sealed record ScopedGroupRecord(Guid GroupId, string DisplayName, long Version);

    /// <summary>Additive structural assignment store. Authorization belongs to the administration boundary.</summary>
    public interface IScopedGroupMembershipStore
    {
        Task<IReadOnlyList<ScopedGroupRecord>> ListGroupsAsync(ResolvedDatabaseRoute route, TenantReference tenant,
            ApplicationKey application, int offset, int limit, CancellationToken cancellationToken);
        Task<bool> EnableScopedModeAsync(ResolvedDatabaseRoute route, GroupReference group,
            long expectedVersion, CancellationToken cancellationToken);
        Task<IReadOnlyList<ScopedGroupMembershipRecord>> ListAsync(ResolvedDatabaseRoute route,
            ResourceScopeReference scope, int offset, int limit, CancellationToken cancellationToken);
        Task<bool> AddAsync(ResolvedDatabaseRoute route, GroupReference group, Guid tenantMembershipId,
            ResourceScopeReference scope, long expectedGroupVersion, long expectedScopeVersion,
            int expectedScopeModelVersion, CancellationToken cancellationToken);
        Task<bool> RemoveAsync(ResolvedDatabaseRoute route, GroupReference group, Guid tenantMembershipId,
            ResourceScopeReference scope, CancellationToken cancellationToken);
    }
}
