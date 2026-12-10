using System.Diagnostics;
using IdentityAccess.Application.Routing;
using IdentityAccess.Application.Security;
using IdentityAccess.Application.Storage;
using IdentityAccess.Domain;

namespace IdentityAccess.Tests.Authorization
{
    internal sealed class ServicePolicyAssignmentAdministrationTestStore : IServicePolicyAssignmentStore
    {
        public int Reads { get; private set; }
        public int Writes { get; private set; }
        public ResolvedDatabaseRoute? Route { get; private set; }
        public ServicePolicyAssignment? Assignment { get; private set; }
        public ServicePrincipalReference? ListedPrincipal { get; private set; }
        public TenantReference? ListedTenant { get; private set; }
        public (int Offset, int Limit) Page { get; private set; }
        public string? AuditActor { get; private set; }
        public string? AuditSession { get; private set; }
        public long? ExpectedVersion { get; private set; }
        public VersionedRecord<ServicePolicyAssignmentRegistration>? Record { get; set; }
        public IReadOnlyList<VersionedRecord<ServicePolicyAssignmentRegistration>> Records { get; set; } = [];
        public Exception? MutationFailure { get; set; }
        public long CreateVersion { get; set; } = 1;
        public long? TransitionVersion { get; set; }

        public Task<VersionedRecord<ServicePolicyAssignmentRegistration>?> GetAsync(
            ResolvedDatabaseRoute route, ServicePolicyAssignment assignment, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Route = route;
            Assignment = assignment;
            Reads++;
            return Task.FromResult(Record);
        }

        public Task<IReadOnlyList<VersionedRecord<ServicePolicyAssignmentRegistration>>> ListAsync(
            ResolvedDatabaseRoute route, ServicePrincipalReference principal, TenantReference tenant,
            ApplicationKey application, int offset, int limit, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Assert.Equal(route.Request.Application, application);
            Route = route;
            ListedPrincipal = principal;
            ListedTenant = tenant;
            Page = (offset, limit);
            Reads++;
            return Task.FromResult(Records);
        }

        public Task<long> CreateAsync(ResolvedDatabaseRoute route, ServicePolicyAssignment assignment,
            CancellationToken cancellationToken)
        {
            ObserveMutation(route, assignment, cancellationToken);
            return Task.FromResult(CreateVersion);
        }

        public Task<long> TransitionAsync(ResolvedDatabaseRoute route, ServicePolicyAssignment assignment,
            ServicePolicyAssignmentStatus expectedStatus, ServicePolicyAssignmentStatus nextStatus,
            long expectedVersion, CancellationToken cancellationToken)
        {
            ObserveMutation(route, assignment, cancellationToken);
            ExpectedVersion = expectedVersion;
            return Task.FromResult(TransitionVersion ?? expectedVersion + 1);
        }

        private void ObserveMutation(ResolvedDatabaseRoute route, ServicePolicyAssignment assignment,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Route = route;
            Assignment = assignment;
            Writes++;
            AuditActor = Activity.Current?.GetTagItem(SecurityAuditActivityTagNames.ActorUserId)?.ToString();
            AuditSession = Activity.Current?.GetTagItem(SecurityAuditActivityTagNames.ActorSessionId)?.ToString();
            if (MutationFailure is { } failure)
                throw failure;
        }
    }
}
