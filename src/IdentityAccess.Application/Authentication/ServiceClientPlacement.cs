using IdentityAccess.Domain;

namespace IdentityAccess.Application.Authentication
{
    /// <summary>
    /// Trusted logical placement metadata for a confidential client. It does not establish
    /// existence, current status, proof of possession or permission.
    /// </summary>
    public sealed record ServiceClientPlacement
    {
        public Guid RegistrationId { get; }
        public ServicePrincipalReference Principal { get; }
        public ApplicationKey Application { get; }
        public string ClientId => "svc-" + RegistrationId.ToString("N");

        public ServiceClientPlacement(Guid registrationId, ServicePrincipalReference principal,
            ApplicationKey application)
        {
            if (registrationId == Guid.Empty)
                throw new ArgumentException("A client registration identifier is required.", nameof(registrationId));
            ArgumentNullException.ThrowIfNull(principal);
            ArgumentNullException.ThrowIfNull(application);
            RegistrationId = registrationId;
            Principal = principal;
            Application = application;
        }
    }
}
