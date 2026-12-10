#if SERVICE_IDENTITY_NATIVE_QUALIFICATION
using IdentityAccess.Application.Authorization;
using IdentityAccess.Application.Routing;
using IdentityAccess.Authorization;
using IdentityAccess.Domain;
using IdentityAccess.Infrastructure.PostgreSql.Directory;
using IdentityAccess.Rbac;
using IdentityAccess.Rbac.MultiplexedAdapter;
using IdentityAccess.Tests.Authorization;

namespace IdentityAccess.Tests.PostgreSql
{
    /// <summary>
    /// Qualifies the shared service evaluator and real external engine for supported patterns.
    /// The projection is explicitly synthetic: current managed-policy SQL only stores concrete grants.
    /// The registered security manifest is read from the real scratch database.
    /// No synthetic projection is persisted or wired into the host operation gate.
    /// </summary>
    internal static class ServiceExternalRbacWildcardProjectionScenario
    {
        internal static async Task RunAsync(ServicePrincipalQualificationConnectionFactory factory,
            ResolvedDatabaseRoute route, RegisteredApplicationSecurityModel catalog,
            ServicePolicyAssignment assignment, MultiplexedRbacAuthorizationAdapter adapter,
            CancellationToken token)
        {
            var read = new CapabilityKey("asset", "registry", "read");
            var write = new CapabilityKey("asset", "registry", "write");
            var cases = new (CapabilityPattern Pattern, bool AllowsWrite)[]
            {
                (new CapabilityPattern("asset", "registry", "read"), false),
                (new CapabilityPattern("asset", "registry", "*"), true),
                (new CapabilityPattern("asset", "*", "read"), false),
                (new CapabilityPattern("asset", "*", "*"), true),
                (new CapabilityPattern("*", "*", "read"), false),
                (new CapabilityPattern("*", "*", "*"), true)
            };
            var catalogs = new PostgreSqlApplicationSecurityCatalogStore(factory);
            foreach (var item in cases)
            {
                var grant = new AssignedServiceCapabilityGrant(assignment, 2,
                    new ManagedPolicyVersion(assignment.PolicyVersion, assignment.Model, DateTimeOffset.UtcNow),
                    new ManagedPolicyStatement(Guid.NewGuid(), assignment.PolicyVersion, assignment.Model, item.Pattern));
                var reader = new ServiceAssignedCapabilityReaderFake(() => [grant]);
                var evaluator = new ServiceCapabilityAuthorizationEvaluator(catalogs, reader,
                    new RbacTrnCompiler(), adapter);
                async Task<IdentityAuthorizationResult> EvaluateAsync(CapabilityKey capability) =>
                    await evaluator.EvaluateConfirmedOnRouteAsync(new ServiceAuthorizationRequest(
                        assignment.Principal, assignment.Tenant, catalog.Reference, catalog.ManifestSha256,
                        catalog.Manifest.RbacProject, "services", capability), route, token);

                Assert.Equal(IdentityAuthorizationDecision.Allowed, (await EvaluateAsync(read)).Decision);
                Assert.Equal(item.AllowsWrite ? IdentityAuthorizationDecision.Allowed :
                    IdentityAuthorizationDecision.Denied, (await EvaluateAsync(write)).Decision);
                Assert.Equal(item.AllowsWrite ? 4 : 3, reader.Calls);
            }
        }
    }
}
#endif
