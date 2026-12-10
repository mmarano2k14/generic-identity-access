using IdentityAccess.Application.Authorization;
using IdentityAccess.Application.Routing;
using IdentityAccess.Domain;

namespace IdentityAccess.Tests.Authorization
{
    internal sealed class ServicePrincipalTestGrantReader(IReadOnlyList<AssignedIdentityScopeCapabilityGrant> grants)
        : IIdentityScopeAssignedCapabilityReader
    {
        public ResolvedDatabaseRoute? Route { get; private set; }

        public Task<IReadOnlyList<AssignedIdentityScopeCapabilityGrant>> ListAsync(
            ResolvedDatabaseRoute route, Guid identityScopeId, SubjectReference subject,
            ApplicationKey application, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Route = route;
            return Task.FromResult(grants);
        }
    }
}
