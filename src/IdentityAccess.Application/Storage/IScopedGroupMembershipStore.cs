using IdentityAccess.Application.Routing;
using IdentityAccess.Domain;

namespace IdentityAccess.Application.Storage
{
    /// <summary>Additive structural assignment store. Authorization belongs to the administration boundary.</summary>
    public interface IScopedGroupMembershipStore
    {
        Task<IReadOnlyList<ScopedGroupRecord>> ListGroupsAsync(ResolvedDatabaseRoute route, TenantReference tenant,
            ApplicationKey application, int offset, int limit, CancellationToken cancellationToken);
        Task<bool> IsScopedModeAsync(ResolvedDatabaseRoute route, GroupReference group, CancellationToken cancellationToken);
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
