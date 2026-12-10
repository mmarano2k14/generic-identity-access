namespace IdentityAccess.Domain
{
    /// <summary>Immutable registration metadata for a distinct non-human identity.</summary>
    /// <remarks>
    /// Contains no credential, session, tenant membership or permission.
    /// Activation, transitions and verified admission belong to future authorized application services.
    /// </remarks>
    public sealed class ServicePrincipal
    {
        /// <summary>Gets the stable non-human reference.</summary>
        public ServicePrincipalReference Reference { get; }
        /// <summary>Gets the registered application boundary.</summary>
        public ApplicationKey Application { get; }
        /// <summary>Gets the display name.</summary>
        public string DisplayName { get; }
        /// <summary>Gets the registration status.</summary>
        public ServicePrincipalStatus Status { get; }

        /// <summary>Initializes registration metadata; new registrations default to pending.</summary>
        public ServicePrincipal(ServicePrincipalReference reference, ApplicationKey application, string displayName,
            ServicePrincipalStatus status = ServicePrincipalStatus.Pending)
        {
            ArgumentNullException.ThrowIfNull(reference);
            ArgumentNullException.ThrowIfNull(application);
            Reference = reference;
            Application = application;
            DisplayName = ModelGuard.DisplayName(displayName, nameof(displayName));
            Status = ModelGuard.DefinedEnum(status, nameof(status));
        }
    }
}
