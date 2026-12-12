using IdentityAccess.Application.Routing;

namespace IdentityAccess.Api.Security
{
    /// <summary>Internal route-specific administrative operations, each guarded independently.</summary>
    internal sealed record ServiceIdentityAdministration(
        DatabaseRouteRequest Request,
        ServicePrincipalAdministrationOperations Principals,
        ServiceClientAdministrationOperations Clients,
        ServicePolicyAssignmentAdministrationOperations Assignments,
        ServiceAccessTokenAdministrationOperations Tokens,
        ServiceOperationMandateAdministrationOperations? Mandates = null);
}
