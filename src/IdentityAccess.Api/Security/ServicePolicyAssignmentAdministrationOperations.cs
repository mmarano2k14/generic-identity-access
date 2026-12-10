using IdentityAccess.Application.Administration;
using IdentityAccess.Application.Routing;
using IdentityAccess.Application.Storage;
using IdentityAccess.Domain;

namespace IdentityAccess.Api.Security
{
    /// <summary>
    /// Isolated identity-scope administration of service policy assignments.
    /// The dedicated administration capability is required for every operation.
    /// Target coordinates must stay on the human actor's trusted route.
    /// No tenant-local delegation, public endpoint or production DI is introduced.
    /// </summary>
    internal sealed class ServicePolicyAssignmentAdministrationOperations(
        ServicePrincipalAdministrationGuard guard, IServicePolicyAssignmentStore assignments)
    {
        internal ValueTask<(AdministrationAccessResult Access, IReadOnlyList<VersionedRecord<ServicePolicyAssignmentRegistration>>? Value)>
            ListAsync(HttpContext httpContext, Guid principalId, Guid tenantId, int offset, int limit,
                CancellationToken cancellationToken) =>
            guard.ExecuteAssignmentReadAsync<IReadOnlyList<VersionedRecord<ServicePolicyAssignmentRegistration>>>(
                httpContext, async (route, token) =>
                {
                    AdministrationPaging.EnsureValid(offset, limit);
                    var principal = new ServicePrincipalReference(route.Request.IdentityScopeId, principalId);
                    var tenant = new TenantReference(route.Request.IdentityScopeId, tenantId);
                    var records = await assignments.ListAsync(route, principal, tenant,
                        route.Request.Application, offset, limit, token).ConfigureAwait(false);
                    if (records.Count > limit || records.Any(record =>
                        record.Version <= 0 || record.Value.Assignment.Principal != principal ||
                        record.Value.Assignment.Tenant != tenant ||
                        record.Value.Assignment.Application != route.Request.Application))
                        throw new InvalidOperationException("Service assignment listing provenance mismatch.");

                    return records.ToArray();
                }, cancellationToken);

        internal ValueTask<(AdministrationAccessResult Access, VersionedRecord<ServicePolicyAssignmentRegistration>? Value)>
            GetAsync(HttpContext httpContext, ServicePolicyAssignment assignment, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(assignment);
            return guard.ExecuteAssignmentReadAsync<VersionedRecord<ServicePolicyAssignmentRegistration>>(httpContext,
                async (route, token) =>
                {
                    if (!Matches(route, assignment))
                        return null;
                    return await ReadAsync(route, assignment, token).ConfigureAwait(false);
                }, cancellationToken);
        }

        /// <summary>
        /// Derives scope, application and new assignment identity on the server.
        /// The version of the published policy and security model must be explicit.
        /// Database constraints establish parent existence, eligibility and exact resource ownership.
        /// </summary>
        internal ValueTask<(AdministrationAccessResult Access, VersionedRecord<ServicePolicyAssignmentRegistration>? Value)>
            RegisterAsync(HttpContext httpContext, Guid principalId, Guid tenantId, Guid policyId,
                int policyVersion, int modelVersion, Guid? resourceScopeId, CancellationToken cancellationToken) =>
            guard.ExecuteAssignmentWriteAsync<VersionedRecord<ServicePolicyAssignmentRegistration>>(httpContext,
                async (route, token) =>
                {
                    var scope = route.Request.IdentityScopeId;
                    var app = route.Request.Application;
                    var principal = new ServicePrincipalReference(scope, principalId);
                    var tenant = new TenantReference(scope, tenantId);
                    var policy = new ManagedPolicyVersionReference(new ManagedPolicyReference(scope, app, policyId),
                        policyVersion);
                    var model = new ApplicationSecurityModelReference(scope, app, modelVersion);
                    var target = resourceScopeId is { } resource ?
                        new ResourceScopeReference(tenant, app, resource) : null;
                    var assignment = new ServicePolicyAssignment(Guid.NewGuid(), principal, tenant,
                        app, policy, model, target);
                    var version = await assignments.CreateAsync(route, assignment, token).ConfigureAwait(false);
                    if (version != 1)
                        throw new InvalidOperationException("Service assignment registration returned an invalid version.");

                    return new VersionedRecord<ServicePolicyAssignmentRegistration>(
                        new ServicePolicyAssignmentRegistration(assignment), version);
                }, cancellationToken);

        internal ValueTask<(AdministrationAccessResult Access, VersionedRecord<ServicePolicyAssignmentRegistration>? Value)>
            TransitionAsync(HttpContext httpContext, ServicePolicyAssignment assignment,
                ServicePolicyAssignmentStatus expectedStatus, ServicePolicyAssignmentStatus nextStatus,
                long expectedVersion, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(assignment);
            return RequireTargetAsync(guard.ExecuteAssignmentWriteAsync<VersionedRecord<ServicePolicyAssignmentRegistration>>(
                httpContext, async (route, token) =>
                {
                    if (!Matches(route, assignment))
                        return null;
                    if (expectedVersion <= 0 || expectedVersion == long.MaxValue)
                        throw new ArgumentOutOfRangeException(nameof(expectedVersion));
                    if (!ServicePolicyAssignmentRegistration.CanTransition(expectedStatus, nextStatus))
                        throw new InvalidOperationException("Invalid service policy assignment lifecycle transition.");

                    // Do not resolve another route or consult human tenant membership.
                    // The exact SQL compare-and-set and lifecycle trigger remain authoritative.
                    var version = await assignments.TransitionAsync(route, assignment, expectedStatus,
                        nextStatus, expectedVersion, token).ConfigureAwait(false);
                    if (version != expectedVersion + 1)
                        throw new InvalidOperationException("Service assignment transition returned an invalid version.");

                    return new VersionedRecord<ServicePolicyAssignmentRegistration>(
                        new ServicePolicyAssignmentRegistration(assignment, nextStatus), version);
                }, cancellationToken));
        }

        private async Task<VersionedRecord<ServicePolicyAssignmentRegistration>?> ReadAsync(ResolvedDatabaseRoute route,
            ServicePolicyAssignment assignment, CancellationToken token)
        {
            var record = await assignments.GetAsync(route, assignment, token).ConfigureAwait(false);
            if (record is not null && (record.Version <= 0 || record.Value.Assignment != assignment))
                throw new InvalidOperationException("Service assignment readback provenance mismatch.");
            return record;
        }

        private static bool Matches(ResolvedDatabaseRoute route, ServicePolicyAssignment assignment) =>
            assignment.Principal.IdentityScopeId == route.Request.IdentityScopeId &&
            assignment.Application == route.Request.Application;

        private static async ValueTask<(AdministrationAccessResult Access, T? Value)> RequireTargetAsync<T>(
            ValueTask<(AdministrationAccessResult Access, T? Value)> pending) where T : class
        {
            var result = await pending.ConfigureAwait(false);
            return result.Access.Decision == AdministrationAccessDecision.Allowed && result.Value is null
                ? (AdministrationAccessResult.Deny(AdministrationAccessFailureCode.AuthorizationTargetUnavailable), null)
                : result;
        }
    }
}
