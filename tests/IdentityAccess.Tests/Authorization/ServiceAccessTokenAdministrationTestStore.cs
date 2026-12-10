using IdentityAccess.Application.Authentication;
using IdentityAccess.Application.Routing;
using IdentityAccess.Application.Security;

namespace IdentityAccess.Tests.Authorization
{
    internal sealed class ServiceAccessTokenAdministrationTestStore : IServiceAccessTokenAdministrationStore
    {
        public int Reads { get; private set; }
        public int Writes { get; private set; }
        public ResolvedDatabaseRoute? Route { get; private set; }
        public ServiceClientPlacement? Placement { get; private set; }
        public Guid? TokenId { get; private set; }
        public ServiceTokenRevocationActor? Actor { get; private set; }
        public (int Offset, int Limit) Page { get; private set; }
        public ServiceAccessTokenAdministrationRecord? Record { get; set; }
        public IReadOnlyList<ServiceAccessTokenAdministrationRecord> Records { get; set; } = [];
        public Exception? MutationFailure { get; set; }

        public Task<ServiceAccessTokenAdministrationRecord?> GetAsync(ResolvedDatabaseRoute route,
            ServiceClientPlacement placement, Guid tokenId, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Reads++;
            Route = route;
            Placement = placement;
            TokenId = tokenId;
            return Task.FromResult(Record);
        }

        public Task<IReadOnlyList<ServiceAccessTokenAdministrationRecord>> ListAsync(ResolvedDatabaseRoute route,
            ServiceClientPlacement placement, int offset, int limit, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Reads++;
            Route = route;
            Placement = placement;
            Page = (offset, limit);
            return Task.FromResult(Records);
        }

        public Task<ServiceAccessTokenAdministrationRecord?> TryRevokeGovernedAsync(ResolvedDatabaseRoute route,
            ServiceClientPlacement placement, Guid tokenId, ServiceTokenRevocationActor actor,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Writes++;
            Route = route;
            Placement = placement;
            TokenId = tokenId;
            Actor = actor;
            if (MutationFailure is { } failure)
                throw failure;
            return Task.FromResult(Record);
        }
    }
}
