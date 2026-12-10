using IdentityAccess.Application.Routing;

namespace IdentityAccess.Application.Security
{
    /// <summary>
    /// Server-only durable evaluation evidence. True means confirmed persistence, not permission.
    /// Failure or uncertain commit must not produce an allowed service admission.
    /// </summary>
    public interface IServiceAuthorizationAuditWriter
    {
        Task<bool> TryWriteAsync(ResolvedDatabaseRoute route, ServiceAuthorizationAuditEvent auditEvent,
            CancellationToken cancellationToken);
    }
}
