using IdentityAccess.Domain;
using IdentityAccess.Rbac;

namespace IdentityAccess.Authorization
{
    /// <summary>
    /// Internal server-side projection-evaluation request. Principal and route must originate
    /// from the authenticated non-human path, and the model, pin, RBAC context and operation
    /// from trusted server configuration. This type must never be bound from HTTP input.
    /// It is not an authenticated context or an authorization decision.
    /// </summary>
    public sealed record ServiceAuthorizationRequest
    {
        public ServicePrincipalReference Principal { get; }
        public TenantReference Tenant { get; }
        public ApplicationKey Application => Model.Application;
        public ApplicationSecurityModelReference Model { get; }
        public string ManifestSha256 { get; }
        public string RbacProject { get; }
        public string RbacNamespace { get; }
        public CapabilityKey Capability { get; }
        public ResourceScopeReference? ResourceScope { get; }

        public ServiceAuthorizationRequest(ServicePrincipalReference principal, TenantReference tenant,
            ApplicationSecurityModelReference model, string manifestSha256, string rbacProject,
            string rbacNamespace, CapabilityKey capability, ResourceScopeReference? resourceScope = null)
        {
            ArgumentNullException.ThrowIfNull(principal);
            ArgumentNullException.ThrowIfNull(tenant);
            ArgumentNullException.ThrowIfNull(model);
            ArgumentNullException.ThrowIfNull(capability);

            if (principal.IdentityScopeId != tenant.IdentityScopeId || model.IdentityScopeId != tenant.IdentityScopeId)
                throw new ArgumentException("Service authorization must stay within one identity scope.");

            if (resourceScope is not null &&
                (resourceScope.Tenant != tenant || resourceScope.Application != model.Application))
                throw new ArgumentException("Service authorization requires an exact resource boundary.", nameof(resourceScope));

            if (manifestSha256 is not { Length: 64 } ||
                manifestSha256.Any(c => !(c is >= '0' and <= '9' or >= 'a' and <= 'f')))
                throw new ArgumentException("A canonical security manifest fingerprint is required.", nameof(manifestSha256));

            Principal = principal;
            Tenant = tenant;
            Model = model;
            ManifestSha256 = manifestSha256;
            RbacProject = new RbacContextKey(rbacProject).Value;
            RbacNamespace = new RbacContextKey(rbacNamespace).Value;
            Capability = capability;
            ResourceScope = resourceScope;
        }
    }
}
