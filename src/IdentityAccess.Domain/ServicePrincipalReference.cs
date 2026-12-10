namespace IdentityAccess.Domain
{
    /// <summary>Stable non-human identity within a logical identity scope.</summary>
    /// <remarks>This reference is not an authenticated principal or an authorization grant.</remarks>
    public sealed record ServicePrincipalReference
    {
        /// <summary>Gets the identity scope identifier.</summary>
        public Guid IdentityScopeId { get; }
        /// <summary>Gets the service principal identifier, distinct from a user identifier.</summary>
        public Guid ServicePrincipalId { get; }

        /// <summary>Initializes the stable reference independently of physical database placement.</summary>
        public ServicePrincipalReference(Guid identityScopeId, Guid servicePrincipalId)
        {
            IdentityScopeId = ModelGuard.Identifier(identityScopeId, nameof(identityScopeId));
            ServicePrincipalId = ModelGuard.Identifier(servicePrincipalId, nameof(servicePrincipalId));
        }
    }
}
