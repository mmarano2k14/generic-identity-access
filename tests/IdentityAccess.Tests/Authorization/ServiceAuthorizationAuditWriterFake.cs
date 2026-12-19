using IdentityAccess.Application.Routing;
using IdentityAccess.Application.Security;

namespace IdentityAccess.Tests.Authorization
{
    internal sealed class ServiceAuthorizationAuditWriterFake : IServiceMandateAuditWriter
    {
        public List<ServiceAuthorizationAuditEvent> Events { get; } = [];
        public List<ResolvedDatabaseRoute> Routes { get; } = [];
        public bool Result { get; set; } = true;
        public Exception? Failure { get; set; }
        public Action? AfterWrite { get; set; }

        public List<ServiceMandateAuditDetail> Details { get; } = [];
        public bool DetailResult { get; set; } = true;

        public async Task<bool> TryWriteMandateAsync(ResolvedDatabaseRoute route, ServiceAuthorizationAuditEvent auditEvent,
            ServiceMandateAuditDetail detail, CancellationToken cancellationToken)
        {
            if (!DetailResult || !await TryWriteAsync(route, auditEvent, cancellationToken)) return false;
            Details.Add(detail);
            return true;
        }

        public Task<bool> TryWriteAsync(ResolvedDatabaseRoute route, ServiceAuthorizationAuditEvent auditEvent,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (Failure is { } failure)
                throw failure;
            if (!Result)
                return Task.FromResult(false);

            Events.Add(auditEvent);
            Routes.Add(route);
            AfterWrite?.Invoke();
            return Task.FromResult(true);
        }
    }
}
