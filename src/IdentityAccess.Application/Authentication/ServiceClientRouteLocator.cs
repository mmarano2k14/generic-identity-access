using IdentityAccess.Application.Routing;

namespace IdentityAccess.Application.Authentication
{
    /// <summary>
    /// Resolves one logical client placement through the existing trusted database resolver.
    /// A returned route is not proof that the service is authenticated or currently active.
    /// </summary>
    public sealed class ServiceClientRouteLocator(IServiceClientPlacementRegistry placements,
        IDatabaseRouteResolver routes)
    {
        public async ValueTask<(ServiceClientPlacement Placement, ResolvedDatabaseRoute Route)?> LocateAsync(
            string clientId, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!placements.TryGet(clientId, out var placement))
                return null;

            if (!string.Equals(clientId, placement.ClientId, StringComparison.Ordinal))
                throw new InvalidOperationException("Service client placement provenance mismatch.");

            var request = new DatabaseRouteRequest(placement.Application, placement.Principal.IdentityScopeId);
            var route = await routes.ResolveAsync(request, cancellationToken).ConfigureAwait(false);
            if (route.Request != request)
                throw new InvalidOperationException("Service client database route provenance mismatch.");

            return (placement, route);
        }
    }
}
