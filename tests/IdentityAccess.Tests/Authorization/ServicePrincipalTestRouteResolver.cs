using IdentityAccess.Application.Routing;

namespace IdentityAccess.Tests.Authorization
{
    internal sealed class ServicePrincipalTestRouteResolver(ResolvedDatabaseRoute route) : IDatabaseRouteResolver
    {
        public DatabaseRouteRequest? Request { get; private set; }

        public ValueTask<ResolvedDatabaseRoute> ResolveAsync(DatabaseRouteRequest request,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Request = request;
            return ValueTask.FromResult(route);
        }
    }
}
