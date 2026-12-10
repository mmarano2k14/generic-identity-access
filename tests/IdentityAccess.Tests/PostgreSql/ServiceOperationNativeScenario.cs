#if SERVICE_IDENTITY_NATIVE_QUALIFICATION
using System.Security.Cryptography;
using IdentityAccess.Api.Security;
using IdentityAccess.Application.Authentication;
using IdentityAccess.Application.Routing;
using IdentityAccess.Authorization;
using IdentityAccess.Domain;
using IdentityAccess.Infrastructure.Authentication;
using IdentityAccess.Infrastructure.PostgreSql.Directory;
using IdentityAccess.Rbac;
using IdentityAccess.Tests.Authentication;
using IdentityAccess.Tests.Authorization;

namespace IdentityAccess.Tests.PostgreSql
{
    /// <summary>Signed assertion, durable bearer and persisted grants through the internal host gate.</summary>
    internal static class ServiceOperationNativeScenario
    {
        private const string Issuer = "https://identity.example.test";

        public static async Task RunAsync(ServicePrincipalQualificationConnectionFactory factory,
            ResolvedDatabaseRoute route, RegisteredApplicationSecurityModel catalog,
            ServicePolicyAssignment tenantAssignment, ServicePolicyAssignment resourceAssignment,
            ResourceScopeReference otherResource, TenantReference otherTenant, CancellationToken token)
        {
            var principal = tenantAssignment.Principal;
            var tenant = tenantAssignment.Tenant;
            var resource = resourceAssignment.TargetScope
                ?? throw new InvalidOperationException("Expected exact resource fixture.");
            var placement = new ServiceClientPlacement(Guid.NewGuid(), principal, tenantAssignment.Application);
            var principals = new PostgreSqlServicePrincipalDirectoryStore(factory);
            var clients = new PostgreSqlServiceClientDirectoryStore(factory, new RsaServiceClientPublicKeyValidator());
            await clients.CreateClientAsync(route, placement, token);
            await clients.TransitionClientAsync(route, placement, ServiceClientStatus.Pending,
                ServiceClientStatus.Active, 1, token);

            using var rsa = RSA.Create(2048);
            var der = rsa.ExportSubjectPublicKeyInfo();
            var now = DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.ToUnixTimeSeconds());
            var key = new ServiceClientKeyRegistration(placement.RegistrationId, principal, placement.Application,
                Guid.NewGuid(), Convert.ToHexString(SHA256.HashData(der)).ToLowerInvariant(),
                now.AddHours(-1), now.AddHours(1));
            await clients.CreateKeyAsync(route, placement, key, der, token);
            await clients.TransitionKeyAsync(route, placement, key.KeyId, ServiceClientKeyStatus.Pending,
                ServiceClientKeyStatus.Active, 1, token);

            var inventory = ServiceClientInventorySnapshot.Create(Issuer, 1, [placement]);
            var tokenStore = new PostgreSqlServiceAccessTokenStore(factory);
            ServiceAccessTokenService TokenService() => new(new OidcOptions { Issuer = Issuer },
                inventory, inventory.Revision, inventory.Sha256,
                new ConfiguredAuthenticationClientRegistry([new AuthenticationClientRegistration(
                    "fixture-human", new ApplicationKey("human-app"), "login-context",
                    ["https://fixture.example.test/callback"])]),
                new ServicePrincipalTestRouteResolver(route), principals, clients,
                new PostgreSqlServiceAssertionReplayStore(factory), tokenStore, TimeProvider.System);

            var read = new CapabilityKey("asset", "registry", "read");
            var write = new CapabilityKey("asset", "registry", "write");
            var definitions = new[]
            {
                new ServiceOperationDefinition("read-resource", catalog.Reference, catalog.ManifestSha256,
                    "fixture", "services", read, true),
                new ServiceOperationDefinition("read-tenant", catalog.Reference, catalog.ManifestSha256,
                    "fixture", "services", read, false),
                new ServiceOperationDefinition("write-resource", catalog.Reference, catalog.ManifestSha256,
                    "fixture", "services", write, true)
            };
            ServiceOperationAuthorizationGate Gate(IRbacAuthorizationAdapter? adapter = null) =>
                new(TokenService(), new ServiceCapabilityAuthorizationEvaluator(
                    new PostgreSqlApplicationSecurityCatalogStore(factory),
                    new PostgreSqlServiceAssignedCapabilityReader(factory), new RbacTrnCompiler(),
                    adapter ?? new ServicePrincipalQualificationExactRbacAdapter()), definitions);

            async Task<IssuedServiceAccessToken> IssueAsync()
            {
                var time = DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.ToUnixTimeSeconds());
                var assertion = ServiceAssertionTestSigner.Sign(rsa, key.KeyId, placement.ClientId, Issuer,
                    Guid.NewGuid(), time.AddSeconds(-5), time.AddSeconds(-2), time.AddSeconds(100));
                var issued = await TokenService().TryIssueAsync(placement.ClientId, assertion, token);
                Assert.NotNull(issued);
                return issued;
            }

            var first = await IssueAsync();
            var bearer = first.RevealBearer();
            var gate = Gate();
            var allowed = await gate.AuthorizeAsync(bearer, "read-resource", tenant, resource, token);
            Assert.Equal(ServiceOperationAuthorizationDecision.Allowed, allowed.Decision);
            var admission = Assert.IsType<ServiceOperationAdmission>(allowed.Admission);
            Assert.Equal(principal, admission.Actor.Principal);
            Assert.Equal(first.TokenId, admission.Actor.TokenId);
            Assert.Equal(resource, admission.Request.ResourceScope);
            Assert.Same(route, admission.Actor.Route);

            Assert.Equal(ServiceOperationAuthorizationDecision.Allowed,
                (await Gate().AuthorizeAsync(bearer, "read-tenant", tenant, null, token)).Decision);
            Assert.Equal(ServiceOperationAuthorizationDecision.Denied,
                (await gate.AuthorizeAsync(bearer, "write-resource", tenant, resource, token)).Decision);
            Assert.Equal(ServiceOperationAuthorizationDecision.Denied,
                (await gate.AuthorizeAsync(bearer, "read-resource", tenant, otherResource, token)).Decision);
            Assert.Equal(ServiceOperationAuthorizationDecision.Denied,
                (await gate.AuthorizeAsync(bearer, "read-tenant", otherTenant, null, token)).Decision);
            Assert.Equal(ServiceOperationAuthorizationDecision.Denied,
                (await gate.AuthorizeAsync(bearer, "not-registered", tenant, resource, token)).Decision);
            Assert.Equal(ServiceOperationAuthorizationDecision.Unauthenticated,
                (await gate.AuthorizeAsync("invalid", "read-resource", tenant, resource, token)).Decision);

            // Revoke a real grant between the external decision boundary and its confirmation.
            var assignments = new PostgreSqlServicePolicyAssignmentStore(factory);
            var revokeGrant = new ServiceOperationNativeRbacGate(async ct =>
            {
                Assert.Equal(3L, await assignments.TransitionAsync(route, resourceAssignment,
                    ServicePolicyAssignmentStatus.Active, ServicePolicyAssignmentStatus.Revoked, 2, ct));
            });
            var grantChanged = await Gate(revokeGrant).AuthorizeAsync(bearer, "read-resource", tenant, resource, token);
            Assert.Equal(ServiceOperationAuthorizationDecision.Denied, grantChanged.Decision);
            Assert.Null(grantChanged.Admission);
            Assert.Equal(ServiceOperationAuthorizationDecision.Denied,
                (await Gate().AuthorizeAsync(bearer, "read-resource", tenant, resource, token)).Decision);
            Assert.Equal(ServiceOperationAuthorizationDecision.Allowed,
                (await Gate().AuthorizeAsync(bearer, "read-tenant", tenant, null, token)).Decision);

            // Token-specific revocation during RBAC must not be masked by unchanged grants.
            var revokeBearer = new ServiceOperationNativeRbacGate(async ct =>
                Assert.True(await tokenStore.TryRevokeAsync(route, placement, first.TokenId, ct)));
            var tokenChanged = await Gate(revokeBearer).AuthorizeAsync(bearer, "read-tenant", tenant, null, token);
            Assert.Equal(ServiceOperationAuthorizationDecision.Unauthenticated, tokenChanged.Decision);
            Assert.Null(tokenChanged.Admission);

            var second = await IssueAsync();
            Assert.Equal(ServiceOperationAuthorizationDecision.Allowed,
                (await Gate().AuthorizeAsync(second.RevealBearer(), "read-tenant", tenant, null, token)).Decision);
            Assert.Equal(ServiceOperationAuthorizationDecision.Denied,
                (await Gate().AuthorizeAsync(second.RevealBearer(), "read-resource", tenant, resource, token)).Decision);

            await principals.TransitionAsync(route, principal, ServicePrincipalStatus.Active,
                ServicePrincipalStatus.Suspended, 4, token);
            Assert.Equal(ServiceOperationAuthorizationDecision.Unauthenticated,
                (await Gate().AuthorizeAsync(second.RevealBearer(), "read-tenant", tenant, null, token)).Decision);
        }
    }
}
#endif
