using IdentityAccess.Authorization;
using IdentityAccess.Infrastructure.Authentication;

namespace IdentityAccess.Api.Security
{
    /// <summary>
    /// Point-in-time, operation-bound service admission. Contains no bearer, digest,
    /// human session, or consumer-owned mandate. Not a reusable grant or execution lease.
    /// </summary>
    internal sealed record ServiceOperationAdmission(
        string OperationKey,
        AuthenticatedServiceTokenContext Actor,
        ServiceAuthorizationRequest Request,
        Guid AuditEventId)
    {
        public override string ToString() => "ServiceOperationAdmission [server-only evidence]";
    }
}
