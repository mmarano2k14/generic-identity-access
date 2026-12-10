namespace IdentityAccess.Domain
{
    /// <summary>
    /// Explicit binding of a non-human principal to one published managed-policy version,
    /// within one tenant and optional exact resource boundary. Coordinates only: this is
    /// not authentication, evidence of publication, an active grant or a business mandate.
    /// A null resource denotes tenant-level operations only in the initial service profile.
    /// </summary>
    public sealed record ServicePolicyAssignment
    {
        public Guid AssignmentId { get; }
        public ServicePrincipalReference Principal { get; }
        public TenantReference Tenant { get; }
        public ApplicationKey Application { get; }
        public ManagedPolicyVersionReference PolicyVersion { get; }
        public ApplicationSecurityModelReference Model { get; }
        public ResourceScopeReference? TargetScope { get; }

        public ServicePolicyAssignment(Guid assignmentId, ServicePrincipalReference principal,
            TenantReference tenant, ApplicationKey application, ManagedPolicyVersionReference policyVersion,
            ApplicationSecurityModelReference model, ResourceScopeReference? targetScope = null)
        {
            AssignmentId = ModelGuard.Identifier(assignmentId, nameof(assignmentId));
            ArgumentNullException.ThrowIfNull(principal);
            ArgumentNullException.ThrowIfNull(tenant);
            ArgumentNullException.ThrowIfNull(application);
            ArgumentNullException.ThrowIfNull(policyVersion);
            ArgumentNullException.ThrowIfNull(model);

            if (principal.IdentityScopeId != tenant.IdentityScopeId ||
                policyVersion.Policy.IdentityScopeId != tenant.IdentityScopeId ||
                model.IdentityScopeId != tenant.IdentityScopeId)
                throw new ArgumentException("Service policy assignment must stay within one identity scope.");

            if (policyVersion.Policy.Application != application || model.Application != application)
                throw new ArgumentException("Service policy assignment must stay within one application.");

            if (targetScope is not null &&
                (targetScope.Tenant != tenant || targetScope.Application != application))
                throw new ArgumentException("Service policy assignment must use the exact tenant and application resource boundary.",
                    nameof(targetScope));

            Principal = principal;
            Tenant = tenant;
            Application = application;
            PolicyVersion = policyVersion;
            Model = model;
            TargetScope = targetScope;
        }
    }
}
