namespace IdentityAccess.Domain
{
    /// <summary>Permitted administrative state transitions. Does not perform a persistent mutation.</summary>
    public static class ServiceClientLifecycle
    {
        public static bool CanTransition(ServiceClientStatus current, ServiceClientStatus next) =>
            (current, next) switch
            {
                (ServiceClientStatus.Pending, ServiceClientStatus.Active or ServiceClientStatus.Retired) => true,
                (ServiceClientStatus.Active, ServiceClientStatus.Suspended or ServiceClientStatus.Retired) => true,
                (ServiceClientStatus.Suspended, ServiceClientStatus.Active or ServiceClientStatus.Retired) => true,
                _ => false
            };

        public static bool CanTransitionKey(ServiceClientKeyStatus current, ServiceClientKeyStatus next) =>
            (current, next) switch
            {
                (ServiceClientKeyStatus.Pending, ServiceClientKeyStatus.Active or ServiceClientKeyStatus.Revoked) => true,
                (ServiceClientKeyStatus.Active, ServiceClientKeyStatus.Revoked) => true,
                _ => false
            };
    }
}
