using IdentityAccess.Application.Authorization;
using IdentityAccess.Domain;

namespace IdentityAccess.Tests.Authorization
{
    public sealed class ServicePolicyAssignmentTests
    {
        private static readonly Guid Scope = Guid.NewGuid();
        private static readonly ApplicationKey Application = new("fixture-worker");
        private static readonly ServicePrincipalReference Principal = new(Scope, Guid.NewGuid());
        private static readonly TenantReference Tenant = new(Scope, Guid.NewGuid());
        private static readonly ApplicationSecurityModelReference Model = new(Scope, Application, 1);
        private static readonly ManagedPolicyVersionReference Policy = new(
            new ManagedPolicyReference(Scope, Application, Guid.NewGuid()), 1);
        private static readonly ResourceScopeReference Resource = new(Tenant, Application, Guid.NewGuid());
        private static readonly DateTimeOffset PublishedAt = new(2026, 12, 10, 12, 0, 0, TimeSpan.Zero);

        [Fact]
        public void Explicit_assignment_preserves_nonhuman_and_exact_boundary_provenance()
        {
            var assignmentId = Guid.NewGuid();
            var assignment = new ServicePolicyAssignment(assignmentId, Principal, Tenant, Application,
                Policy, Model, Resource);
            Assert.Equal(assignmentId, assignment.AssignmentId);
            Assert.Equal(Principal, assignment.Principal);
            Assert.Equal(Tenant, assignment.Tenant);
            Assert.Equal(Application, assignment.Application);
            Assert.Equal(Policy, assignment.PolicyVersion);
            Assert.Equal(Model, assignment.Model);
            Assert.Equal(Resource, assignment.TargetScope);
            Assert.Null(Assignment().TargetScope);
        }

        [Theory]
        [InlineData("principal-scope")]
        [InlineData("policy-scope")]
        [InlineData("policy-app")]
        [InlineData("model-scope")]
        [InlineData("model-app")]
        [InlineData("resource-tenant")]
        [InlineData("resource-app")]
        public void Foreign_coordinates_are_rejected(string variant)
        {
            var otherApplication = new ApplicationKey("other-worker");
            var otherScope = Guid.NewGuid();
            var principal = variant == "principal-scope" ?
                new ServicePrincipalReference(otherScope, Principal.ServicePrincipalId) : Principal;
            var policy = variant switch
            {
                "policy-scope" => new ManagedPolicyVersionReference(
                    new ManagedPolicyReference(otherScope, Application, Policy.Policy.PolicyId), 1),
                "policy-app" => new ManagedPolicyVersionReference(
                    new ManagedPolicyReference(Scope, otherApplication, Policy.Policy.PolicyId), 1),
                _ => Policy
            };
            var model = variant switch
            {
                "model-scope" => new ApplicationSecurityModelReference(otherScope, Application, 1),
                "model-app" => new ApplicationSecurityModelReference(Scope, otherApplication, 1),
                _ => Model
            };
            var resource = variant switch
            {
                "resource-tenant" => new ResourceScopeReference(new TenantReference(Scope, Guid.NewGuid()),
                    Application, Resource.ResourceScopeId),
                "resource-app" => new ResourceScopeReference(Tenant, otherApplication, Resource.ResourceScopeId),
                _ => Resource
            };
            Assert.ThrowsAny<ArgumentException>(() => new ServicePolicyAssignment(Guid.NewGuid(),
                principal, Tenant, Application, policy, model, resource));
        }

        [Fact]
        public void Empty_assignment_identifier_is_rejected()
        {
            Assert.ThrowsAny<ArgumentException>(() => new ServicePolicyAssignment(Guid.Empty, Principal,
                Tenant, Application, Policy, Model));
        }

        [Fact]
        public void Projected_grant_preserves_exact_published_policy_and_statement()
        {
            var assignment = Assignment();
            var statement = Statement();
            var grant = new AssignedServiceCapabilityGrant(assignment, 7,
                new ManagedPolicyVersion(Policy, Model, PublishedAt), statement);
            Assert.Same(assignment, grant.Assignment);
            Assert.Equal(7L, grant.AssignmentVersion);
            Assert.Equal(statement.StatementId, grant.StatementId);
            Assert.Equal(statement.Pattern, grant.Pattern);
        }

        [Theory]
        [InlineData("unpublished")]
        [InlineData("policy-version")]
        [InlineData("policy-model")]
        [InlineData("statement-version")]
        [InlineData("statement-model")]
        [InlineData("assignment-version")]
        public void Grant_requires_exact_published_provenance(string variant)
        {
            var otherPolicyVersion = new ManagedPolicyVersionReference(Policy.Policy, 2);
            var otherModel = new ApplicationSecurityModelReference(Scope, Application, 2);
            var published = new ManagedPolicyVersion(
                variant == "policy-version" ? otherPolicyVersion : Policy,
                variant == "policy-model" ? otherModel : Model,
                variant == "unpublished" ? null : PublishedAt);
            var statement = new ManagedPolicyStatement(Guid.NewGuid(),
                variant == "statement-version" ? otherPolicyVersion : Policy,
                variant == "statement-model" ? otherModel : Model,
                new CapabilityPattern("asset", "registry", "read"));
            Assert.ThrowsAny<ArgumentException>(() => new AssignedServiceCapabilityGrant(Assignment(),
                variant == "assignment-version" ? 0 : 1, published, statement));
        }

        private static ServicePolicyAssignment Assignment() => new(Guid.NewGuid(), Principal, Tenant,
            Application, Policy, Model);

        private static ManagedPolicyStatement Statement() => new(Guid.NewGuid(), Policy, Model,
            new CapabilityPattern("asset", "registry", "read"));
    }
}
