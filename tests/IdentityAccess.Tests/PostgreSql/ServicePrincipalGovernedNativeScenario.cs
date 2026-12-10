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
using IdentityAccess.Tests.Authorization;
using Microsoft.AspNetCore.Http;
using Npgsql;

namespace IdentityAccess.Tests.PostgreSql
{
    /// <summary>Composed administration qualification on the already generated scratch database.</summary>
    internal static class ServicePrincipalGovernedNativeScenario
    {
        public static async Task RunAsync(string connectionString, string database, CancellationToken token)
        {
            var scope = Guid.NewGuid();
            var user = Guid.NewGuid();
            var session = Guid.NewGuid();
            var group = Guid.NewGuid();
            var policy = Guid.NewGuid();
            var readStatement = Guid.NewGuid();
            var writeStatement = Guid.NewGuid();
            var application = new ApplicationKey("governed-worker");
            var correlation = Guid.NewGuid().ToString("D");
            var secretReference = new ConnectionSecretReference("env:IDENTITY_SERVICE_QUALIFICATION_TEST_ONLY");
            var route = new ResolvedDatabaseRoute(new DatabaseRouteRequest(application, scope),
                ServicePrincipalQualificationConnectionFactory.Destination, secretReference, 1, 1);

            // Use the real pooled connection factory so audit tags are projected into PostgreSQL.
            await using var factory = new PostgreSqlConnectionFactory(
                new ServicePrincipalQualificationSecretResolver(connectionString, database, secretReference),
                new PostgreSqlStorageOptions { MinimumPoolSize = 0, MaximumPoolSize = 4 });

            await using (var verification = (NpgsqlConnection)await factory.OpenAsync(route, token))
            {
                await using var command = new NpgsqlCommand("SELECT current_database();", verification);
                Assert.Equal(database, (string?)await command.ExecuteScalarAsync(token));
            }

            var catalog = new PostgreSqlApplicationSecurityCatalogStore(factory);
            var directory = new PostgreSqlServicePrincipalDirectoryStore(factory);
            var grants = new PostgreSqlIdentityScopeAssignedCapabilityReader(factory);
            var routeResolver = new ServicePrincipalTestRouteResolver(route);
            var manifest = new ApplicationSecurityManifest(1, application, 1,
                "example-project", new[] { "example-namespace" }, new[]
                {
                    new ApplicationSecurityManifestCapability(
                        new CapabilityKey("identity-access", "service-principal", "read"), "Read registrations"),
                    new ApplicationSecurityManifestCapability(
                        new CapabilityKey("identity-access", "service-principal", "write"), "Manage registrations")
                });
            var fingerprint = new ApplicationSecurityManifestFingerprint().Compute(manifest);
            var registered = await catalog.RegisterAsync(route,
                new RegisteredApplicationSecurityModel(scope, manifest, fingerprint), token);
            var loaded = await catalog.GetAsync(route, registered.Reference, token);
            Assert.NotNull(loaded);
            Assert.Equal(fingerprint, loaded.ManifestSha256);

            // This fixture supplies a trusted-context double, not a real session or issued credential.
            var subject = new SubjectReference(scope, user);
            await new PostgreSqlUserDirectoryStore(factory).CreateAsync(route, new User(subject, "Fixture administrator"), token);
            var context = new AdministrationRequestContext(subject, session, "fixture-admin-client", application,
                "local-session", DateTimeOffset.UtcNow.AddMinutes(10));
            var resolver = new RbacAdministrationTestContextResolver(AdministrationAuthenticationResult.Authenticated(context));
            var authorization = new IdentityScopeAuthorizationService(routeResolver, grants,
                new RbacTrnCompiler(), new ServicePrincipalQualificationExactRbacAdapter());
            var guard = new ServicePrincipalAdministrationGuard(resolver, authorization, routeResolver, catalog,
                new AdministrationAuthorizationOptions("example-project", "example-namespace"),
                registered.Reference, fingerprint, TimeProvider.System);
            var operations = new ServicePrincipalAdministrationOperations(guard, directory);

            DefaultHttpContext Request()
            {
                var http = new DefaultHttpContext();
                http.Request.RouteValues["identityScopeId"] = scope.ToString("D");
                http.Request.RouteValues["applicationKey"] = application.Value;
                return http;
            }

            using var activity = new Activity("service-principal-governed-native-fixture").Start();
            activity.SetTag(SecurityAuditActivityTagNames.CorrelationId, correlation);

            var deniedBefore = await operations.RegisterAsync(Request(), "Denied before grant", token);
            Assert.Equal(AdministrationAccessDecision.Denied, deniedBefore.Access.Decision);
            Assert.Null(deniedBefore.Value);
            Assert.Empty(await directory.ListAsync(route, 0, 100, token));

            // Synthetic authority assignments are seeded only in the scratch database.
            await using (var connection = (NpgsqlConnection)await factory.OpenAsync(route, token))
            {
                await using var transaction = await connection.BeginTransactionAsync(token);
                await using var seed = new NpgsqlCommand("""
                    INSERT INTO identity_access.identity_scope_administration_groups
                        (identity_scope_id, application_key, group_id, display_name, status)
                    VALUES (@scope, @app, @group, 'Fixture authority group', 1);
                    INSERT INTO identity_access.identity_scope_administration_group_memberships
                        (identity_scope_id, application_key, group_id, user_id)
                    VALUES (@scope, @app, @group, @user);
                    INSERT INTO identity_access.identity_scope_administration_policies
                        (identity_scope_id, application_key, policy_id, display_name, status)
                    VALUES (@scope, @app, @policy, 'Fixture authority policy', 1);
                    INSERT INTO identity_access.identity_scope_administration_policy_statements
                        (identity_scope_id, application_key, policy_id, statement_id, model_version,
                         capability_resource, capability_feature, capability_action)
                    VALUES (@scope, @app, @policy, @read_statement, 1, 'identity-access', 'service-principal', 'read'),
                           (@scope, @app, @policy, @write_statement, 1, 'identity-access', 'service-principal', 'write');
                    INSERT INTO identity_access.identity_scope_administration_group_policy_bindings
                        (identity_scope_id, application_key, group_id, policy_id)
                    VALUES (@scope, @app, @group, @policy);
                    """, connection, transaction);
                seed.Parameters.AddWithValue("scope", scope);
                seed.Parameters.AddWithValue("app", application.Value);
                seed.Parameters.AddWithValue("group", group);
                seed.Parameters.AddWithValue("user", user);
                seed.Parameters.AddWithValue("policy", policy);
                seed.Parameters.AddWithValue("read_statement", readStatement);
                seed.Parameters.AddWithValue("write_statement", writeStatement);
                await seed.ExecuteNonQueryAsync(token);
                await transaction.CommitAsync(token);
            }

            Assert.Equal(2, (await grants.ListAsync(route, scope, subject, application, token)).Count);
            var created = await operations.RegisterAsync(Request(), "Governed worker", token);
            Assert.Equal(AdministrationAccessDecision.Allowed, created.Access.Decision);
            Assert.NotNull(created.Value);
            Assert.Equal(1L, created.Value.Version);
            Assert.Equal(ServicePrincipalStatus.Pending, created.Value.Value.Status);
            var reference = created.Value.Value.Reference;

            var listed = await operations.ListAsync(Request(), 0, 10, token);
            Assert.Equal(AdministrationAccessDecision.Allowed, listed.Access.Decision);
            Assert.NotNull(listed.Value);
            Assert.Equal(reference, Assert.Single(listed.Value).Value.Reference);

            var activated = await operations.TransitionAsync(Request(), reference.ServicePrincipalId,
                ServicePrincipalStatus.Pending, ServicePrincipalStatus.Active, 1, token);
            Assert.Equal(AdministrationAccessDecision.Allowed, activated.Access.Decision);
            Assert.NotNull(activated.Value);
            Assert.Equal(2L, activated.Value.Version);
            Assert.Equal(ServicePrincipalStatus.Active, activated.Value.Value.Status);

            await Assert.ThrowsAsync<IdentityConcurrencyException>(() => operations.TransitionAsync(Request(),
                reference.ServicePrincipalId, ServicePrincipalStatus.Pending, ServicePrincipalStatus.Active, 1,
                token).AsTask());

            // Revoke the fixture's write assignment in the native authority directory, retaining read.
            await using (var connection = (NpgsqlConnection)await factory.OpenAsync(route, token))
            {
                await using var revoke = new NpgsqlCommand("""
                    DELETE FROM identity_access.identity_scope_administration_policy_statements
                    WHERE identity_scope_id = @scope AND application_key = @app
                      AND policy_id = @policy AND statement_id = @statement;
                    """, connection);
                revoke.Parameters.AddWithValue("scope", scope);
                revoke.Parameters.AddWithValue("app", application.Value);
                revoke.Parameters.AddWithValue("policy", policy);
                revoke.Parameters.AddWithValue("statement", writeStatement);
                Assert.Equal(1, await revoke.ExecuteNonQueryAsync(token));
            }

            var deniedTransition = await operations.TransitionAsync(Request(), reference.ServicePrincipalId,
                ServicePrincipalStatus.Active, ServicePrincipalStatus.Suspended, 2, token);
            Assert.Equal(AdministrationAccessDecision.Denied, deniedTransition.Access.Decision);
            Assert.Null(deniedTransition.Value);
            var read = await operations.GetAsync(Request(), reference.ServicePrincipalId, token);
            Assert.Equal(AdministrationAccessDecision.Allowed, read.Access.Decision);
            Assert.NotNull(read.Value);
            Assert.Equal(2L, read.Value.Version);

            // Removing membership must also remove the remaining read grant.
            await using (var connection = (NpgsqlConnection)await factory.OpenAsync(route, token))
            {
                await using var revoke = new NpgsqlCommand("""
                    DELETE FROM identity_access.identity_scope_administration_group_memberships
                    WHERE identity_scope_id = @scope AND application_key = @app
                      AND group_id = @group AND user_id = @user;
                    """, connection);
                revoke.Parameters.AddWithValue("scope", scope);
                revoke.Parameters.AddWithValue("app", application.Value);
                revoke.Parameters.AddWithValue("group", group);
                revoke.Parameters.AddWithValue("user", user);
                Assert.Equal(1, await revoke.ExecuteNonQueryAsync(token));
            }
            Assert.Empty(await grants.ListAsync(route, scope, subject, application, token));
            var deniedRead = await operations.GetAsync(Request(), reference.ServicePrincipalId, token);
            Assert.Equal(AdministrationAccessDecision.Denied, deniedRead.Access.Decision);
            Assert.Null(deniedRead.Value);
            var deniedAfter = await operations.RegisterAsync(Request(), "Denied after revocation", token);
            Assert.Equal(AdministrationAccessDecision.Denied, deniedAfter.Access.Decision);
            Assert.Null(deniedAfter.Value);

            var retained = Assert.Single(await directory.ListAsync(route, 0, 100, token));
            Assert.Equal(reference, retained.Value.Reference);
            Assert.Equal(ServicePrincipalStatus.Active, retained.Value.Status);
            Assert.Equal(2L, retained.Version);

            // Native ledger readback: only registration and successful activation may have committed.
            await using var audit = (NpgsqlConnection)await factory.OpenAsync(route, token);
            await using var ledger = new NpgsqlCommand("""
                SELECT operation, actor_identity_scope_id, actor_user_id, actor_session_id,
                       actor_client_id, actor_application_key, authentication_context_key, correlation_id,
                       record_key = jsonb_build_object('identity_scope_id', @scope,
                           'application_key', @app, 'service_principal_id', @principal)
                FROM identity_access.security_mutation_events
                WHERE table_name = 'service_principals' AND identity_scope_id = @scope
                  AND application_key = @app
                ORDER BY mutation_event_id;
                """, audit);
            ledger.Parameters.AddWithValue("scope", scope);
            ledger.Parameters.AddWithValue("app", application.Value);
            ledger.Parameters.AddWithValue("principal", reference.ServicePrincipalId);
            await using var rows = await ledger.ExecuteReaderAsync(token);
            foreach (var expected in new[] { "INSERT", "UPDATE" })
            {
                Assert.True(await rows.ReadAsync(token));
                Assert.Equal(expected, rows.GetString(0));
                Assert.Equal(scope, rows.GetGuid(1));
                Assert.Equal(user, rows.GetGuid(2));
                Assert.Equal(session, rows.GetGuid(3));
                Assert.Equal("fixture-admin-client", rows.GetString(4));
                Assert.Equal(application.Value, rows.GetString(5));
                Assert.Equal("local-session", rows.GetString(6));
                Assert.Equal(correlation, rows.GetString(7));
                Assert.True(rows.GetBoolean(8));
            }
            Assert.False(await rows.ReadAsync(token));
        }
    }
}
#endif
