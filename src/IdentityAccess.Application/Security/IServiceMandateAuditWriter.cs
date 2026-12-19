using IdentityAccess.Application.Authorization;
using IdentityAccess.Application.Routing;

namespace IdentityAccess.Application.Security
{
    public sealed record ServiceMandateAuditDetail(ServiceMandateReason Reason, ServiceMandatePath Source,
        Guid? MandateId, int? Version, long? ResourceVersion, long? ParentRevision, long? MembershipRevision,
        long? ServiceRevision, long? OperationRevision, long? DirectRevision);

    // No split-write fallback for effective evaluations.
    public interface IServiceMandateAuditWriter : IServiceAuthorizationAuditWriter
    {
        Task<bool> TryWriteMandateAsync(ResolvedDatabaseRoute route, ServiceAuthorizationAuditEvent auditEvent,
            ServiceMandateAuditDetail detail, CancellationToken cancellationToken);
    }
}
