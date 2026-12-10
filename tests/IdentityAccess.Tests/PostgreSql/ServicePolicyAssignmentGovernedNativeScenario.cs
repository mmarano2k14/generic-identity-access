#if SERVICE_IDENTITY_NATIVE_QUALIFICATION
using System.Diagnostics;
using IdentityAccess.Api.Security;
using IdentityAccess.Application.Administration;
using IdentityAccess.Application.Routing;
using IdentityAccess.Application.Security;
using IdentityAccess.Application.Storage;
using IdentityAccess.Authorization;
using IdentityAccess.Domain;
using IdentityAccess.Infrastructure.PostgreSql;
using IdentityAccess.Infrastructure.PostgreSql.Directory;
using IdentityAccess.Rbac;
using IdentityAccess.Rbac.MultiplexedAdapter;
using IdentityAccess.Tests.Authorization;
using Microsoft.AspNetCore.Http;
using Npgsql;

namespace IdentityAccess.Tests.PostgreSql
{
    /// <summary>
    /// Real grant projection, external RBAC, assignment persistence and transactional human
    /// actor attribution in the isolated scratch database. Human authentication is a test fixture.
    /// </summary>
    internal static class ServicePolicyAssignmentGovernedNativeScenario
    {
        internal static async Task RunAsync(string connectionString, string database,
            MultiplexedRbacAuthorizationAdapter externalRbac, CancellationToken token)
        {
            var scope = Guid.NewGuid();
            var userId = Guid.NewGuid();
            var sessionId = Guid.NewGuid();
            var groupId = Guid.NewGuid();
            var authorityPolicyId = Guid.NewGuid();
            var writeStatementId = Guid.NewGuid();
            var app = new ApplicationKey("governed-assignment-worker");
            var principal = new ServicePrincipalReference(scope, Guid.NewGuid());
            var tenant = new TenantReference(scope, Guid.NewGuid());
            var otherTenant = new TenantReference(scope, Guid.NewGuid());
            var subject = new SubjectReference(scope, userId);
            var correlation = Guid.NewGuid().ToString("D");
            var secret = new ConnectionSecretReference("env:IDENTITY_SERVICE_QUALIFICATION_TEST_ONLY");
            var route = new ResolvedDatabaseRoute(new DatabaseRouteRequest(app, scope),
                ServicePrincipalQualificationConnectionFactory.Destination, secret, 1, 1);

            await using var factory = new PostgreSqlConnectionFactory(
                new ServicePrincipalQualificationSecretResolver(connectionString, database, secret),
                new PostgreSqlStorageOptions { MinimumPoolSize = 0, MaximumPoolSize = 4 });
            var catalog = new PostgreSqlApplicationSecurityCatalogStore(factory);
            var principals = new PostgreSqlServicePrincipalDirectoryStore(factory);
            var assignments = new PostgreSqlServicePolicyAssignmentStore(factory);
            var tenants = new PostgreSqlTenantDirectoryStore(factory);
            var policies = new PostgreSqlManagedPolicyStore(factory);
            var versions = new PostgreSqlManagedPolicyVersionStore(factory);
            var statements = new PostgreSqlManagedPolicyStatementStore(factory);
            var scopeGrants = new PostgreSqlIdentityScopeAssignedCapabilityReader(factory);
            var projected = new PostgreSqlServiceAssignedCapabilityReader(factory);
            var routes = new ServicePrincipalTestRouteResolver(route);
            var read = new CapabilityKey("asset", "registry", "read");
            var manifest = new ApplicationSecurityManifest(1, app, 1, "fixture", ["services"],
                [
                    new ApplicationSecurityManifestCapability(new CapabilityKey("identity-access", "service-policy-assignment", "read"), "Read assignments"),
                    new ApplicationSecurityManifestCapability(new CapabilityKey("identity-access", "service-policy-assignment", "write"), "Manage assignments"),
                    new ApplicationSecurityManifestCapability(new CapabilityKey("identity-access", "service-principal", "write"), "Manage principals"),
                    new ApplicationSecurityManifestCapability(read, "Read assets")
                ]);
            var hash = new ApplicationSecurityManifestFingerprint().Compute(manifest);
            var registered = await catalog.RegisterAsync(route,
                new RegisteredApplicationSecurityModel(scope, manifest, hash), token);
            var model = registered.Reference;
            await new PostgreSqlUserDirectoryStore(factory).CreateAsync(route, new User(subject, "Fixture administrator"), token);
            await principals.CreateAsync(route, new ServicePrincipal(principal, app, "Assignment worker"), token);
            await principals.TransitionAsync(route, principal, ServicePrincipalStatus.Pending,
                ServicePrincipalStatus.Active, 1, token);
            await tenants.CreateAsync(route, new Tenant(tenant, "Assignment tenant"), token);
            await tenants.CreateAsync(route, new Tenant(otherTenant, "Other tenant"), token);

            var policy = new ManagedPolicyReference(scope, app, Guid.NewGuid());
            await policies.CreateAsync(route, new ManagedPolicy(policy,
                new ManagedPolicyKey("fixture-" + policy.PolicyId.ToString("N")), "Read asset policy"), token);
            var version = new ManagedPolicyVersionReference(policy, 1);
            await versions.CreateAsync(route, new ManagedPolicyVersion(version, model), token);
            await statements.AddAsync(route, new ManagedPolicyStatement(Guid.NewGuid(), version, model,
                new CapabilityPattern(read)), token);
            Assert.NotNull(await versions.PublishAsync(route, version, token));

            var context = new AdministrationRequestContext(subject, sessionId, "fixture-admin", app,
                "local-session", DateTimeOffset.UtcNow.AddMinutes(10));
            var guard = new ServicePrincipalAdministrationGuard(
                new RbacAdministrationTestContextResolver(AdministrationAuthenticationResult.Authenticated(context)),
                new IdentityScopeAuthorizationService(routes, scopeGrants, new RbacTrnCompiler(), externalRbac),
                routes, catalog, new AdministrationAuthorizationOptions("fixture", "services"),
                model, hash, TimeProvider.System);
            var operations = new ServicePolicyAssignmentAdministrationOperations(guard, assignments);

            DefaultHttpContext Request()
            {
                var http = new DefaultHttpContext();
                http.Request.RouteValues["identityScopeId"] = scope.ToString("D");
                http.Request.RouteValues["applicationKey"] = app.Value;
                return http;
            }

            async Task<(AdministrationAccessResult Access, VersionedRecord<ServicePolicyAssignmentRegistration>? Value)> RegisterAsync(TenantReference target) =>
                await operations.RegisterAsync(Request(), principal.ServicePrincipalId, target.TenantId,
                    policy.PolicyId, 1, model.Version, null, token);

            using var activity = new Activity("governed-service-assignment-native-fixture").Start();
            activity.SetTag(SecurityAuditActivityTagNames.CorrelationId, correlation);

            Assert.Equal(AdministrationAccessDecision.Denied, (await RegisterAsync(tenant)).Access.Decision);
            await using (var connection = (NpgsqlConnection)await factory.OpenAsync(route, token))
            {
                // Seed only explicitly selected human authority in the scratch fixture.
                await using var seed = new NpgsqlCommand("""
                    INSERT INTO identity_access.identity_scope_administration_groups
                        (identity_scope_id, application_key, group_id, display_name, status)
                    VALUES (@scope, @app, @group, 'Fixture authority group', 1);
                    INSERT INTO identity_access.identity_scope_administration_group_memberships
                        (identity_scope_id, application_key, group_id, user_id)
                    VALUES (@scope, @app, @group, @user);
                    INSERT INTO identity_access.identity_scope_administration_policies
                        (identity_scope_id, application_key, policy_id, display_name, status)
                    VALUES (@scope, @app, @authority, 'Fixture authority policy', 1);
                    INSERT INTO identity_access.identity_scope_administration_policy_statements
                        (identity_scope_id, application_key, policy_id, statement_id, model_version,
                         capability_resource, capability_feature, capability_action)
                    VALUES (@scope, @app, @authority, @read, 1, 'identity-access', 'service-policy-assignment', 'read'),
                           (@scope, @app, @authority, @unrelated, 1, 'identity-access', 'service-principal', 'write');
                    INSERT INTO identity_access.identity_scope_administration_group_policy_bindings
                        (identity_scope_id, application_key, group_id, policy_id)
                    VALUES (@scope, @app, @group, @authority);
                    """, connection);
                seed.Parameters.AddWithValue("scope", scope);
                seed.Parameters.AddWithValue("app", app.Value);
                seed.Parameters.AddWithValue("group", groupId);
                seed.Parameters.AddWithValue("user", userId);
                seed.Parameters.AddWithValue("authority", authorityPolicyId);
                seed.Parameters.AddWithValue("read", Guid.NewGuid());
                seed.Parameters.AddWithValue("unrelated", Guid.NewGuid());
                await seed.ExecuteNonQueryAsync(token);
            }

            Assert.Equal(AdministrationAccessDecision.Denied, (await RegisterAsync(tenant)).Access.Decision);
            var empty = await operations.ListAsync(Request(), principal.ServicePrincipalId, tenant.TenantId, 0, 10, token);
            Assert.Equal(AdministrationAccessDecision.Allowed, empty.Access.Decision);
            Assert.NotNull(empty.Value);
            Assert.Empty(empty.Value);

            await using (var connection = (NpgsqlConnection)await factory.OpenAsync(route, token))
            {
                await using var add = new NpgsqlCommand("""
                    INSERT INTO identity_access.identity_scope_administration_policy_statements
                        (identity_scope_id, application_key, policy_id, statement_id, model_version,
                         capability_resource, capability_feature, capability_action)
                    VALUES (@scope, @app, @authority, @statement, 1, 'identity-access', 'service-policy-assignment', 'write');
                    """, connection);
                add.Parameters.AddWithValue("scope", scope);
                add.Parameters.AddWithValue("app", app.Value);
                add.Parameters.AddWithValue("authority", authorityPolicyId);
                add.Parameters.AddWithValue("statement", writeStatementId);
                Assert.Equal(1, await add.ExecuteNonQueryAsync(token));
            }

            var first = await RegisterAsync(tenant);
            Assert.Equal(AdministrationAccessDecision.Allowed, first.Access.Decision);
            Assert.NotNull(first.Value);
            Assert.Equal(ServicePolicyAssignmentStatus.Pending, first.Value.Value.Status);
            Assert.Equal(1L, first.Value.Version);
            var assignment = first.Value.Value.Assignment;
            Assert.Empty(await projected.ListAsync(route, principal, tenant, app, model, null, token));

            var active = await operations.TransitionAsync(Request(), assignment, ServicePolicyAssignmentStatus.Pending,
                ServicePolicyAssignmentStatus.Active, 1, token);
            Assert.Equal(AdministrationAccessDecision.Allowed, active.Access.Decision);
            Assert.NotNull(active.Value);
            Assert.Equal(2L, active.Value.Version);
            Assert.Equal(assignment, Assert.Single(await projected.ListAsync(route, principal, tenant, app, model, null, token)).Assignment);

            await Assert.ThrowsAsync<IdentityConcurrencyException>(() => operations.TransitionAsync(Request(),
                assignment, ServicePolicyAssignmentStatus.Pending, ServicePolicyAssignmentStatus.Active, 1, token).AsTask());

            var second = await RegisterAsync(otherTenant);
            Assert.Equal(AdministrationAccessDecision.Allowed, second.Access.Decision);
            Assert.NotNull(second.Value);
            var otherAssignment = second.Value.Value.Assignment;
            var listed = await operations.ListAsync(Request(), principal.ServicePrincipalId, tenant.TenantId, 0, 1, token);
            Assert.NotNull(listed.Value);
            Assert.Equal(assignment, Assert.Single(listed.Value).Value.Assignment);
            var nextPage = await operations.ListAsync(Request(), principal.ServicePrincipalId, tenant.TenantId, 1, 1, token);
            Assert.NotNull(nextPage.Value);
            Assert.Empty(nextPage.Value);
            var otherList = await operations.ListAsync(Request(), principal.ServicePrincipalId, otherTenant.TenantId, 0, 10, token);
            Assert.NotNull(otherList.Value);
            Assert.Equal(otherAssignment, Assert.Single(otherList.Value).Value.Assignment);

            var wrongRoute = Request();
            wrongRoute.Request.RouteValues["tenantId"] = tenant.TenantId.ToString("D");
            Assert.Equal(AdministrationAccessDecision.Denied,
                (await operations.TransitionAsync(wrongRoute, assignment, ServicePolicyAssignmentStatus.Active,
                    ServicePolicyAssignmentStatus.Revoked, 2, token)).Access.Decision);

            // Revocation remains possible after the principal is suspended.
            await principals.TransitionAsync(route, principal, ServicePrincipalStatus.Active,
                ServicePrincipalStatus.Suspended, 2, token);
            var revoked = await operations.TransitionAsync(Request(), assignment, ServicePolicyAssignmentStatus.Active,
                ServicePolicyAssignmentStatus.Revoked, 2, token);
            Assert.Equal(AdministrationAccessDecision.Allowed, revoked.Access.Decision);
            Assert.NotNull(revoked.Value);
            Assert.Equal(ServicePolicyAssignmentStatus.Revoked, revoked.Value.Value.Status);
            Assert.Equal(3L, revoked.Value.Version);

            await using (var connection = (NpgsqlConnection)await factory.OpenAsync(route, token))
            {
                await using var remove = new NpgsqlCommand("""
                    DELETE FROM identity_access.identity_scope_administration_policy_statements
                    WHERE identity_scope_id = @scope AND application_key = @app
                      AND policy_id = @authority AND statement_id = @statement;
                    """, connection);
                remove.Parameters.AddWithValue("scope", scope);
                remove.Parameters.AddWithValue("app", app.Value);
                remove.Parameters.AddWithValue("authority", authorityPolicyId);
                remove.Parameters.AddWithValue("statement", writeStatementId);
                Assert.Equal(1, await remove.ExecuteNonQueryAsync(token));
            }
            var denied = await operations.TransitionAsync(Request(), otherAssignment, ServicePolicyAssignmentStatus.Pending,
                ServicePolicyAssignmentStatus.Revoked, 1, token);
            Assert.Equal(AdministrationAccessDecision.Denied, denied.Access.Decision);
            Assert.Null(denied.Value);

            var retained = await operations.GetAsync(Request(), assignment, token);
            Assert.Equal(AdministrationAccessDecision.Allowed, retained.Access.Decision);
            Assert.NotNull(retained.Value);
            Assert.Equal(ServicePolicyAssignmentStatus.Revoked, retained.Value.Value.Status);
            Assert.Equal(3L, retained.Value.Version);
            var otherRetained = await operations.GetAsync(Request(), otherAssignment, token);
            Assert.NotNull(otherRetained.Value);
            Assert.Equal(ServicePolicyAssignmentStatus.Pending, otherRetained.Value.Value.Status);
            Assert.Equal(1L, otherRetained.Value.Version);

            // Exactly four successful writes, attributed to the actual fixture human context.
            await using var audit = (NpgsqlConnection)await factory.OpenAsync(route, token);
            await using var ledger = new NpgsqlCommand("""
                SELECT operation, actor_identity_scope_id, actor_user_id, actor_session_id,
                       actor_client_id, actor_application_key, authentication_context_key, correlation_id,
                       (record_key ->> 'assignment_id')::uuid, (record_key ->> 'tenant_id')::uuid,
                       (record_key ->> 'service_principal_id')::uuid,
                       (record_key ->> 'policy_id')::uuid, (record_key ->> 'policy_version')::integer,
                       (record_key ->> 'model_version')::integer
                FROM identity_access.security_mutation_events
                WHERE table_name = 'service_policy_assignments' AND identity_scope_id = @scope
                  AND application_key = @app ORDER BY mutation_event_id;
                """, audit);
            ledger.Parameters.AddWithValue("scope", scope);
            ledger.Parameters.AddWithValue("app", app.Value);
            var expected = new[]
            {
                ("INSERT", assignment), ("UPDATE", assignment), ("INSERT", otherAssignment), ("UPDATE", assignment)
            };
            await using var rows = await ledger.ExecuteReaderAsync(token);
            foreach (var (operation, target) in expected)
            {
                Assert.True(await rows.ReadAsync(token));
                Assert.Equal(operation, rows.GetString(0));
                Assert.Equal(scope, rows.GetGuid(1));
                Assert.Equal(userId, rows.GetGuid(2));
                Assert.Equal(sessionId, rows.GetGuid(3));
                Assert.Equal("fixture-admin", rows.GetString(4));
                Assert.Equal(app.Value, rows.GetString(5));
                Assert.Equal("local-session", rows.GetString(6));
                Assert.Equal(correlation, rows.GetString(7));
                Assert.Equal(target.AssignmentId, rows.GetGuid(8));
                Assert.Equal(target.Tenant.TenantId, rows.GetGuid(9));
                Assert.Equal(principal.ServicePrincipalId, rows.GetGuid(10));
                Assert.Equal(policy.PolicyId, rows.GetGuid(11));
                Assert.Equal(1, rows.GetInt32(12));
                Assert.Equal(model.Version, rows.GetInt32(13));
            }
            Assert.False(await rows.ReadAsync(token));
        }
    }
}
#endif
