namespace IdentityAccess.Domain
{
    /// <summary>
    /// Checks the compatibility of current registration metadata. True is only a necessary
    /// prerequisite for verification; it is not authentication, authorization, or a reusable admission.
    /// </summary>
    public static class ServiceClientCredentialEligibility
    {
        public static bool IsEligible(ServicePrincipal principal, ServiceClientRegistration client,
            ServiceClientKeyRegistration key, DateTimeOffset now)
        {
            ArgumentNullException.ThrowIfNull(principal);
            ArgumentNullException.ThrowIfNull(client);
            ArgumentNullException.ThrowIfNull(key);

            return principal.Status == ServicePrincipalStatus.Active &&
                client.Status == ServiceClientStatus.Active &&
                key.Status == ServiceClientKeyStatus.Active &&
                principal.Reference == client.Principal &&
                principal.Reference == key.Principal &&
                principal.Application == client.Application &&
                principal.Application == key.Application &&
                client.RegistrationId == key.ClientRegistrationId &&
                now >= key.NotBefore && now < key.ExpiresAt;
        }
    }
}
