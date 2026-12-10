#if SERVICE_IDENTITY_NATIVE_QUALIFICATION
using IdentityAccess.Application.Authentication;
using IdentityAccess.Application.Routing;

namespace IdentityAccess.Tests.PostgreSql
{
    /// <summary>Test-only injection at the boundary between verified proof and durable consumption.</summary>
    internal sealed class ServiceAuthenticationNativeReplayGate(
        Func<ResolvedDatabaseRoute, ServiceAssertionReplayReservation, CancellationToken, Task<bool>> consume)
        : IServiceAssertionReplayStore
    {
        public Task<bool> TryConsumeAsync(ResolvedDatabaseRoute route,
            ServiceAssertionReplayReservation reservation, CancellationToken cancellationToken) =>
            consume(route, reservation, cancellationToken);
    }
}
#endif
