#if SERVICE_IDENTITY_NATIVE_QUALIFICATION
using System.Security.Cryptography;
using IdentityAccess.Api.Security;
using IdentityAccess.Application.Authentication;
using IdentityAccess.Application.Routing;
using IdentityAccess.Application.Security;
using IdentityAccess.Authorization;
using IdentityAccess.Domain;
using IdentityAccess.Infrastructure.Authentication;
using IdentityAccess.Infrastructure.PostgreSql;
using IdentityAccess.Infrastructure.PostgreSql.Directory;
using IdentityAccess.Infrastructure.PostgreSql.Security;
using IdentityAccess.Rbac;
using IdentityAccess.Rbac.MultiplexedAdapter;
using IdentityAccess.Tests.Authentication;
using IdentityAccess.Tests.Authorization;
using Npgsql;

namespace IdentityAccess.Tests.PostgreSql
{
    /// <summary>Signed assertion, durable bearer and persisted grants through the internal host gate.</summary>
    internal static class ServiceOperationNativeScenario
    {
        internal const string Issuer = "https://identity.example.test";

        internal static async Task<(ServiceClientPlacement Placement, ServiceClientKeyRegistration Key,
            PostgreSqlServiceAccessTokenStore Store, Func<ServiceAccessTokenService> CreateTokens)> PrepareClientAsync(
            IdentityAccess.Application.Storage.IIdentityDatabaseConnectionFactory factory,
            ResolvedDatabaseRoute route, ServicePrincipalReference principal, RSA rsa, CancellationToken token,
            ServiceClientPlacement? sibling = null)
        {
            var placement = new ServiceClientPlacement(Guid.NewGuid(), principal, route.Request.Application);
            var principals = new PostgreSqlServicePrincipalDirectoryStore(factory);
            var clients = new PostgreSqlServiceClientDirectoryStore(factory, new RsaServiceClientPublicKeyValidator());
            await clients.CreateClientAsync(route, placement, token);
            await clients.TransitionClientAsync(route, placement, ServiceClientStatus.Pending,
                ServiceClientStatus.Active, 1, token);

            var der = rsa.ExportSubjectPublicKeyInfo();
            var now = DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.ToUnixTimeSeconds());
            var key = new ServiceClientKeyRegistration(placement.RegistrationId, principal, placement.Application,
                Guid.NewGuid(), Convert.ToHexString(SHA256.HashData(der)).ToLowerInvariant(),
                now.AddHours(-1), now.AddHours(1));
            await clients.CreateKeyAsync(route, placement, key, der, token);
            await clients.TransitionKeyAsync(route, placement, key.KeyId, ServiceClientKeyStatus.Pending,
                ServiceClientKeyStatus.Active, 1, token);

            var inventory = ServiceClientInventorySnapshot.Create(Issuer, 1, sibling is null ? [placement] : [placement, sibling]);
            var tokenStore = new PostgreSqlServiceAccessTokenStore(factory);
            ServiceAccessTokenService TokenService() => new(new OidcOptions { Issuer = Issuer },
                inventory, inventory.Revision, inventory.Sha256,
                new ConfiguredAuthenticationClientRegistry([new AuthenticationClientRegistration(
                    "fixture-human", new ApplicationKey("human-app"), "login-context",
                    ["https://fixture.example.test/callback"])]),
                new ServicePrincipalTestRouteResolver(route), principals, clients,
                new PostgreSqlServiceAssertionReplayStore(factory), tokenStore, TimeProvider.System);

            return (placement, key, tokenStore, TokenService);
        }

        public static async Task RunAsync(ServicePrincipalQualificationConnectionFactory factory,
            ResolvedDatabaseRoute route, RegisteredApplicationSecurityModel catalog,
            ServicePolicyAssignment tenantAssignment, ServicePolicyAssignment resourceAssignment,
            ResourceScopeReference otherResource, TenantReference otherTenant,
            MultiplexedRbacAuthorizationAdapter externalRbac, CancellationToken token)
        {
            await using var native = await factory.OpenNativeAsync(route, token);
            var historical = await HistoricalAsync(native, token);
            var migrator = new PostgreSqlSchemaMigrator(factory);
            await migrator.MigrateWithStagedServiceAuditAsync(route, token);
            await migrator.MigrateWithStagedServiceAuditAsync(route, token);
            Assert.Equal(historical, await HistoricalAsync(native, token));
            var earlier = await Assert.ThrowsAsync<PostgreSqlStorageException>(() =>
                migrator.MigrateWithStagedServiceAssignmentsAsync(route, token));
            Assert.Equal(PostgreSqlStorageFailure.MigrationIntegrityViolation, earlier.Failure);
            await using (var version = new NpgsqlCommand("""
                SELECT checksum FROM identity_access.schema_migrations
                WHERE version = 34 AND name = '0034_service_authorization_audit.sql';
                """, native))
            {
                Assert.Equal(PostgreSqlSchemaMigrator.LoadStagedServiceAuditMigration().Checksum,
                    (string?)await version.ExecuteScalarAsync(token));
            }

            var principal = tenantAssignment.Principal;
            var principals = new PostgreSqlServicePrincipalDirectoryStore(factory);
            var tenant = tenantAssignment.Tenant;
            var resource = resourceAssignment.TargetScope
                ?? throw new InvalidOperationException("Expected exact resource fixture.");
            using var rsa = RSA.Create(2048);
            var (placement, key, tokenStore, createTokens) = await PrepareClientAsync(factory, route, principal, rsa, token);
            ServiceAccessTokenService TokenService() => createTokens();

            var read = new CapabilityKey("asset", "registry", "read");
            var write = new CapabilityKey("asset", "registry", "write");
            var definitions = new[]
            {
                new ServiceOperationDefinition("read-resource", catalog.Reference, catalog.ManifestSha256,
                    "fixture", "services", read, true),
                new ServiceOperationDefinition("read-tenant", catalog.Reference, catalog.ManifestSha256,
                    "fixture", "services", read, false),
                new ServiceOperationDefinition("write-resource", catalog.Reference, catalog.ManifestSha256,
                    "fixture", "services", write, true),
                new ServiceOperationDefinition("write-tenant", catalog.Reference, catalog.ManifestSha256,
                    "fixture", "services", write, false)
            };
            var auditWriter = new PostgreSqlServiceAuthorizationAuditWriter(factory);
            ServiceOperationAuthorizationGate Gate(IRbacAuthorizationAdapter? adapter = null,
                IServiceAuthorizationAuditWriter? audit = null) =>
                new(TokenService(), new ServiceCapabilityAuthorizationEvaluator(
                    new PostgreSqlApplicationSecurityCatalogStore(factory),
                    new PostgreSqlServiceAssignedCapabilityReader(factory), new RbacTrnCompiler(),
                    adapter ?? externalRbac), definitions, audit ?? auditWriter);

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
            var revokeGrant = new ServiceOperationNativeRbacGate(externalRbac, async ct =>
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
            var revokeBearer = new ServiceOperationNativeRbacGate(externalRbac, async ct =>
                Assert.True(await tokenStore.TryRevokeAsync(route, placement, first.TokenId, ct)));
            var tokenChanged = await Gate(revokeBearer).AuthorizeAsync(bearer, "read-tenant", tenant, null, token);
            Assert.Equal(ServiceOperationAuthorizationDecision.Unauthenticated, tokenChanged.Decision);
            Assert.Null(tokenChanged.Admission);

            var second = await IssueAsync();
            Assert.Equal(ServiceOperationAuthorizationDecision.Allowed,
                (await Gate().AuthorizeAsync(second.RevealBearer(), "read-tenant", tenant, null, token)).Decision);
            Assert.Equal(ServiceOperationAuthorizationDecision.Denied,
                (await Gate().AuthorizeAsync(second.RevealBearer(), "read-resource", tenant, resource, token)).Decision);

            var unavailable = await Gate(audit: new ServiceAuthorizationAuditWriterFake { Result = false })
                .AuthorizeAsync(second.RevealBearer(), "read-tenant", tenant, null, token);
            Assert.Equal(ServiceOperationAuthorizationDecision.TechnicalFailure, unavailable.Decision);
            Assert.Equal(ServiceOperationAuthorizationFailure.AuditUnavailable, unavailable.Failure);
            Assert.Null(unavailable.Admission);

            var missing = new MultiplexedRbacAuthorizationAdapter(new MultiplexedRbacAdapterOptions(
                Path.Combine(Path.GetTempPath(), "identity-service-rbac-missing-" + Guid.NewGuid().ToString("N"))));
            var rbacFailure = await Gate(missing)
                .AuthorizeAsync(second.RevealBearer(), "read-tenant", tenant, null, token);
            Assert.Equal(ServiceOperationAuthorizationDecision.TechnicalFailure, rbacFailure.Decision);
            Assert.Equal(ServiceOperationAuthorizationFailure.AuthorizationUnavailable, rbacFailure.Failure);
            Assert.Equal(RbacAuthorizationFailureCode.ExternalBinariesMissing, rbacFailure.RbacResult?.RbacFailureCode);
            Assert.Null(rbacFailure.Admission);

            // Every request has the same nonempty persisted read grant. Alternating concrete
            // read/write capabilities therefore exercise the real adapter, not an empty projection.
            var decisions = await Task.WhenAll(Enumerable.Range(0, 12).Select(async i =>
            {
                var allow = i % 2 == 0;
                var result = await Gate().AuthorizeAsync(second.RevealBearer(),
                    allow ? "read-tenant" : "write-tenant", tenant, null, token);
                Assert.Equal(allow ? ServiceOperationAuthorizationDecision.Allowed :
                    ServiceOperationAuthorizationDecision.Denied, result.Decision);
                if (allow)
                {
                    var evidence = Assert.IsType<ServiceOperationAdmission>(result.Admission);
                    Assert.Equal(second.TokenId, evidence.Actor.TokenId);
                    Assert.Equal(principal, evidence.Actor.Principal);
                    Assert.NotEqual(Guid.Empty, evidence.AuditEventId);
                    return evidence.AuditEventId;
                }
                Assert.Null(result.Admission);
                return Guid.Empty;
            }));
            Assert.Equal(6, decisions.Where(id => id != Guid.Empty).Distinct().Count());

            await ServiceExternalRbacWildcardProjectionScenario.RunAsync(factory, route, catalog,
                tenantAssignment, externalRbac, token);

            await principals.TransitionAsync(route, principal, ServicePrincipalStatus.Active,
                ServicePrincipalStatus.Suspended, 4, token);
            Assert.Equal(ServiceOperationAuthorizationDecision.Unauthenticated,
                (await Gate().AuthorizeAsync(second.RevealBearer(), "read-tenant", tenant, null, token)).Decision);

            // Initially unauthenticated calls and failed audit writes never acquire actor evidence.
            // Allowed rows describe checked evaluations, not a subsequent business effect.
            await using (var inspect = new NpgsqlCommand("""
                SELECT decision, count(*) FROM identity_access.service_authorization_events
                WHERE identity_scope_id = @scope AND application_key = @app
                  AND service_principal_id = @principal AND client_registration_id = @client
                GROUP BY decision ORDER BY decision;
                """, native))
            {
                inspect.Parameters.AddWithValue("scope", principal.IdentityScopeId);
                inspect.Parameters.AddWithValue("app", placement.Application.Value);
                inspect.Parameters.AddWithValue("principal", principal.ServicePrincipalId);
                inspect.Parameters.AddWithValue("client", placement.RegistrationId);
                var counts = new Dictionary<short, long>();
                await using var rows = await inspect.ExecuteReaderAsync(token);
                while (await rows.ReadAsync(token))
                    counts.Add(rows.GetInt16(0), rows.GetInt64(1));
                Assert.Equal(4, counts.Count);
                Assert.Equal(1L, counts[(short)ServiceAuthorizationAuditDecision.Unauthenticated]);
                Assert.Equal(13L, counts[(short)ServiceAuthorizationAuditDecision.Denied]);
                Assert.Equal(1L, counts[(short)ServiceAuthorizationAuditDecision.TechnicalFailure]);
                Assert.Equal(10L, counts[(short)ServiceAuthorizationAuditDecision.Allowed]);
            }
            await using (var details = new NpgsqlCommand("""
                SELECT count(*) FROM identity_access.service_authorization_events
                WHERE event_id = @event AND token_id = @token AND operation_key = 'read-resource' AND decision = 4
                  AND tenant_id = @tenant AND resource_scope_id = @resource AND model_version = @model
                  AND capability_resource = 'asset' AND capability_feature = 'registry' AND capability_action = 'read';
                """, native))
            {
                details.Parameters.AddWithValue("event", admission.AuditEventId);
                details.Parameters.AddWithValue("token", first.TokenId);
                details.Parameters.AddWithValue("tenant", tenant.TenantId);
                details.Parameters.AddWithValue("resource", resource.ResourceScopeId);
                details.Parameters.AddWithValue("model", catalog.Reference.Version);
                Assert.Equal(1L, (long)(await details.ExecuteScalarAsync(token)
                    ?? throw new InvalidOperationException("Missing audit count.")));
            }

            // Audit evidence is retained and exact-token actor provenance is enforced.
            var foreignPlacement = new ServiceClientPlacement(Guid.NewGuid(), principal, placement.Application);
            var invalidActor = new ServiceAuthorizationAuditEvent(Guid.NewGuid(), foreignPlacement, first.TokenId,
                null, null, null, null, null, ServiceAuthorizationAuditDecision.Denied);
            var invalid = await Assert.ThrowsAsync<PostgresException>(() =>
                auditWriter.TryWriteAsync(route, invalidActor, token));
            Assert.Equal("23503", invalid.SqlState);

            var duplicate = new ServiceAuthorizationAuditEvent(Guid.NewGuid(), placement, first.TokenId,
                null, null, null, null, null, ServiceAuthorizationAuditDecision.Denied);
            Assert.True(await auditWriter.TryWriteAsync(route, duplicate, token));
            Assert.False(await auditWriter.TryWriteAsync(route, duplicate, token));
            foreach (var sql in new[]
            {
                "DELETE FROM identity_access.service_authorization_events WHERE event_id = @id;",
                "UPDATE identity_access.service_authorization_events SET decision = 2 WHERE event_id = @id;",
                "TRUNCATE identity_access.service_authorization_events;"
            })
            {
                await using var command = new NpgsqlCommand(sql, native);
                if (sql.Contains("@id", StringComparison.Ordinal))
                    command.Parameters.AddWithValue("id", duplicate.EventId);
                var refused = await Assert.ThrowsAsync<PostgresException>(() => command.ExecuteNonQueryAsync(token));
                Assert.Equal("55000", refused.SqlState);
            }
        }

        private static async Task<string> HistoricalAsync(NpgsqlConnection connection, CancellationToken token)
        {
            await using var command = new NpgsqlCommand("""
                SELECT jsonb_agg(to_jsonb(m) ORDER BY version)::text
                FROM identity_access.schema_migrations AS m WHERE version <= 33;
                """, connection);
            return (string)(await command.ExecuteScalarAsync(token)
                ?? throw new InvalidOperationException("Missing historical migration metadata."));
        }
    }
}
#endif
