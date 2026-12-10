using IdentityAccess.Domain;

namespace IdentityAccess.Application.Authorization
{
    /// <summary>
    /// Server-side projection of an explicitly assigned, current, published service policy.
    /// Shape validation does not prove a database read or grant authority.
    /// Wildcard decisions remain delegated to the existing external RBAC engine.
    /// </summary>
    public sealed record AssignedServiceCapabilityGrant
    {
        public ServicePolicyAssignment Assignment { get; }
        public long AssignmentVersion { get; }
        public Guid StatementId { get; }
        public CapabilityPattern Pattern { get; }

        public AssignedServiceCapabilityGrant(ServicePolicyAssignment assignment, long assignmentVersion,
            ManagedPolicyVersion publishedPolicy, ManagedPolicyStatement statement)
        {
            ArgumentNullException.ThrowIfNull(assignment);
            ArgumentNullException.ThrowIfNull(publishedPolicy);
            ArgumentNullException.ThrowIfNull(statement);
            if (assignmentVersion <= 0)
                throw new ArgumentOutOfRangeException(nameof(assignmentVersion));

            if (!publishedPolicy.IsPublished || publishedPolicy.Reference != assignment.PolicyVersion ||
                publishedPolicy.Model != assignment.Model || statement.PolicyVersion != assignment.PolicyVersion ||
                statement.Model != assignment.Model)
                throw new ArgumentException("A service grant must originate from the exact published policy and model.");

            Assignment = assignment;
            AssignmentVersion = assignmentVersion;
            StatementId = statement.StatementId;
            Pattern = statement.Pattern;
        }
    }
}
