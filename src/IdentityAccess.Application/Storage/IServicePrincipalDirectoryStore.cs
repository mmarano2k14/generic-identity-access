using IdentityAccess.Application.Routing;
using IdentityAccess.Domain;

namespace IdentityAccess.Application.Storage
{
    /// <summary>Internal scoped registration storage, not an authorization or authentication service.</summary>
    public interface IServicePrincipalDirectoryStore
    {
        /// <summary>Reads the exact service registration in the route's identity scope and application.</summary>
        Task<VersionedRecord<ServicePrincipal>?> GetAsync(ResolvedDatabaseRoute route,
            ServicePrincipalReference reference, CancellationToken cancellationToken);

        /// <summary>Reads a bounded window of registrations in the route's scope and application.</summary>
        Task<IReadOnlyList<VersionedRecord<ServicePrincipal>>> ListAsync(ResolvedDatabaseRoute route,
            int offset, int limit, CancellationToken cancellationToken);

        /// <summary>Creates pending registration metadata only.</summary>
        Task<VersionedRecord<ServicePrincipal>> CreateAsync(ResolvedDatabaseRoute route,
            ServicePrincipal registration, CancellationToken cancellationToken);

        /// <summary>Changes an observed status with an exact optimistic-concurrency version.</summary>
        Task<VersionedRecord<ServicePrincipal>> TransitionAsync(ResolvedDatabaseRoute route,
            ServicePrincipalReference reference, ServicePrincipalStatus expectedStatus, ServicePrincipalStatus nextStatus,
            long expectedVersion, CancellationToken cancellationToken);
    }
}
