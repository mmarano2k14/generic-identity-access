namespace IdentityAccess.Domain
{
    /// <summary>Administrative lifecycle transitions; no transition grants authentication or authorization.</summary>
    public static class ServicePrincipalLifecycle
    {
        /// <summary>Determines whether the observed state permits the requested distinct next state.</summary>
        public static bool CanTransition(ServicePrincipalStatus current, ServicePrincipalStatus next) =>
            (current, next) switch
            {
                (ServicePrincipalStatus.Pending, ServicePrincipalStatus.Active or ServicePrincipalStatus.Retired) => true,
                (ServicePrincipalStatus.Active, ServicePrincipalStatus.Suspended or ServicePrincipalStatus.Retired) => true,
                (ServicePrincipalStatus.Suspended, ServicePrincipalStatus.Active or ServicePrincipalStatus.Retired) => true,
                _ => false
            };
    }
}
