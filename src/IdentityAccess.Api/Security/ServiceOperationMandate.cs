using IdentityAccess.Application.Authentication;
using IdentityAccess.Application.Storage;
using IdentityAccess.Domain;
using IdentityAccess.Infrastructure.Authentication;

namespace IdentityAccess.Api.Security
{
    /// <summary>
    /// Trusted deployment-owned, explicit temporary or standing operation selection. This is an additional
    /// restriction, not a grant. No mandate fields are accepted from an HTTP request body.
    /// The local profile is immutable for one host lifetime.
    /// </summary>
    internal sealed record ServiceOperationMandate(
        Guid MandateId, int Version, bool Active, ServiceClientPlacement Placement,
        ServiceOperationDefinition Operation, ResourceScopeReference Target,
        ResourceScopeTypeKey ScopeType, string ExternalResourceId,
        DateTimeOffset NotBefore, DateTimeOffset? ExpiresAt)
    {
        internal bool IsStanding => ExpiresAt is null;

        internal bool IsCurrent(DateTimeOffset now) => Active && now >= NotBefore &&
            (ExpiresAt is not { } expiry || now < expiry);

        internal bool MatchesActor(AuthenticatedServiceTokenContext actor, ServiceOperationDefinition operation) =>
            actor.Registration.Placement == Placement && ReferenceEquals(Operation, operation) &&
            actor.Principal.IdentityScopeId == Target.Tenant.IdentityScopeId &&
            actor.Application == Target.Application && operation.RequiresResource;

        internal bool MatchesResource(VersionedRecord<ResourceScope>? observed) =>
            MatchesResource(observed, Target, Operation, ScopeType, ExternalResourceId);

        internal static bool MatchesResource(VersionedRecord<ResourceScope>? observed, ResourceScopeReference target,
            ServiceOperationDefinition operation, ResourceScopeTypeKey type, string externalId) =>
            observed is { Version: > 0 } &&
            observed.Value.Reference == target &&
            observed.Value.Status == ResourceScopeStatus.Active &&
            observed.Value.ModelVersion == operation.Model.Version &&
            observed.Value.Type == type &&
            string.Equals(observed.Value.ExternalResourceId, externalId, StringComparison.Ordinal);

        internal async Task<long?> ReadScopeVersionAsync(AuthenticatedServiceTokenContext actor,
            ServiceOperationDefinition operation, IResourceScopeStore store, TimeProvider clock,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!IsCurrent(clock.GetUtcNow()) || !MatchesActor(actor, operation))
                return null;
            var observed = await store.GetAsync(actor.Route, Target, cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            return IsCurrent(clock.GetUtcNow()) && MatchesResource(observed) ? observed!.Version : null;
        }
    }
}
