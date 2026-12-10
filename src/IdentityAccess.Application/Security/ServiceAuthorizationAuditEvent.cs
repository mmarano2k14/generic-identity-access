using IdentityAccess.Application.Authentication;
using IdentityAccess.Domain;

namespace IdentityAccess.Application.Security
{
    /// <summary>
    /// Identifier-only evidence of an evaluation attributed to a previously authenticated
    /// non-human identity. No bearer, digest, user, session or arbitrary diagnostic payload.
    /// Unknown operations and foreign targets are intentionally not recorded as trusted coordinates.
    /// </summary>
    public sealed class ServiceAuthorizationAuditEvent
    {
        public Guid EventId { get; }
        public ServiceClientPlacement Actor { get; }
        public Guid TokenId { get; }
        public ApplicationKey? Operation { get; }
        public ApplicationSecurityModelReference? Model { get; }
        public CapabilityKey? Capability { get; }
        public TenantReference? Tenant { get; }
        public ResourceScopeReference? Resource { get; }
        public ServiceAuthorizationAuditDecision Decision { get; }
        public ServiceAuthorizationAuditFailure? Failure { get; }

        public ServiceAuthorizationAuditEvent(Guid eventId, ServiceClientPlacement actor, Guid tokenId,
            ApplicationKey? operation, ApplicationSecurityModelReference? model, CapabilityKey? capability,
            TenantReference? tenant, ResourceScopeReference? resource, ServiceAuthorizationAuditDecision decision,
            ServiceAuthorizationAuditFailure? failure = null)
        {
            ArgumentNullException.ThrowIfNull(actor);
            if (eventId == Guid.Empty || tokenId == Guid.Empty)
                throw new ArgumentException("Nonempty event and token registration identifiers are required.");
            if (!Enum.IsDefined(decision) || (failure.HasValue && !Enum.IsDefined(failure.Value)) ||
                ((decision == ServiceAuthorizationAuditDecision.TechnicalFailure) != failure.HasValue))
                throw new ArgumentException("Invalid service audit outcome.");
            if ((operation is null) != (model is null) || (operation is null) != (capability is null))
                throw new ArgumentException("Operation metadata must be complete or absent.");
            if (model is not null && (model.IdentityScopeId != actor.Principal.IdentityScopeId ||
                model.Application != actor.Application))
                throw new ArgumentException("Audit operation must belong to the authenticated actor boundary.");
            if (tenant is not null && tenant.IdentityScopeId != actor.Principal.IdentityScopeId)
                throw new ArgumentException("Audit tenant must belong to the actor identity scope.");
            if (resource is not null && (resource.Tenant != tenant || resource.Application != actor.Application))
                throw new ArgumentException("Audit resource must belong to the exact actor and tenant boundary.");
            if (decision == ServiceAuthorizationAuditDecision.Allowed && (operation is null || tenant is null))
                throw new ArgumentException("An allowed evaluation requires an exact operation and tenant.");

            EventId = eventId;
            Actor = actor;
            TokenId = tokenId;
            Operation = operation;
            Model = model;
            Capability = capability;
            Tenant = tenant;
            Resource = resource;
            Decision = decision;
            Failure = failure;
        }

        public override string ToString() => "ServiceAuthorizationAuditEvent [identifier-only evidence]";
    }
}
