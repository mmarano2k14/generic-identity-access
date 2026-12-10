using System.Diagnostics;
using IdentityAccess.Application.Routing;
using IdentityAccess.Application.Security;
using IdentityAccess.Application.Storage;
using IdentityAccess.Domain;

namespace IdentityAccess.Tests.Authorization
{
    internal sealed class ServicePrincipalTestDirectoryStore : IServicePrincipalDirectoryStore
    {
        public ResolvedDatabaseRoute? Route { get; private set; }
        public ServicePrincipal? Registration { get; private set; }
        public ServicePrincipalReference? Reference { get; private set; }
        public ServicePrincipalStatus? ExpectedStatus { get; private set; }
        public ServicePrincipalStatus? NextStatus { get; private set; }
        public long? ExpectedVersion { get; private set; }
        public int Offset { get; private set; }
        public int Limit { get; private set; }
        public int Calls { get; private set; }
        public string? Operation { get; private set; }
        public object? AuditActor { get; private set; }
        public object? AuditSession { get; private set; }
        public Exception? Failure { get; init; }

        public Task<VersionedRecord<ServicePrincipal>?> GetAsync(ResolvedDatabaseRoute route,
            ServicePrincipalReference reference, CancellationToken cancellationToken)
        {
            Record(route, "get", cancellationToken);
            Reference = reference;
            return Task.FromResult<VersionedRecord<ServicePrincipal>?>(null);
        }

        public Task<IReadOnlyList<VersionedRecord<ServicePrincipal>>> ListAsync(ResolvedDatabaseRoute route,
            int offset, int limit, CancellationToken cancellationToken)
        {
            Record(route, "list", cancellationToken);
            Offset = offset;
            Limit = limit;
            return Task.FromResult<IReadOnlyList<VersionedRecord<ServicePrincipal>>>(Array.Empty<VersionedRecord<ServicePrincipal>>());
        }

        public Task<VersionedRecord<ServicePrincipal>> CreateAsync(ResolvedDatabaseRoute route,
            ServicePrincipal registration, CancellationToken cancellationToken)
        {
            Record(route, "register", cancellationToken);
            Registration = registration;
            return Task.FromResult(new VersionedRecord<ServicePrincipal>(registration, 1));
        }

        public Task<VersionedRecord<ServicePrincipal>> TransitionAsync(ResolvedDatabaseRoute route,
            ServicePrincipalReference reference, ServicePrincipalStatus expectedStatus, ServicePrincipalStatus nextStatus,
            long expectedVersion, CancellationToken cancellationToken)
        {
            Record(route, "transition", cancellationToken);
            Reference = reference;
            ExpectedStatus = expectedStatus;
            NextStatus = nextStatus;
            ExpectedVersion = expectedVersion;
            return Task.FromResult(new VersionedRecord<ServicePrincipal>(
                new ServicePrincipal(reference, route.Request.Application, "Worker", nextStatus), expectedVersion + 1));
        }

        private void Record(ResolvedDatabaseRoute route, string operation, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Calls++;
            Route = route;
            Operation = operation;
            AuditActor = Activity.Current?.GetTagItem(SecurityAuditActivityTagNames.ActorUserId);
            AuditSession = Activity.Current?.GetTagItem(SecurityAuditActivityTagNames.ActorSessionId);
            if (Failure is not null) throw Failure;
        }
    }
}
