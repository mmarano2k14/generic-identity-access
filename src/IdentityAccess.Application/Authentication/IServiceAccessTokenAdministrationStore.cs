using IdentityAccess.Application.Routing;
using IdentityAccess.Application.Security;

namespace IdentityAccess.Application.Authentication
{
    /// <summary>
    /// Server-only retained token metadata and governed terminal revocation.
    /// Distinct from bearer lookup/issuance. Callers must establish human authority.
    /// A successful revocation must include exact transactionally committed actor evidence.
    /// Null indicates no matching unrevoked token; storage and uncertain commit failures propagate.
    /// </summary>
    public interface IServiceAccessTokenAdministrationStore
    {
        Task<ServiceAccessTokenAdministrationRecord?> GetAsync(ResolvedDatabaseRoute route,
            ServiceClientPlacement placement, Guid tokenId, CancellationToken cancellationToken);

        Task<IReadOnlyList<ServiceAccessTokenAdministrationRecord>> ListAsync(ResolvedDatabaseRoute route,
            ServiceClientPlacement placement, int offset, int limit, CancellationToken cancellationToken);

        Task<ServiceAccessTokenAdministrationRecord?> TryRevokeGovernedAsync(ResolvedDatabaseRoute route,
            ServiceClientPlacement placement, Guid tokenId, ServiceTokenRevocationActor actor,
            CancellationToken cancellationToken);
    }
}
