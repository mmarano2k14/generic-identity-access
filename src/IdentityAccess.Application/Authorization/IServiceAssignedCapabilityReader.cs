using IdentityAccess.Application.Routing;
using IdentityAccess.Domain;

namespace IdentityAccess.Application.Authorization
{
    /// <summary>
    /// Trusted current-state projection boundary for explicit non-human assignments.
    /// Implementations must validate active principal, tenant, assignment, resource and published
    /// policy/model state in the exact routed database. No user memberships or human group
    /// grants participate. No implicit descendant or tenant-to-resource expansion is allowed.
    /// A successful read is not a credential validation or permission decision.
    /// </summary>
    public interface IServiceAssignedCapabilityReader
    {
        Task<IReadOnlyList<AssignedServiceCapabilityGrant>> ListAsync(ResolvedDatabaseRoute route,
            ServicePrincipalReference principal, TenantReference tenant, ApplicationKey application,
            ApplicationSecurityModelReference model, ResourceScopeReference? targetScope,
            CancellationToken cancellationToken);
    }
}
