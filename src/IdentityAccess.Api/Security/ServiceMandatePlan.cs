using IdentityAccess.Application.Authorization;
using IdentityAccess.Application.Routing;
using IdentityAccess.Application.Security;
using IdentityAccess.Infrastructure.PostgreSql.Directory;

namespace IdentityAccess.Api.Security
{
    internal sealed class ServiceMandatePlan
    {
        internal Guid Id { get; }
        private readonly DatabaseRouteRequest request;
        private readonly Func<ResolvedDatabaseRoute, string?, ServiceOperationMandateMutationActor?,
            CancellationToken, Task<ServiceMandateReview>> review;

        internal ServiceMandatePlan(Guid id, DatabaseRouteRequest request,
            Func<ResolvedDatabaseRoute, string?, ServiceOperationMandateMutationActor?,
                CancellationToken, Task<ServiceMandateReview>> review)
        {
            if (id == Guid.Empty) throw new ArgumentException("Missing plan identifier.");
            Id = id;
            this.request = request;
            this.review = review;
        }

        // Coverage comes from the host's complete binding inventory, never an HTTP target list.
        internal static ServiceMandatePlan Prepare(PostgreSqlServiceMandateReviewStore store,
            ServiceMandateChange change, ServiceMandatePolicy policy, IEnumerable<ServiceMandateBinding> inventory,
            IReadOnlySet<Guid> selected)
        {
            var parent = change.Stream == "parent";
            if (parent ? selected.Count != 0 : selected.Count == 0)
                throw new ArgumentException("Invalid resource selection.");
            var placement = policy.Placement;
            var scope = placement.Principal.IdentityScopeId;
            var coverage = inventory.Where(b => b.Policy.Placement == placement && b.Policy.Tenant == policy.Tenant &&
                (parent || selected.Contains(b.Target.ResourceScopeId)) &&
                (change.Stream is "membership" or "service" || b.Policy.Operation.OperationKey == policy.Operation.OperationKey))
                .ToArray();
            if (coverage.Length == 0 || (!parent && !selected.SetEquals(coverage.Select(b => b.Target.ResourceScopeId))) ||
                coverage.Any(b => b.Target.Tenant != policy.Tenant || b.Target.Application != placement.Application ||
                    b.Policy.ResourceType != policy.ResourceType || b.Policy.Operation.Model != policy.Operation.Model ||
                    b.Policy.Operation.ManifestSha256 != policy.Operation.ManifestSha256 ||
                    (parent && b.Policy.ParentId != change.ParentId)))
                throw new ArgumentException("Incomplete or mismatched service mandate coverage.");
            var coordinates = coverage.Select(b => new ServiceMandateCoordinate(scope, placement.Application.Value,
                placement.Principal.ServicePrincipalId, placement.RegistrationId, policy.Tenant.TenantId,
                b.Target.ResourceScopeId, policy.ResourceType.Value, b.ExternalId, b.Policy.Operation.OperationKey,
                policy.Operation.Model.Version, policy.Operation.ManifestSha256)).ToArray();
            return new(change.PlanId, new DatabaseRouteRequest(placement.Application, scope),
                (route, digest, actor, ct) => store.ReviewAsync(route, change, coordinates, digest, actor, ct));
        }

        internal async Task<ServiceMandateReview?> RunAsync(ResolvedDatabaseRoute route, string? digest,
            ServiceOperationMandateMutationActor? actor, CancellationToken token)
        {
            if (route.Request != request || (actor is null) != (digest is null)) return null;
            var result = await review(route, digest, actor, token).ConfigureAwait(false);
            if (result.PlanId != Id || (digest is not null && result.Digest != digest))
                throw new InvalidOperationException("Unexpected mandate review result.");
            return result;
        }
    }
}
