#if SERVICE_IDENTITY_NATIVE_QUALIFICATION
using IdentityAccess.Application.Administration;
using IdentityAccess.Application.Routing;
using IdentityAccess.Application.Storage;
using IdentityAccess.Authorization;
using IdentityAccess.Domain;
using IdentityAccess.Infrastructure.PostgreSql;
using IdentityAccess.Infrastructure.PostgreSql.Directory;
using IdentityAccess.Rbac;
using IdentityAccess.Rbac.MultiplexedAdapter;
using Npgsql;

namespace IdentityAccess.Tests.PostgreSql
{
    /// <summary>
    /// Real assignment lifecycle and projection against existing managed policies in the
    /// isolated scratch database. Earlier assignment checks use the exact test adapter; the
    /// final operation scenario requires the real pinned external adapter.
    /// </summary>
    internal static class ServicePolicyAssignmentNativeScenario
    {
        public static async Task RunAsync(ServicePrincipalQualificationConnectionFactory factory,
            ResolvedDatabaseRoute route, MultiplexedRbacAuthorizationAdapter externalRbac, CancellationToken token)
        {
            await using var native = await factory.OpenNativeAsync(route, token);
            var historical = await HistoricalAsync(native, token);
            var migrator = new PostgreSqlSchemaMigrator(factory);
            await migrator.MigrateWithStagedServiceAssignmentsAsync(route, token);
            await migrator.MigrateWithStagedServiceAssignmentsAsync(route, token);
            Assert.Equal(historical, await HistoricalAsync(native, token));
            var earlier = await Assert.ThrowsAsync<PostgreSqlStorageException>(() =>
                migrator.MigrateWithStagedServiceTokensAsync(route, token));
            Assert.Equal(PostgreSqlStorageFailure.MigrationIntegrityViolation, earlier.Failure);
            await using (var version = new NpgsqlCommand("""
                SELECT checksum FROM identity_access.schema_migrations
                WHERE version = 33 AND name = '0033_service_policy_assignments.sql';
                """, native))
            {
                Assert.Equal(PostgreSqlSchemaMigrator.LoadStagedServiceAssignmentMigration().Checksum,
                    (string?)await version.ExecuteScalarAsync(token));
            }

            // Use distinct logical coordinates from earlier scenarios on the same scratch database.
            route = new ResolvedDatabaseRoute(new DatabaseRouteRequest(new ApplicationKey("assignment-worker"),
                Guid.NewGuid()), route.DestinationKey, route.ConnectionSecretReference,
                route.ConfigurationRevision, route.RouteVersion);
            var scope = route.Request.IdentityScopeId;
            var app = route.Request.Application;
            var principal = new ServicePrincipalReference(scope, Guid.NewGuid());
            var anotherPrincipal = new ServicePrincipalReference(scope, Guid.NewGuid());
            var tenant = new TenantReference(scope, Guid.NewGuid());
            var anotherTenant = new TenantReference(scope, Guid.NewGuid());
            var capability = new CapabilityKey("asset", "registry", "read");
            var write = new CapabilityKey("asset", "registry", "write");
            var catalogs = new PostgreSqlApplicationSecurityCatalogStore(factory);
            var manifest = new ApplicationSecurityManifest(1, app, 1, "fixture", ["services"],
                [new ApplicationSecurityManifestCapability(capability, "Read asset"),
                 new ApplicationSecurityManifestCapability(write, "Write asset")]);
            var pin = new ApplicationSecurityManifestFingerprint().Compute(manifest);
            var registered = await catalogs.RegisterAsync(route,
                new RegisteredApplicationSecurityModel(scope, manifest, pin), token);
            var model = registered.Reference;

            var principals = new PostgreSqlServicePrincipalDirectoryStore(factory);
            var tenants = new PostgreSqlTenantDirectoryStore(factory);
            await principals.CreateAsync(route, new ServicePrincipal(principal, app, "Assignment fixture"), token);
            await principals.TransitionAsync(route, principal, ServicePrincipalStatus.Pending,
                ServicePrincipalStatus.Active, 1, token);
            await principals.CreateAsync(route, new ServicePrincipal(anotherPrincipal, app, "Other fixture"), token);
            await principals.TransitionAsync(route, anotherPrincipal, ServicePrincipalStatus.Pending,
                ServicePrincipalStatus.Active, 1, token);
            await tenants.CreateAsync(route, new Tenant(tenant, "Fixture tenant"), token);
            await tenants.CreateAsync(route, new Tenant(anotherTenant, "Other tenant"), token);

            var resource = new ResourceScopeReference(tenant, app, Guid.NewGuid());
            var otherResource = new ResourceScopeReference(tenant, app, Guid.NewGuid());
            var type = new ResourceScopeTypeKey("fixture-asset");
            await using (var seed = new NpgsqlCommand("""
                INSERT INTO identity_access.application_scope_types
                    (identity_scope_id, application_key, model_version, scope_type_key, display_name,
                     can_attach_to_tenant)
                VALUES (@scope, @app, @model, @type, 'Fixture resource type', TRUE);
                """, native))
            {
                seed.Parameters.AddWithValue("scope", scope);
                seed.Parameters.AddWithValue("app", app.Value);
                seed.Parameters.AddWithValue("model", model.Version);
                seed.Parameters.AddWithValue("type", type.Value);
                await seed.ExecuteNonQueryAsync(token);
            }
            var resources = new PostgreSqlResourceScopeStore(factory);
            await resources.CreateAsync(route, new ResourceScope(resource, model.Version, type,
                "fixture-one", "Resource one", null), token);
            await resources.CreateAsync(route, new ResourceScope(otherResource, model.Version, type,
                "fixture-two", "Resource two", null), token);

            var policy = new ManagedPolicyReference(scope, app, Guid.NewGuid());
            var policyKey = new ManagedPolicyKey("fixture-" + policy.PolicyId.ToString("N"));
            var policies = new PostgreSqlManagedPolicyStore(factory);
            var versions = new PostgreSqlManagedPolicyVersionStore(factory);
            var statements = new PostgreSqlManagedPolicyStatementStore(factory);
            await policies.CreateAsync(route, new ManagedPolicy(policy, policyKey, "Fixture policy"), token);
            var policyVersion = new ManagedPolicyVersionReference(policy, 1);
            var statement = new ManagedPolicyStatement(Guid.NewGuid(), policyVersion, model,
                new CapabilityPattern(capability));
            await versions.CreateAsync(route, new ManagedPolicyVersion(policyVersion, model), token);
            await statements.AddAsync(route, statement, token);

            // Migration 0023 retains a concrete capability foreign key for managed-policy statements.
            // Verify the actual database boundary rather than claiming persistent wildcard support.
            var wildcard = new ManagedPolicyStatement(Guid.NewGuid(), policyVersion, model,
                new CapabilityPattern("asset", "registry", "*"));
            var wildcardRefused = await Assert.ThrowsAsync<PostgresException>(() =>
                statements.AddAsync(route, wildcard, token));
            Assert.Equal("23503", wildcardRefused.SqlState);
            Assert.Equal("fk_managed_policy_statements_capability", wildcardRefused.ConstraintName);

            var storeA = new PostgreSqlServicePolicyAssignmentStore(factory);
            var storeB = new PostgreSqlServicePolicyAssignmentStore(factory);
            var reader = new PostgreSqlServiceAssignedCapabilityReader(factory);
            ServicePolicyAssignment Assignment(ResourceScopeReference? target = null) =>
                new(Guid.NewGuid(), principal, tenant, app, policyVersion, model, target);
            Task<IReadOnlyList<IdentityAccess.Application.Authorization.AssignedServiceCapabilityGrant>> Grants(
                ResourceScopeReference? target = null) =>
                reader.ListAsync(route, principal, tenant, app, model, target, token);

            var tenantAssignment = Assignment();
            var draft = await Assert.ThrowsAsync<PostgresException>(() => storeA.CreateAsync(route, tenantAssignment, token));
            Assert.Equal("23514", draft.SqlState);
            Assert.Empty(await Grants());
            Assert.NotNull(await versions.PublishAsync(route, policyVersion, token));

            Assert.Equal(1L, await storeA.CreateAsync(route, tenantAssignment, token));
            var pending = await storeA.GetAsync(route, tenantAssignment, token);
            Assert.NotNull(pending);
            Assert.Equal(ServicePolicyAssignmentStatus.Pending, pending.Value.Status);
            Assert.Empty(await Grants());
            await Assert.ThrowsAsync<IdentityConcurrencyException>(() => storeB.CreateAsync(route, Assignment(), token));

            async Task<bool> TransitionAsync(PostgreSqlServicePolicyAssignmentStore store,
                ServicePolicyAssignment assignment, ServicePolicyAssignmentStatus from,
                ServicePolicyAssignmentStatus to, long version)
            {
                try
                {
                    Assert.Equal(version + 1, await store.TransitionAsync(route, assignment, from, to, version, token));
                    return true;
                }
                catch (IdentityConcurrencyException) { return false; }
            }

            var activation = await Task.WhenAll(
                TransitionAsync(storeA, tenantAssignment, ServicePolicyAssignmentStatus.Pending, ServicePolicyAssignmentStatus.Active, 1),
                TransitionAsync(storeB, tenantAssignment, ServicePolicyAssignmentStatus.Pending, ServicePolicyAssignmentStatus.Active, 1));
            Assert.Single(activation, accepted => accepted);
            var grant = Assert.Single(await Grants());
            Assert.Equal(tenantAssignment, grant.Assignment);
            Assert.Equal(2L, grant.AssignmentVersion);
            Assert.Equal(statement.StatementId, grant.StatementId);
            Assert.Equal(statement.Pattern, grant.Pattern);
            Assert.Empty(await Grants(resource));
            Assert.Empty(await reader.ListAsync(route, principal, anotherTenant, app, model, null, token));
            Assert.Empty(await reader.ListAsync(route, anotherPrincipal, tenant, app, model, null, token));
            Assert.Empty(await reader.ListAsync(route, principal, tenant, app,
                new ApplicationSecurityModelReference(scope, app, 2), null, token));

            var resourceAssignment = Assignment(resource);
            await storeA.CreateAsync(route, resourceAssignment, token);
            await storeA.TransitionAsync(route, resourceAssignment, ServicePolicyAssignmentStatus.Pending,
                ServicePolicyAssignmentStatus.Active, 1, token);
            Assert.Equal(resourceAssignment, Assert.Single(await Grants(resource)).Assignment);
            Assert.Equal(tenantAssignment, Assert.Single(await Grants()).Assignment);
            Assert.Empty(await Grants(otherResource));

            var evaluator = new ServiceCapabilityAuthorizationEvaluator(catalogs, reader, new RbacTrnCompiler(),
                new ServicePrincipalQualificationExactRbacAdapter());
            var readResult = await evaluator.EvaluateOnRouteAsync(new ServiceAuthorizationRequest(principal,
                tenant, model, pin, "fixture", "services", capability, resource), route, token);
            Assert.Equal(IdentityAuthorizationDecision.Allowed, readResult.Decision);
            var writeResult = await evaluator.EvaluateOnRouteAsync(new ServiceAuthorizationRequest(principal,
                tenant, model, pin, "fixture", "services", write, resource), route, token);
            Assert.Equal(IdentityAuthorizationDecision.Denied, writeResult.Decision);

            await resources.UpdateAsync(route, new ResourceScope(resource, model.Version, type,
                "fixture-one", "Resource one", null, ResourceScopeStatus.Disabled), 1, token);
            Assert.Empty(await Grants(resource));
            Assert.Single(await Grants());
            await resources.UpdateAsync(route, new ResourceScope(resource, model.Version, type,
                "fixture-one", "Resource one", null), 2, token);
            Assert.Single(await Grants(resource));

            await tenants.UpdateAsync(route, new Tenant(tenant, "Fixture tenant", TenantStatus.Suspended), 1, token);
            Assert.Empty(await Grants());
            Assert.Empty(await Grants(resource));
            await tenants.UpdateAsync(route, new Tenant(tenant, "Fixture tenant"), 2, token);
            Assert.Single(await Grants());

            await policies.UpdateAsync(route, new ManagedPolicy(policy, policyKey, "Fixture policy",
                PolicyStatus.Suspended), 1, token);
            Assert.Empty(await Grants());
            Assert.Empty(await Grants(resource));
            await policies.UpdateAsync(route, new ManagedPolicy(policy, policyKey, "Fixture policy"), 2, token);
            Assert.Single(await Grants());

            var awaitingActivation = Assignment(otherResource);
            Assert.Equal(1L, await storeA.CreateAsync(route, awaitingActivation, token));
            await principals.TransitionAsync(route, principal, ServicePrincipalStatus.Active,
                ServicePrincipalStatus.Suspended, 2, token);
            Assert.Empty(await Grants());
            Assert.Empty(await Grants(resource));
            var inactive = await Assert.ThrowsAsync<PostgresException>(() => storeA.TransitionAsync(route,
                awaitingActivation, ServicePolicyAssignmentStatus.Pending, ServicePolicyAssignmentStatus.Active, 1, token));
            Assert.Equal("23514", inactive.SqlState);
            Assert.Equal(2L, await storeA.TransitionAsync(route, awaitingActivation, ServicePolicyAssignmentStatus.Pending,
                ServicePolicyAssignmentStatus.Revoked, 1, token));
            var revocation = await Task.WhenAll(
                TransitionAsync(storeA, tenantAssignment, ServicePolicyAssignmentStatus.Active, ServicePolicyAssignmentStatus.Revoked, 2),
                TransitionAsync(storeB, tenantAssignment, ServicePolicyAssignmentStatus.Active, ServicePolicyAssignmentStatus.Revoked, 2));
            Assert.Single(revocation, accepted => accepted);
            await principals.TransitionAsync(route, principal, ServicePrincipalStatus.Suspended,
                ServicePrincipalStatus.Active, 3, token);
            Assert.Empty(await Grants());
            Assert.Single(await Grants(resource));
            var retained = await storeB.GetAsync(route, tenantAssignment, token);
            Assert.NotNull(retained);
            Assert.Equal(3L, retained.Version);
            Assert.Equal(ServicePolicyAssignmentStatus.Revoked, retained.Value.Status);
            await Assert.ThrowsAsync<InvalidOperationException>(() => storeA.TransitionAsync(route, tenantAssignment,
                ServicePolicyAssignmentStatus.Revoked, ServicePolicyAssignmentStatus.Active, 3, token));
            await Assert.ThrowsAsync<IdentityConcurrencyException>(() => storeA.CreateAsync(route, tenantAssignment, token));

            var replacement = Assignment();
            Assert.Equal(1L, await storeA.CreateAsync(route, replacement, token));
            Assert.Empty(await Grants());
            await storeA.TransitionAsync(route, replacement, ServicePolicyAssignmentStatus.Pending,
                ServicePolicyAssignmentStatus.Active, 1, token);
            Assert.Equal(replacement, Assert.Single(await Grants()).Assignment);

            // The existing security mutation ledger records the exact assignment identity.
            Assert.Equal(3L, await LedgerCountAsync(native, tenantAssignment.AssignmentId, token));
            Assert.Equal(2L, await LedgerCountAsync(native, replacement.AssignmentId, token));
            foreach (var sql in new[]
            {
                "DELETE FROM identity_access.service_policy_assignments WHERE assignment_id = @id;",
                "UPDATE identity_access.service_policy_assignments SET status = 2, row_version = row_version + 1 WHERE assignment_id = @id;",
                "TRUNCATE identity_access.service_policy_assignments;"
            })
            {
                await using var command = new NpgsqlCommand(sql, native);
                if (sql.Contains("@id", StringComparison.Ordinal))
                    command.Parameters.AddWithValue("id", tenantAssignment.AssignmentId);
                var error = await Assert.ThrowsAsync<PostgresException>(() => command.ExecuteNonQueryAsync(token));
                Assert.Equal(sql.StartsWith("UPDATE", StringComparison.Ordinal) ? "23514" : "55000", error.SqlState);
            }
            Assert.Equal(3L, await LedgerCountAsync(native, tenantAssignment.AssignmentId, token));

            await ServiceOperationNativeScenario.RunAsync(factory, route, registered,
                replacement, resourceAssignment, otherResource, anotherTenant, externalRbac, token);
        }

        private static async Task<string> HistoricalAsync(NpgsqlConnection connection, CancellationToken token)
        {
            await using var command = new NpgsqlCommand("""
                SELECT jsonb_agg(to_jsonb(m) ORDER BY version)::text
                FROM identity_access.schema_migrations AS m WHERE version <= 32;
                """, connection);
            return (string)(await command.ExecuteScalarAsync(token)
                ?? throw new InvalidOperationException("Missing historical migration metadata."));
        }

        private static async Task<long> LedgerCountAsync(NpgsqlConnection connection, Guid assignmentId,
            CancellationToken token)
        {
            await using var command = new NpgsqlCommand("""
                SELECT count(*) FROM identity_access.security_mutation_events
                WHERE table_name = 'service_policy_assignments'
                  AND record_key ->> 'assignment_id' = @id;
                """, connection);
            command.Parameters.AddWithValue("id", assignmentId.ToString("D"));
            return (long)(await command.ExecuteScalarAsync(token)
                ?? throw new InvalidOperationException("Missing assignment ledger count."));
        }
    }
}
#endif
