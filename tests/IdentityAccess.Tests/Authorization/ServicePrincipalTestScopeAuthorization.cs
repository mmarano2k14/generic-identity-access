using IdentityAccess.Application.Routing;
using IdentityAccess.Authorization;

namespace IdentityAccess.Tests.Authorization
{
    internal sealed class ServicePrincipalTestScopeAuthorization(IdentityAuthorizationResult result)
        : IRouteBoundIdentityScopeAuthorizationService
    {
        public IdentityScopeAuthorizationRequest? Request { get; private set; }
        public ResolvedDatabaseRoute? Route { get; private set; }
        public int Calls { get; private set; }

        public ValueTask<IdentityAuthorizationResult> AuthorizeOnRouteAsync(
            IdentityScopeAuthorizationRequest request, ResolvedDatabaseRoute route, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Calls++;
            Request = request;
            Route = route;
            return ValueTask.FromResult(result);
        }
    }
}
