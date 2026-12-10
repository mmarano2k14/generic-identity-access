#if SERVICE_IDENTITY_NATIVE_QUALIFICATION
using IdentityAccess.Application.Authentication;
using IdentityAccess.Application.Routing;

namespace IdentityAccess.Tests.PostgreSql
{
    /// <summary>Test-only failure injection around a real durable token registration.</summary>
    internal sealed class ServiceAccessTokenNativeStoreGate(
        IServiceAccessTokenStore inner,
        Func<ResolvedDatabaseRoute, ServiceAccessTokenProfile, ServiceAccessTokenRegistration,
            string, CancellationToken, Task<bool>> issue) : IServiceAccessTokenStore
    {
        public Task<bool> TryIssueAsync(ResolvedDatabaseRoute route, ServiceAccessTokenProfile profile,
            ServiceAccessTokenRegistration registration, string tokenSha256, CancellationToken cancellationToken) =>
            issue(route, profile, registration, tokenSha256, cancellationToken);

        public Task<ServiceAccessTokenRegistration?> FindCurrentAsync(ResolvedDatabaseRoute route,
            ServiceAccessTokenProfile profile, ServiceClientPlacement placement, string tokenSha256,
            CancellationToken cancellationToken) =>
            inner.FindCurrentAsync(route, profile, placement, tokenSha256, cancellationToken);

        public Task<bool> TryRevokeAsync(ResolvedDatabaseRoute route, ServiceClientPlacement placement,
            Guid tokenId, CancellationToken cancellationToken) =>
            inner.TryRevokeAsync(route, placement, tokenId, cancellationToken);
    }
}
#endif
