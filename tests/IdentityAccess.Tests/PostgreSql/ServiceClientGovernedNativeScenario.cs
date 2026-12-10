#if SERVICE_IDENTITY_NATIVE_QUALIFICATION
using System.Diagnostics;
using System.Security.Cryptography;
using IdentityAccess.Api.Security;
using IdentityAccess.Application.Administration;
using IdentityAccess.Application.Authentication;
using IdentityAccess.Application.Routing;
using IdentityAccess.Application.Security;
using IdentityAccess.Authorization;
using IdentityAccess.Domain;
using IdentityAccess.Infrastructure.Authentication;
using IdentityAccess.Infrastructure.PostgreSql;
using IdentityAccess.Infrastructure.PostgreSql.Directory;
using IdentityAccess.Rbac;
using IdentityAccess.Tests.Authorization;
using Microsoft.AspNetCore.Http;
using Npgsql;

namespace IdentityAccess.Tests.PostgreSql
{
    /// <summary>Composed client/key administration in the generated scratch database only.</summary>
    internal static class ServiceClientGovernedNativeScenario
    {
        public static async Task RunAsync(string connectionString, string database, CancellationToken token)
        {
            var scope = Guid.NewGuid();
            var user = Guid.NewGuid();
            var session = Guid.NewGuid();
            var group = Guid.NewGuid();
            var policy = Guid.NewGuid();
            var keyWrite = Guid.NewGuid();
            var application = new ApplicationKey("governed-credential-worker");
            var reference = new ServicePrincipalReference(scope, Guid.NewGuid());
            var placement = new ServiceClientPlacement(Guid.NewGuid(), reference, application);
            var correlation = Guid.NewGuid().ToString("D");
            var secret = new ConnectionSecretReference("env:IDENTITY_SERVICE_QUALIFICATION_TEST_ONLY");
            var route = new ResolvedDatabaseRoute(new DatabaseRouteRequest(application, scope),
                ServicePrincipalQualificationConnectionFactory.Destination, secret, 1, 1);
            await using var factory = new PostgreSqlConnectionFactory(
                new ServicePrincipalQualificationSecretResolver(connectionString, database, secret),
                new PostgreSqlStorageOptions { MinimumPoolSize = 0, MaximumPoolSize = 4 });

            await using (var connection = (NpgsqlConnection)await factory.OpenAsync(route, token))
            {
                await using var check = new NpgsqlCommand("SELECT current_database();", connection);
                Assert.Equal(database, (string?)await check.ExecuteScalarAsync(token));
            }

            var catalog = new PostgreSqlApplicationSecurityCatalogStore(factory);
            var principalStore = new PostgreSqlServicePrincipalDirectoryStore(factory);
            var validator = new RsaServiceClientPublicKeyValidator();
            var directory = new PostgreSqlServiceClientDirectoryStore(factory, validator);
            var grants = new PostgreSqlIdentityScopeAssignedCapabilityReader(factory);
            var routes = new ServicePrincipalTestRouteResolver(route);
            var manifest = new ApplicationSecurityManifest(1, application, 1,
                "example-project", new[] { "example-namespace" },
                new[] { "service-client", "service-client-key" }.SelectMany(feature =>
                    new[] { "read", "write" }.Select(action =>
                        new ApplicationSecurityManifestCapability(new CapabilityKey("identity-access", feature, action),
                            feature + " " + action))).ToArray());
            var fingerprint = new ApplicationSecurityManifestFingerprint().Compute(manifest);
            var registered = await catalog.RegisterAsync(route,
                new RegisteredApplicationSecurityModel(scope, manifest, fingerprint), token);
            await principalStore.CreateAsync(route, new ServicePrincipal(reference, application, "Credential fixture"), token);
            var activePrincipal = await principalStore.TransitionAsync(route, reference,
                ServicePrincipalStatus.Pending, ServicePrincipalStatus.Active, 1, token);
            var subject = new SubjectReference(scope, user);
            await new PostgreSqlUserDirectoryStore(factory).CreateAsync(route, new User(subject, "Fixture administrator"), token);
            var context = new AdministrationRequestContext(subject, session, "fixture-admin-client", application,
                "local-session", DateTimeOffset.UtcNow.AddMinutes(10));
            var guard = new ServicePrincipalAdministrationGuard(
                new RbacAdministrationTestContextResolver(AdministrationAuthenticationResult.Authenticated(context)),
                new IdentityScopeAuthorizationService(routes, grants, new RbacTrnCompiler(),
                    new ServicePrincipalQualificationExactRbacAdapter()),
                routes, catalog, new AdministrationAuthorizationOptions("example-project", "example-namespace"),
                registered.Reference, fingerprint, TimeProvider.System);
            const string issuer = "https://identity.example.test";
            var humans = new ConfiguredAuthenticationClientRegistry(new[]
            {
                new AuthenticationClientRegistration("fixture-admin-client", application, "local-session",
                    new[] { "https://fixture.example.test/callback" })
            });
            // Synthetic publication pin for this isolated fixture only.
            var initialInventory = ServiceClientInventorySnapshot.Create(issuer, 1, new[] { placement });
            var inventory = initialInventory.CreatePinnedRegistry(issuer, 1, initialInventory.Sha256, humans);
            var operations = new ServiceClientAdministrationOperations(guard, inventory, principalStore, directory, validator);

            DefaultHttpContext Request()
            {
                var http = new DefaultHttpContext();
                http.Request.RouteValues["identityScopeId"] = scope.ToString("D");
                http.Request.RouteValues["applicationKey"] = application.Value;
                return http;
            }

            using var activity = new Activity("governed-client-native-fixture").Start();
            activity.SetTag(SecurityAuditActivityTagNames.CorrelationId, correlation);
            var denied = await operations.RegisterClientAsync(Request(), placement.ClientId, token);
            Assert.Equal(AdministrationAccessDecision.Denied, denied.Access.Decision);
            Assert.Null(await directory.GetClientAsync(route, placement, token));

            // Synthetic exact grants are seeded only in the scratch database.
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
                    VALUES (@scope, @app, @policy, @client_read, 1, 'identity-access', 'service-client', 'read'),
                           (@scope, @app, @policy, @client_write, 1, 'identity-access', 'service-client', 'write'),
                           (@scope, @app, @policy, @key_read, 1, 'identity-access', 'service-client-key', 'read');
                    INSERT INTO identity_access.identity_scope_administration_group_policy_bindings
                        (identity_scope_id, application_key, group_id, policy_id)
                    VALUES (@scope, @app, @group, @policy);
                    """, connection, transaction);
                seed.Parameters.AddWithValue("scope", scope);
                seed.Parameters.AddWithValue("app", application.Value);
                seed.Parameters.AddWithValue("group", group);
                seed.Parameters.AddWithValue("user", user);
                seed.Parameters.AddWithValue("policy", policy);
                seed.Parameters.AddWithValue("client_read", Guid.NewGuid());
                seed.Parameters.AddWithValue("client_write", Guid.NewGuid());
                seed.Parameters.AddWithValue("key_read", Guid.NewGuid());
                await seed.ExecuteNonQueryAsync(token);
                await transaction.CommitAsync(token);
            }

            var created = await operations.RegisterClientAsync(Request(), placement.ClientId, token);
            Assert.Equal(AdministrationAccessDecision.Allowed, created.Access.Decision);
            Assert.NotNull(created.Value);
            Assert.Equal(ServiceClientStatus.Pending, created.Value.Value.Status);
            Assert.Equal(1L, created.Value.Version);
            var activated = await operations.TransitionClientAsync(Request(), placement.ClientId,
                ServiceClientStatus.Pending, ServiceClientStatus.Active, 1, token);
            Assert.Equal(AdministrationAccessDecision.Allowed, activated.Access.Decision);
            Assert.NotNull(activated.Value);
            Assert.Equal(2L, activated.Value.Version);

            using var rsaA = RSA.Create(2048);
            using var rsaB = RSA.Create(2048);
            var derA = rsaA.ExportSubjectPublicKeyInfo();
            var derB = rsaB.ExportSubjectPublicKeyInfo();
            var start = new DateTimeOffset(2026, 12, 10, 0, 0, 0, TimeSpan.Zero);
            var deniedKey = await operations.RegisterKeyAsync(Request(), placement.ClientId,
                derA, start, start.AddDays(1), token);
            Assert.Equal(AdministrationAccessDecision.Denied, deniedKey.Access.Decision);
            Assert.Null(deniedKey.Value);

            await using (var connection = (NpgsqlConnection)await factory.OpenAsync(route, token))
            {
                await using var add = new NpgsqlCommand("""
                    INSERT INTO identity_access.identity_scope_administration_policy_statements
                        (identity_scope_id, application_key, policy_id, statement_id, model_version,
                         capability_resource, capability_feature, capability_action)
                    VALUES (@scope, @app, @policy, @statement, 1, 'identity-access', 'service-client-key', 'write');
                    """, connection);
                add.Parameters.AddWithValue("scope", scope);
                add.Parameters.AddWithValue("app", application.Value);
                add.Parameters.AddWithValue("policy", policy);
                add.Parameters.AddWithValue("statement", keyWrite);
                Assert.Equal(1, await add.ExecuteNonQueryAsync(token));
            }

            var keys = new List<Guid>();
            foreach (var der in new[] { derA, derB })
            {
                var key = await operations.RegisterKeyAsync(Request(), placement.ClientId,
                    der, start, start.AddDays(1), token);
                Assert.Equal(AdministrationAccessDecision.Allowed, key.Access.Decision);
                Assert.NotNull(key.Value);
                Assert.Equal(ServiceClientKeyStatus.Pending, key.Value.Value.Status);
                var id = key.Value.Value.KeyId;
                keys.Add(id);
                var active = await operations.TransitionKeyAsync(Request(), placement.ClientId, id,
                    ServiceClientKeyStatus.Pending, ServiceClientKeyStatus.Active, 1, token);
                Assert.Equal(AdministrationAccessDecision.Allowed, active.Access.Decision);
                Assert.NotNull(active.Value);
                Assert.Equal(2L, active.Value.Version);
            }

            await principalStore.TransitionAsync(route, reference, ServicePrincipalStatus.Active,
                ServicePrincipalStatus.Suspended, activePrincipal.Version, token);
            var blocked = await operations.RegisterKeyAsync(Request(), placement.ClientId,
                derA, start, start.AddDays(1), token);
            Assert.Equal(AdministrationAccessDecision.Denied, blocked.Access.Decision);
            var revoked = await operations.TransitionKeyAsync(Request(), placement.ClientId, keys[0],
                ServiceClientKeyStatus.Active, ServiceClientKeyStatus.Revoked, 2, token);
            Assert.Equal(AdministrationAccessDecision.Allowed, revoked.Access.Decision);
            Assert.NotNull(revoked.Value);
            Assert.Equal(3L, revoked.Value.Version);

            await using (var connection = (NpgsqlConnection)await factory.OpenAsync(route, token))
            {
                await using var remove = new NpgsqlCommand("""
                    DELETE FROM identity_access.identity_scope_administration_policy_statements
                    WHERE identity_scope_id = @scope AND application_key = @app
                      AND policy_id = @policy AND statement_id = @statement;
                    """, connection);
                remove.Parameters.AddWithValue("scope", scope);
                remove.Parameters.AddWithValue("app", application.Value);
                remove.Parameters.AddWithValue("policy", policy);
                remove.Parameters.AddWithValue("statement", keyWrite);
                Assert.Equal(1, await remove.ExecuteNonQueryAsync(token));
            }
            var deniedRevocation = await operations.TransitionKeyAsync(Request(), placement.ClientId, keys[1],
                ServiceClientKeyStatus.Active, ServiceClientKeyStatus.Revoked, 2, token);
            Assert.Equal(AdministrationAccessDecision.Denied, deniedRevocation.Access.Decision);
            var retired = await operations.TransitionClientAsync(Request(), placement.ClientId,
                ServiceClientStatus.Active, ServiceClientStatus.Retired, 2, token);
            Assert.Equal(AdministrationAccessDecision.Allowed, retired.Access.Decision);
            Assert.NotNull(retired.Value);
            Assert.Equal(3L, retired.Value.Version);
            var read = await operations.GetKeyAsync(Request(), placement.ClientId, keys[1], token);
            Assert.Equal(AdministrationAccessDecision.Allowed, read.Access.Decision);
            Assert.NotNull(read.Value);
            Assert.Equal(ServiceClientKeyStatus.Active, read.Value.Value.Status);
            Assert.Equal(2L, read.Value.Version);
            var current = await operations.GetClientAsync(Request(), placement.ClientId, token);
            Assert.Equal(AdministrationAccessDecision.Allowed, current.Access.Decision);
            Assert.NotNull(current.Value);
            Assert.Equal(ServiceClientStatus.Retired, current.Value.Value.Status);

            // A successor inventory preserves the retired reservation; two independently built
            // snapshots must agree on the accepted pin, not derive authority from inventory alone.
            var additional = new ServiceClientPlacement(Guid.NewGuid(), reference, application);
            var accepted = ServiceClientInventorySnapshot.Create(issuer, 2,
                new[] { placement, additional }, initialInventory);
            var reconstructed = ServiceClientInventorySnapshot.Create(issuer, 2,
                new[] { additional, placement }, initialInventory);
            Assert.Equal(accepted.Sha256, reconstructed.Sha256);
            Assert.Throws<InvalidOperationException>(() =>
                initialInventory.CreatePinnedRegistry(issuer, 2, accepted.Sha256, humans));
            var nextInventory = reconstructed.CreatePinnedRegistry(issuer, 2, accepted.Sha256, humans);
            var located = await new ServiceClientRouteLocator(nextInventory, routes)
                .LocateAsync(placement.ClientId, token);
            Assert.True(located.HasValue);
            Assert.Equal(placement, located.GetValueOrDefault().Placement);
            Assert.Same(route, located.GetValueOrDefault().Route);
            var nextOperations = new ServiceClientAdministrationOperations(guard, nextInventory,
                principalStore, directory, validator);
            var retained = await nextOperations.GetClientAsync(Request(), placement.ClientId, token);
            Assert.Equal(AdministrationAccessDecision.Allowed, retained.Access.Decision);
            Assert.NotNull(retained.Value);
            Assert.Equal(ServiceClientStatus.Retired, retained.Value.Value.Status);
            Assert.Equal(current.Value.Version, retained.Value.Version);
            var principalState = await principalStore.GetAsync(route, reference, token);
            Assert.NotNull(principalState);
            Assert.False(ServiceClientCredentialEligibility.IsEligible(principalState.Value,
                retained.Value.Value, read.Value.Value, start));
            Assert.Null(await directory.GetClientAsync(route, additional, token));

            await using var audit = (NpgsqlConnection)await factory.OpenAsync(route, token);
            await using var ledger = new NpgsqlCommand("""
                SELECT table_name, operation, actor_identity_scope_id, actor_user_id, actor_session_id,
                       actor_client_id, actor_application_key, authentication_context_key, correlation_id,
                       CASE WHEN table_name = 'service_client_registrations' THEN
                           record_key = jsonb_build_object('identity_scope_id', @scope, 'application_key', @app,
                               'service_principal_id', @principal, 'client_registration_id', @client)
                       ELSE
                           record_key IN (jsonb_build_object('identity_scope_id', @scope, 'application_key', @app,
                               'service_principal_id', @principal, 'client_registration_id', @client, 'key_id', @first_key),
                               jsonb_build_object('identity_scope_id', @scope, 'application_key', @app,
                               'service_principal_id', @principal, 'client_registration_id', @client, 'key_id', @second_key))
                       END
                FROM identity_access.security_mutation_events
                WHERE identity_scope_id = @scope AND application_key = @app
                  AND table_name IN ('service_client_registrations', 'service_client_keys')
                ORDER BY mutation_event_id;
                """, audit);
            ledger.Parameters.AddWithValue("scope", scope);
            ledger.Parameters.AddWithValue("app", application.Value);
            ledger.Parameters.AddWithValue("principal", reference.ServicePrincipalId);
            ledger.Parameters.AddWithValue("client", placement.RegistrationId);
            ledger.Parameters.AddWithValue("first_key", keys[0]);
            ledger.Parameters.AddWithValue("second_key", keys[1]);
            await using var rows = await ledger.ExecuteReaderAsync(token);
            var expected = new[]
            {
                ("service_client_registrations", "INSERT"), ("service_client_registrations", "UPDATE"),
                ("service_client_keys", "INSERT"), ("service_client_keys", "UPDATE"),
                ("service_client_keys", "INSERT"), ("service_client_keys", "UPDATE"),
                ("service_client_keys", "UPDATE"), ("service_client_registrations", "UPDATE")
            };
            foreach (var (table, operation) in expected)
            {
                Assert.True(await rows.ReadAsync(token));
                Assert.Equal(table, rows.GetString(0));
                Assert.Equal(operation, rows.GetString(1));
                Assert.Equal(scope, rows.GetGuid(2));
                Assert.Equal(user, rows.GetGuid(3));
                Assert.Equal(session, rows.GetGuid(4));
                Assert.Equal("fixture-admin-client", rows.GetString(5));
                Assert.Equal(application.Value, rows.GetString(6));
                Assert.Equal("local-session", rows.GetString(7));
                Assert.Equal(correlation, rows.GetString(8));
                Assert.True(rows.GetBoolean(9));
            }
            Assert.False(await rows.ReadAsync(token));
        }
    }
}
#endif
