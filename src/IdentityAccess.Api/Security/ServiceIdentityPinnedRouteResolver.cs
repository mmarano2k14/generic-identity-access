using IdentityAccess.Application.Routing;

namespace IdentityAccess.Api.Security
{
    /// <summary>
    /// The service host uses only its preflight-verified route snapshots. Every operation
    /// checks the current trusted route resolver for drift; changing placement requires
    /// a new host preparation. This does not fence already in-flight operations.
    /// </summary>
    internal sealed class ServiceIdentityPinnedRouteResolver : IDatabaseRouteResolver
    {
        private readonly IDatabaseRouteResolver inner;
        private readonly IReadOnlyDictionary<DatabaseRouteRequest, ResolvedDatabaseRoute> pinned;

        internal ServiceIdentityPinnedRouteResolver(IDatabaseRouteResolver inner,
            IEnumerable<ResolvedDatabaseRoute> routes)
        {
            this.inner = inner ?? throw new ArgumentNullException(nameof(inner));
            ArgumentNullException.ThrowIfNull(routes);
            pinned = routes.ToDictionary(route => route.Request);
        }

        public async ValueTask<ResolvedDatabaseRoute> ResolveAsync(DatabaseRouteRequest request,
            CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(request);
            cancellationToken.ThrowIfCancellationRequested();
            if (!pinned.TryGetValue(request, out var expected))
                throw new InvalidOperationException("Service identity route was not prepared.");

            var current = await inner.ResolveAsync(request, cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            if (current.Request != expected.Request ||
                current.DestinationKey != expected.DestinationKey ||
                current.ConnectionSecretReference != expected.ConnectionSecretReference ||
                current.ConfigurationRevision != expected.ConfigurationRevision ||
                current.RouteVersion != expected.RouteVersion)
                throw new InvalidOperationException("Service identity route changed after preparation.");

            return expected;
        }
    }
}
