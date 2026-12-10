using IdentityAccess.Application.Routing;
using IdentityAccess.Domain;

namespace IdentityAccess.Application.Storage
{
    /// <summary>
    /// Server-only persistence boundary for explicit service policy assignments.
    /// Coordinates and mutation methods are not administrative authorization.
    /// A future governed wrapper must establish actor, tenant/resource ownership and permission.
    /// </summary>
    public interface IServicePolicyAssignmentStore
    {
        Task<VersionedRecord<ServicePolicyAssignmentRegistration>?> GetAsync(ResolvedDatabaseRoute route,
            ServicePolicyAssignment assignment, CancellationToken cancellationToken);

        /// <summary>Lists retained assignments for one exact principal, tenant and application, including revoked records.</summary>
        Task<IReadOnlyList<VersionedRecord<ServicePolicyAssignmentRegistration>>> ListAsync(
            ResolvedDatabaseRoute route, ServicePrincipalReference principal, TenantReference tenant,
            ApplicationKey application, int offset, int limit, CancellationToken cancellationToken);

        Task<long> CreateAsync(ResolvedDatabaseRoute route, ServicePolicyAssignment assignment,
            CancellationToken cancellationToken);

        Task<long> TransitionAsync(ResolvedDatabaseRoute route, ServicePolicyAssignment assignment,
            ServicePolicyAssignmentStatus expectedStatus, ServicePolicyAssignmentStatus nextStatus,
            long expectedVersion, CancellationToken cancellationToken);
    }
}
