using IdentityAccess.Application.Routing;

namespace IdentityAccess.Application.Authentication
{
    /// <summary>
    /// Server-only replay consumption boundary. A successful commit is necessary but not
    /// sufficient for service authentication. A failure or uncertain commit must never
    /// become admission. The caller supplies the previously resolved immutable route.
    /// </summary>
    public interface IServiceAssertionReplayStore
    {
        Task<bool> TryConsumeAsync(ResolvedDatabaseRoute route,
            ServiceAssertionReplayReservation reservation, CancellationToken cancellationToken);
    }
}
