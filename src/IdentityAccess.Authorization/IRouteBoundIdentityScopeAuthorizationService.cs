using IdentityAccess.Application.Routing;

namespace IdentityAccess.Authorization
{
    /// <summary>
    /// Evaluates current identity-scope grants on an operation's already resolved server-side route.
    /// The route must originate from the trusted resolver, never from a request payload.
    /// </summary>
    public interface IRouteBoundIdentityScopeAuthorizationService
    {
        /// <summary>Uses the existing scope-grant evaluator without resolving another placement.</summary>
        ValueTask<IdentityAuthorizationResult> AuthorizeOnRouteAsync(
            IdentityScopeAuthorizationRequest request, ResolvedDatabaseRoute route,
            CancellationToken cancellationToken);
    }
}
