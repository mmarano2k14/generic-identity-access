using IdentityAccess.Application.Administration;
using IdentityAccess.Application.Authorization;
using IdentityAccess.Application.Routing;
using IdentityAccess.Application.Storage;
using IdentityAccess.Rbac;

namespace IdentityAccess.Authorization
{
    /// <summary>
    /// Isolated service-grant projection evaluator. Reuses the existing TRN compiler and
    /// external adapter. This is not an endpoint, bearer validator or operation executor.
    /// The authenticated composition must bind the request to a fresh trusted service
    /// context and server-owned, explicitly service-eligible operation metadata.
    /// </summary>
    public sealed class ServiceCapabilityAuthorizationEvaluator(
        IApplicationSecurityCatalogStore catalogs,
        IServiceAssignedCapabilityReader assignedCapabilityReader,
        RbacTrnCompiler trnCompiler,
        IRbacAuthorizationAdapter rbacAdapter)
    {
        private readonly CapabilityGrantAuthorizationEvaluator evaluator = new(trnCompiler, rbacAdapter);
        private readonly ApplicationSecurityManifestFingerprint fingerprint = new();

        public ValueTask<IdentityAuthorizationResult> EvaluateOnRouteAsync(
            ServiceAuthorizationRequest request, ResolvedDatabaseRoute route, CancellationToken cancellationToken) =>
            EvaluateCoreAsync(request, route, confirmProjection: false, cancellationToken);

        /// <summary>
        /// For the authenticated operation gate, confirm the exact projection again after an
        /// allowed RBAC result. Changed grants deny rather than reusing a stale positive
        /// decision. The result remains point-in-time, not an atomic business effect.
        /// </summary>
        public ValueTask<IdentityAuthorizationResult> EvaluateConfirmedOnRouteAsync(
            ServiceAuthorizationRequest request, ResolvedDatabaseRoute route, CancellationToken cancellationToken) =>
            EvaluateCoreAsync(request, route, confirmProjection: true, cancellationToken);

        private async ValueTask<IdentityAuthorizationResult> EvaluateCoreAsync(
            ServiceAuthorizationRequest request, ResolvedDatabaseRoute route,
            bool confirmProjection, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(request);
            ArgumentNullException.ThrowIfNull(route);
            cancellationToken.ThrowIfCancellationRequested();

            if (route.Request != new DatabaseRouteRequest(request.Application, request.Principal.IdentityScopeId))
                return IdentityAuthorizationResult.Failure(IdentityAuthorizationFailureCode.RouteResolutionFailed);

            var initial = await ReadProjectionAsync(request, route, cancellationToken).ConfigureAwait(false);
            if (initial.Failure is { } failure)
                return failure;

            var grants = initial.Grants;
            var decision = await evaluator.EvaluateAsync(request.RbacProject, request.RbacNamespace,
                request.Capability, grants.Select(grant => grant.Pattern), cancellationToken)
                .ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();

            if (!confirmProjection || decision.Decision != IdentityAuthorizationDecision.Allowed)
                return decision;

            var confirmed = await ReadProjectionAsync(request, route, cancellationToken).ConfigureAwait(false);
            if (confirmed.Failure is { } rejected)
                return rejected;

            cancellationToken.ThrowIfCancellationRequested();
            return grants.ToHashSet().SetEquals(confirmed.Grants)
                ? decision
                : IdentityAuthorizationResult.Deny();
        }

        private async ValueTask<(IdentityAuthorizationResult? Failure, IReadOnlyList<AssignedServiceCapabilityGrant> Grants)>
            ReadProjectionAsync(ServiceAuthorizationRequest request, ResolvedDatabaseRoute route,
                CancellationToken cancellationToken)
        {
            IReadOnlyList<AssignedServiceCapabilityGrant> grants;
            try
            {
                var registered = await catalogs.GetAsync(route, request.Model, cancellationToken)
                    .ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();

                if (registered is null || registered.Reference != request.Model ||
                    registered.ManifestSha256 != request.ManifestSha256 ||
                    fingerprint.Compute(registered.Manifest) != request.ManifestSha256 ||
                    registered.Manifest.RbacProject != request.RbacProject ||
                    !registered.Manifest.RbacNamespaces.Contains(request.RbacNamespace, StringComparer.Ordinal))
                    return (IdentityAuthorizationResult.Failure(IdentityAuthorizationFailureCode.GrantProvenanceMismatch), []);

                // A wildcard policy may only apply to concrete capabilities declared by this
                // pinned model. Service eligibility of an operation is a separate host gate.
                if (!registered.Capabilities.Any(c => c.Model == request.Model && c.Key == request.Capability))
                    return (IdentityAuthorizationResult.Deny(), []);

                var projected = await assignedCapabilityReader.ListAsync(route, request.Principal,
                    request.Tenant, request.Application, request.Model, request.ResourceScope, cancellationToken)
                    .ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();
                grants = projected.ToArray();
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch
            {
                return (IdentityAuthorizationResult.Failure(IdentityAuthorizationFailureCode.GrantProjectionFailed), []);
            }

            // Reject the entire projection if any grant has foreign provenance. Null scope is
            // not a wildcard; tenant-level and exact-resource assignments remain separate.
            if (grants.Any(grant => grant is null ||
                grant.Assignment.Principal != request.Principal ||
                grant.Assignment.Tenant != request.Tenant ||
                grant.Assignment.Application != request.Application ||
                grant.Assignment.Model != request.Model ||
                grant.Assignment.TargetScope != request.ResourceScope))
                return (IdentityAuthorizationResult.Failure(IdentityAuthorizationFailureCode.GrantProvenanceMismatch), []);

            // No grants must never produce permission, even with an erroneous external adapter.
            return grants.Count == 0
                ? (IdentityAuthorizationResult.Deny(), [])
                : (null, grants);
        }
    }
}
