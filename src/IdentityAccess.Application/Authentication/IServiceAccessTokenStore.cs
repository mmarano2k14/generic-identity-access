using IdentityAccess.Application.Routing;

namespace IdentityAccess.Application.Authentication
{
    /// <summary>
    /// Server-only persistent token authority. No bearer is accepted or returned.
    /// Only trusted composition may supply a prepared registration, current placement,
    /// and the digest of a locally generated or parsed bearer. Neither this interface
    /// nor a storage result grants permission or establishes a public protocol.
    /// </summary>
    public interface IServiceAccessTokenStore
    {
        Task<bool> TryIssueAsync(ResolvedDatabaseRoute route, ServiceAccessTokenProfile profile,
            ServiceAccessTokenRegistration registration, string tokenSha256, CancellationToken cancellationToken);

        Task<ServiceAccessTokenRegistration?> FindCurrentAsync(ResolvedDatabaseRoute route,
            ServiceAccessTokenProfile profile, ServiceClientPlacement placement, string tokenSha256,
            CancellationToken cancellationToken);

        /// <summary>Internal token-specific transition only; not an administrative authorization decision.</summary>
        Task<bool> TryRevokeAsync(ResolvedDatabaseRoute route, ServiceClientPlacement placement,
            Guid tokenId, CancellationToken cancellationToken);
    }
}
