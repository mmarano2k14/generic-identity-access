namespace IdentityAccess.Application.Authorization
{
    // Internal policy inputs in the application layer. Never bind from an HTTP request.
    public enum ServiceMandateMode { LegacyExact = 1, DirectOnly, Inherit, Excluded, Conflict }
    public enum ServiceResourceMembership { NotEnrolled = 1, Enrolled, Removed, Conflict }
    public enum ServiceMandateHeadState { Missing = 1, Current, Expired, Revoked, Ambiguous, Unavailable }
    public enum ServiceMandatePath { None, Exact, Tenant }
    public enum ServiceMandateReason
    {
        InvalidSnapshot, TargetMismatch, Excluded, ConflictingSelection, MembershipRequired,
        DirectHistoryRequiresReview, ExactRequired, ParentRequired, ExactSelected, ParentSelected
    }

    /// <summary>
    /// One server-resolved service, operation and concrete resource. CurrentSnapshot
    /// covers the policy, exceptions and membership at their expected revisions.
    /// An absent legacy configuration is mapped explicitly to LegacyExact by the host.
    /// An unavailable lookup must never be interpreted as missing configuration.
    /// </summary>
    public sealed record ServiceMandateSelectionInput(
        ServiceMandateMode Mode,
        bool CurrentSnapshot,
        bool ExactTargetVerified,
        bool ServiceExcluded,
        ServiceResourceMembership Membership,
        ServiceMandateHeadState Direct,
        ServiceMandateHeadState Parent);

    /// <summary>Path selection only. Neither an admission nor a substitute for live RBAC.</summary>
    public readonly record struct ServiceMandateSelection(ServiceMandatePath Path, ServiceMandateReason Reason)
    {
        public static ServiceMandateSelection Select(ServiceMandateSelectionInput input)
        {
            ArgumentNullException.ThrowIfNull(input);
            if (!input.CurrentSnapshot || !Enum.IsDefined(input.Mode))
                return Refuse(ServiceMandateReason.InvalidSnapshot);
            if (!input.ExactTargetVerified)
                return Refuse(ServiceMandateReason.TargetMismatch);
            if (input.ServiceExcluded || input.Mode == ServiceMandateMode.Excluded)
                return Refuse(ServiceMandateReason.Excluded);
            if (input.Mode == ServiceMandateMode.Conflict)
                return Refuse(ServiceMandateReason.ConflictingSelection);

            // Direct grants remain independent of participation in tenant inheritance.
            if (input.Mode is ServiceMandateMode.LegacyExact or ServiceMandateMode.DirectOnly)
                return input.Direct == ServiceMandateHeadState.Current
                    ? new(ServiceMandatePath.Exact, ServiceMandateReason.ExactSelected)
                    : Refuse(ServiceMandateReason.ExactRequired);

            if (input.Mode != ServiceMandateMode.Inherit)
                return Refuse(ServiceMandateReason.InvalidSnapshot);
            if (input.Membership != ServiceResourceMembership.Enrolled)
                return Refuse(ServiceMandateReason.MembershipRequired);
            // Missing means no applicable direct mandate or blocking history. A
            // revoked/expired head must survive resolution until audited readmission.
            if (input.Direct != ServiceMandateHeadState.Missing)
                return Refuse(ServiceMandateReason.DirectHistoryRequiresReview);
            return input.Parent == ServiceMandateHeadState.Current
                ? new(ServiceMandatePath.Tenant, ServiceMandateReason.ParentSelected)
                : Refuse(ServiceMandateReason.ParentRequired);
        }

        private static ServiceMandateSelection Refuse(ServiceMandateReason reason) =>
            new(ServiceMandatePath.None, reason);
    }
}
