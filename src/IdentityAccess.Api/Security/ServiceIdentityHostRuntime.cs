using IdentityAccess.Application.Routing;
using IdentityAccess.Infrastructure.Authentication;

namespace IdentityAccess.Api.Security
{
    /// <summary>
    /// Prepared internal composition. No transport endpoints are mapped by this milestone.
    /// Operations continue to enforce their own authentication and authorization.
    /// </summary>
    internal sealed class ServiceIdentityHostRuntime
    {
        private readonly IReadOnlyDictionary<DatabaseRouteRequest, ServiceIdentityAdministration> administration;
        internal ServiceAccessTokenService Authentication { get; }
        internal ServiceOperationAuthorizationGate Authorization { get; }

        internal ServiceIdentityHostRuntime(ServiceAccessTokenService authentication,
            ServiceOperationAuthorizationGate authorization, IEnumerable<ServiceIdentityAdministration> administration)
        {
            Authentication = authentication ?? throw new ArgumentNullException(nameof(authentication));
            Authorization = authorization ?? throw new ArgumentNullException(nameof(authorization));
            this.administration = administration.ToDictionary(item => item.Request);
        }

        internal ServiceIdentityAdministration? FindAdministration(DatabaseRouteRequest request) =>
            administration.TryGetValue(request, out var operations) ? operations : null;
    }
}
