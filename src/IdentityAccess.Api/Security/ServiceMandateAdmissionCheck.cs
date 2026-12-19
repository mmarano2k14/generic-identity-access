using IdentityAccess.Application.Authentication;
using IdentityAccess.Application.Authorization;
using IdentityAccess.Application.Routing;
using IdentityAccess.Application.Security;
using IdentityAccess.Application.Storage;
using IdentityAccess.Domain;
using IdentityAccess.Infrastructure.Authentication;

namespace IdentityAccess.Api.Security
{
    // Prepared once per service, tenant and operation. The host supplies the complete
    // exact-template index for that tuple, including templates awaiting import.
    internal sealed class ServiceMandatePolicy(ServiceClientPlacement placement, TenantReference tenant,
        ServiceOperationDefinition operation, ResourceScopeTypeKey resourceType, Guid? parentId,
        IEnumerable<ServiceOperationMandate> templates, ServiceOperationMandateRegistry registry,
        IResourceScopeStore scopes, TimeProvider clock,
        Func<ResolvedDatabaseRoute, ServiceMandateCoordinate, CancellationToken, Task<ServiceMandateResolution>> resolve)
    {
        internal ServiceClientPlacement Placement { get; } = placement;
        internal TenantReference Tenant { get; } = tenant;
        internal ServiceOperationDefinition Operation { get; } = operation;
        internal ResourceScopeTypeKey ResourceType { get; } = resourceType;
        internal Guid? ParentId { get; } = parentId;
        internal ServiceOperationMandateRegistry Registry { get; } = registry ?? throw new ArgumentNullException(nameof(registry));
        internal IResourceScopeStore Scopes { get; } = scopes;
        internal TimeProvider Clock { get; } = clock;
        internal Func<ResolvedDatabaseRoute, ServiceMandateCoordinate, CancellationToken, Task<ServiceMandateResolution>>
            Resolve { get; } = resolve;
        internal IReadOnlyDictionary<Guid, ServiceOperationMandate> Direct { get; } = templates
            .Where(t => t.Placement == placement && t.Target.Tenant == tenant &&
                t.Operation.OperationKey == operation.OperationKey)
            .ToDictionary(t => t.Target.ResourceScopeId);
    }

    internal sealed record EffectiveMandateProof(Guid AuditEventId, ServiceMandateCoordinate Coordinate,
        ServiceMandatePath Source, Guid MandateId, int Version, long ResourceVersion, long? ParentRevision,
        long? MembershipRevision, long? ServiceRevision, long? OperationRevision, long? DirectRevision,
        DateTimeOffset? ExpiresAt);

    internal sealed record EffectiveMandateResult(ServiceOperationAuthorizationResult Authorization, EffectiveMandateProof? Proof);

    // Request-local. No grant cache, no synthesized V1 template for inherited access.
    internal sealed class ServiceMandateAdmissionCheck(ServiceMandatePolicy policy, ResourceScopeReference target,
        ResourceScopeTypeKey type, string externalId)
    {
        private ServiceMandateSnapshot? first;
        private ServiceMandateReason reason = ServiceMandateReason.TargetMismatch;
        private EffectiveMandateProof? selection;
        private DateTimeOffset? starts;
        internal EffectiveMandateProof? Proof { get; private set; }

        internal bool IsCurrent(DateTimeOffset now) => selection is { } value && starts is { } start &&
            now >= start && (value.ExpiresAt is not { } end || now < end);

        internal async Task<bool> ConfirmAsync(AuthenticatedServiceTokenContext actor, CancellationToken token)
        {
            var operation = policy.Operation;
            var placement = policy.Placement;
            if (actor.Registration.Placement != placement || actor.Application != target.Application ||
                target.Tenant != policy.Tenant || target.Tenant.IdentityScopeId != actor.Principal.IdentityScopeId ||
                operation.Model.Application != actor.Application || operation.Model.IdentityScopeId != actor.Principal.IdentityScopeId ||
                !operation.RequiresResource || type != policy.ResourceType || string.IsNullOrWhiteSpace(externalId))
                return false;

            var coordinate = new ServiceMandateCoordinate(actor.Principal.IdentityScopeId, actor.Application.Value,
                actor.Principal.ServicePrincipalId, placement.RegistrationId, target.Tenant.TenantId, target.ResourceScopeId,
                type.Value, externalId, operation.OperationKey, operation.Model.Version, operation.ManifestSha256);
            reason = ServiceMandateReason.InvalidSnapshot;
            var candidate = await policy.Resolve(actor.Route, coordinate, token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            if (candidate.Snapshot is not { } snapshot || snapshot.Coordinate != coordinate || candidate.MandateId is not Guid id ||
                candidate.MandateVersion is not int version)
            {
                reason = candidate.Selection.Reason;
                return false;
            }
            if (first is { } previous && (previous != (snapshot with { Direct = previous.Direct }) ||
                !previous.Direct.SequenceEqual(snapshot.Direct)))
                return false;

            var configured = policy.Direct.TryGetValue(target.ResourceScopeId, out var template);
            DateTimeOffset? expiry;
            if (candidate.Selection.Path == ServiceMandatePath.Tenant)
            {
                if (configured || policy.ParentId != id || snapshot.Parent is not { NotBefore: { } start } parent)
                    return false;
                starts = start;
                expiry = parent.ExpiresAt;
            }
            else
            {
                if (candidate.Selection.Path != ServiceMandatePath.Exact || !configured || template is null ||
                    template.MandateId != id || template.Target != target ||
                    template.ScopeType != type || template.ExternalResourceId != externalId ||
                    !template.MatchesActor(actor, operation))
                    return false;
                var exact = await policy.Registry.ResolveAsync(actor.Route, template, version, token).ConfigureAwait(false);
                if (exact is null || exact.Head.Revision != snapshot.Direct[0].Revision) return false;
                starts = exact.Mandate.NotBefore;
                expiry = exact.Mandate.ExpiresAt;
            }

            var next = new EffectiveMandateProof(Guid.Empty, coordinate, candidate.Selection.Path, id, version,
                snapshot.ResourceVersion, snapshot.Parent?.Revision, snapshot.Membership?.Revision,
                snapshot.Service?.Revision, snapshot.Operation?.Revision, snapshot.Direct.SingleOrDefault()?.Revision, expiry);
            if (selection is not null && selection != next) return false;
            first ??= snapshot with { Direct = snapshot.Direct.ToArray() };
            selection = next;
            if (!IsCurrent(policy.Clock.GetUtcNow())) return false;
            reason = candidate.Selection.Reason;
            return true;
        }

        internal async Task<long?> ReadScopeAsync(AuthenticatedServiceTokenContext actor,
            ServiceOperationDefinition operation, CancellationToken token)
        {
            if (!ReferenceEquals(policy.Operation, operation)) return null;
            var observed = await policy.Scopes.GetAsync(actor.Route, target, token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            return ServiceOperationMandate.MatchesResource(observed, target, operation, type, externalId) &&
                observed!.Version == first?.ResourceVersion && IsCurrent(policy.Clock.GetUtcNow())
                ? observed!.Version : null;
        }

        internal async Task<bool> RecordAsync(IServiceAuthorizationAuditWriter writer, ResolvedDatabaseRoute route,
            ServiceAuthorizationAuditEvent auditEvent, CancellationToken token)
        {
            if (writer is not IServiceMandateAuditWriter atomic) return false;
            var allowed = auditEvent.Decision == ServiceAuthorizationAuditDecision.Allowed;
            var value = selection;
            if (allowed && value is null) return false;
            var detail = new ServiceMandateAuditDetail(reason, value?.Source ?? ServiceMandatePath.None,
                value?.MandateId, value?.Version, value?.ResourceVersion, value?.ParentRevision,
                value?.MembershipRevision, value?.ServiceRevision, value?.OperationRevision, value?.DirectRevision);
            if (!await atomic.TryWriteMandateAsync(route, auditEvent, detail, token).ConfigureAwait(false))
                return false;
            Proof = allowed && value is not null ? value with { AuditEventId = auditEvent.EventId } : null;
            return true;
        }
    }
}
