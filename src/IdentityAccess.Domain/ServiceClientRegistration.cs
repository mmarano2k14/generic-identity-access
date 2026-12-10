namespace IdentityAccess.Domain
{
    /// <summary>
    /// Immutable confidential-client registration metadata. It contains no key material, secret,
    /// user session, authorization grant or authenticated actor.
    /// </summary>
    public sealed class ServiceClientRegistration
    {
        public Guid RegistrationId { get; }
        public ServicePrincipalReference Principal { get; }
        public ApplicationKey Application { get; }
        public ServiceClientStatus Status { get; }

        /// <summary>Canonical proposed OAuth client identifier; global uniqueness requires persistence qualification.</summary>
        public string ClientId => "svc-" + RegistrationId.ToString("N");

        public ServiceClientRegistration(Guid registrationId, ServicePrincipalReference principal,
            ApplicationKey application, ServiceClientStatus status = ServiceClientStatus.Pending)
        {
            RegistrationId = ModelGuard.Identifier(registrationId, nameof(registrationId));
            ArgumentNullException.ThrowIfNull(principal);
            ArgumentNullException.ThrowIfNull(application);
            Principal = principal;
            Application = application;
            Status = ModelGuard.DefinedEnum(status, nameof(status));
        }
    }
}
