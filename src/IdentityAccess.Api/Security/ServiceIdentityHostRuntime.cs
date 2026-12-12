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
        internal IReadOnlyDictionary<Guid, ServiceOperationMandate> Mandates { get; }
        internal ServiceOperationMandateRegistry? Registry { get; }

        internal ServiceIdentityHostRuntime(ServiceAccessTokenService authentication,
            ServiceOperationAuthorizationGate authorization, IEnumerable<ServiceIdentityAdministration> administration,
            IEnumerable<ServiceOperationMandate>? mandates = null, ServiceOperationMandateRegistry? registry = null)
        {
            Authentication = authentication ?? throw new ArgumentNullException(nameof(authentication));
            Authorization = authorization ?? throw new ArgumentNullException(nameof(authorization));
            this.administration = administration.ToDictionary(item => item.Request);
            Registry = registry;
            Mandates = new System.Collections.ObjectModel.ReadOnlyDictionary<Guid, ServiceOperationMandate>(
                (mandates ?? []).ToDictionary(item => item.MandateId));
        }

        internal ServiceIdentityAdministration? FindAdministration(DatabaseRouteRequest request) =>
            administration.TryGetValue(request, out var operations) ? operations : null;
    }
}
