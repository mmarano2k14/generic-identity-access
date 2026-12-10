using IdentityAccess.Domain;
using IdentityAccess.Rbac;

namespace IdentityAccess.Api.Security
{
    /// <summary>
    /// Server-owned, explicitly service-eligible operation definition. Not transport-bound.
    /// A declared manifest capability does not automatically become service-eligible.
    /// </summary>
    internal sealed class ServiceOperationDefinition
    {
        internal string OperationKey { get; }
        internal ApplicationSecurityModelReference Model { get; }
        internal string ManifestSha256 { get; }
        internal string RbacProject { get; }
        internal string RbacNamespace { get; }
        internal CapabilityKey Capability { get; }
        internal bool RequiresResource { get; }

        internal ServiceOperationDefinition(string operationKey, ApplicationSecurityModelReference model,
            string manifestSha256, string rbacProject, string rbacNamespace, CapabilityKey capability,
            bool requiresResource)
        {
            ArgumentNullException.ThrowIfNull(model);
            ArgumentNullException.ThrowIfNull(capability);
            OperationKey = new ApplicationKey(operationKey).Value;
            if (manifestSha256 is not { Length: 64 } ||
                manifestSha256.Any(c => !(c is >= '0' and <= '9' or >= 'a' and <= 'f')))
                throw new ArgumentException("A canonical security manifest fingerprint is required.", nameof(manifestSha256));

            // This gate is not a bridge into human identity administration.
            if (capability.Resource == IdentityAccessAdministrationCapabilities.Resource)
                throw new ArgumentException("Identity administration capabilities are not service-eligible.", nameof(capability));

            Model = model;
            ManifestSha256 = manifestSha256;
            RbacProject = new RbacContextKey(rbacProject).Value;
            RbacNamespace = new RbacContextKey(rbacNamespace).Value;
            Capability = capability;
            RequiresResource = requiresResource;
        }
    }
}
