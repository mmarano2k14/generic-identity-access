namespace IdentityAccess.Domain
{
    /// <summary>Immutable assignment coordinates and observed lifecycle state, not a permission decision.</summary>
    public sealed record ServicePolicyAssignmentRegistration
    {
        public ServicePolicyAssignment Assignment { get; }
        public ServicePolicyAssignmentStatus Status { get; }

        public ServicePolicyAssignmentRegistration(ServicePolicyAssignment assignment,
            ServicePolicyAssignmentStatus status = ServicePolicyAssignmentStatus.Pending)
        {
            ArgumentNullException.ThrowIfNull(assignment);
            Assignment = assignment;
            Status = ModelGuard.DefinedEnum(status, nameof(status));
        }

        public static bool CanTransition(ServicePolicyAssignmentStatus current, ServicePolicyAssignmentStatus next) =>
            (current == ServicePolicyAssignmentStatus.Pending &&
                next is ServicePolicyAssignmentStatus.Active or ServicePolicyAssignmentStatus.Revoked) ||
            (current == ServicePolicyAssignmentStatus.Active && next == ServicePolicyAssignmentStatus.Revoked);
    }
}
