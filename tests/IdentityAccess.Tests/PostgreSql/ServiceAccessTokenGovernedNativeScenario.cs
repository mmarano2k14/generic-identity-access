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
using IdentityAccess.Rbac.MultiplexedAdapter;
using IdentityAccess.Tests.Authentication;
using IdentityAccess.Tests.Authorization;
using Microsoft.AspNetCore.Http;
using Npgsql;

namespace IdentityAccess.Tests.PostgreSql
{
    /// <summary>Real signed tokens, human scope authority, terminal revocation and co-committed audit.</summary>
    internal static class ServiceAccessTokenGovernedNativeScenario
    {
        internal static async Task RunAsync(string connectionString, string database,
            MultiplexedRbacAuthorizationAdapter externalRbac, CancellationToken token)
        {
            var scope = Guid.NewGuid();
            var app = new ApplicationKey("governed-token-worker");
            var principal = new ServicePrincipalReference(scope, Guid.NewGuid());
            var placement = new ServiceClientPlacement(Guid.NewGuid(), principal, app);
            var otherPlacement = new ServiceClientPlacement(Guid.NewGuid(), principal, app);
            var subject = new SubjectReference(scope, Guid.NewGuid());
            var session = Guid.NewGuid();
            var group = Guid.NewGuid();
            var authority = Guid.NewGuid();
            var writeStatement = Guid.NewGuid();
            var correlation = Guid.NewGuid().ToString("D");
            var secret = new ConnectionSecretReference("env:IDENTITY_SERVICE_QUALIFICATION_TEST_ONLY");
            var route = new ResolvedDatabaseRoute(new DatabaseRouteRequest(app, scope),
                ServicePrincipalQualificationConnectionFactory.Destination, secret, 1, 1);

            await using var factory = new PostgreSqlConnectionFactory(
                new ServicePrincipalQualificationSecretResolver(connectionString, database, secret),
                new PostgreSqlStorageOptions { MinimumPoolSize = 0, MaximumPoolSize = 8 });
            await using var native = (NpgsqlConnection)await factory.OpenAsync(route, token);

            var catalog = new PostgreSqlApplicationSecurityCatalogStore(factory);
            var principals = new PostgreSqlServicePrincipalDirectoryStore(factory);
            var clients = new PostgreSqlServiceClientDirectoryStore(factory, new RsaServiceClientPublicKeyValidator());
            var durable = new PostgreSqlServiceAccessTokenStore(factory);
            var adminStore = new PostgreSqlServiceAccessTokenAdministrationStore(factory);
            var routes = new ServicePrincipalTestRouteResolver(route);
            var manifest = ServiceIdentityHostTestConfiguration.Manifest(app);
            var pin = new ApplicationSecurityManifestFingerprint().Compute(manifest);
            var registered = await catalog.RegisterAsync(route,
                new RegisteredApplicationSecurityModel(scope, manifest, pin), token);
            await new PostgreSqlUserDirectoryStore(factory).CreateAsync(route, new User(subject, "Fixture administrator"), token);
            await principals.CreateAsync(route, new ServicePrincipal(principal, app, "Revocation fixture"), token);
            await principals.TransitionAsync(route, principal, ServicePrincipalStatus.Pending, ServicePrincipalStatus.Active, 1, token);
            await clients.CreateClientAsync(route, placement, token);
            await clients.TransitionClientAsync(route, placement, ServiceClientStatus.Pending, ServiceClientStatus.Active, 1, token);
            await clients.CreateClientAsync(route, otherPlacement, token);

            using var rsa = RSA.Create(2048);
            var der = rsa.ExportSubjectPublicKeyInfo();
            var now = DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.ToUnixTimeSeconds());
            var key = new ServiceClientKeyRegistration(placement.RegistrationId, principal, app,
                Guid.NewGuid(), Convert.ToHexString(SHA256.HashData(der)).ToLowerInvariant(),
                now.AddHours(-1), now.AddHours(1));
            await clients.CreateKeyAsync(route, placement, key, der, token);
            await clients.TransitionKeyAsync(route, placement, key.KeyId, ServiceClientKeyStatus.Pending,
                ServiceClientKeyStatus.Active, 1, token);

            const string issuer = "https://identity.example.test";
            var humans = new ConfiguredAuthenticationClientRegistry([new AuthenticationClientRegistration(
                "fixture-human", app, "local-session", ["https://fixture.example.test/callback"])]);
            var inventory = ServiceClientInventorySnapshot.Create(issuer, 1, [placement, otherPlacement]);
            ServiceAccessTokenService Service() => new(new OidcOptions { Issuer = issuer },
                inventory, inventory.Revision, inventory.Sha256, humans, routes, principals, clients,
                new PostgreSqlServiceAssertionReplayStore(factory), durable, TimeProvider.System);

            async Task<IssuedServiceAccessToken> IssueAsync()
            {
                var instant = DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.ToUnixTimeSeconds());
                var assertion = ServiceAssertionTestSigner.Sign(rsa, key.KeyId, placement.ClientId, issuer,
                    Guid.NewGuid(), instant.AddSeconds(-5), instant.AddSeconds(-2), instant.AddSeconds(100));
                var issued = await Service().TryIssueAsync(placement.ClientId, assertion, token);
                Assert.NotNull(issued);
                return issued;
            }

            var first = await IssueAsync();
            var second = await IssueAsync();
            var third = await IssueAsync();

            var context = new AdministrationRequestContext(subject, session, "fixture-human", app,
                "local-session", DateTimeOffset.UtcNow.AddMinutes(10));
            var guard = new ServicePrincipalAdministrationGuard(
                new RbacAdministrationTestContextResolver(AdministrationAuthenticationResult.Authenticated(context)),
                new IdentityScopeAuthorizationService(routes, new PostgreSqlIdentityScopeAssignedCapabilityReader(factory),
                    new RbacTrnCompiler(), externalRbac), routes, catalog,
                new AdministrationAuthorizationOptions("fixture", "services"), registered.Reference, pin, TimeProvider.System);
            var operations = new ServiceAccessTokenAdministrationOperations(guard,
                inventory.CreatePinnedRegistry(issuer, inventory.Revision, inventory.Sha256, humans), adminStore);

            DefaultHttpContext Request()
            {
                var http = new DefaultHttpContext();
                http.Request.RouteValues["identityScopeId"] = scope.ToString("D");
                http.Request.RouteValues["applicationKey"] = app.Value;
                return http;
            }

            using var activity = new Activity("governed-token-revocation-fixture").Start();
            activity.SetTag(SecurityAuditActivityTagNames.CorrelationId, correlation);
            Assert.Equal(AdministrationAccessDecision.Denied,
                (await operations.RevokeAsync(Request(), placement.ClientId, first.TokenId, token)).Access.Decision);

            await using (var connection = (NpgsqlConnection)await factory.OpenAsync(route, token))
            {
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
                    VALUES (@scope, @app, @authority, @read, 1, 'identity-access', 'service-access-token', 'read'),
                           (@scope, @app, @authority, @unrelated, 1, 'identity-access', 'service-client', 'write');
                    INSERT INTO identity_access.identity_scope_administration_group_policy_bindings
                        (identity_scope_id, application_key, group_id, policy_id)
                    VALUES (@scope, @app, @group, @authority);
                    """, connection);
                seed.Parameters.AddWithValue("scope", scope);
                seed.Parameters.AddWithValue("app", app.Value);
                seed.Parameters.AddWithValue("group", group);
                seed.Parameters.AddWithValue("user", subject.UserId);
                seed.Parameters.AddWithValue("authority", authority);
                seed.Parameters.AddWithValue("read", Guid.NewGuid());
                seed.Parameters.AddWithValue("unrelated", Guid.NewGuid());
                await seed.ExecuteNonQueryAsync(token);
            }

            var listed = await operations.ListAsync(Request(), placement.ClientId, 0, 2, token);
            Assert.Equal(AdministrationAccessDecision.Allowed, listed.Access.Decision);
            Assert.NotNull(listed.Value);
            Assert.Equal(2, listed.Value.Count);
            var next = await operations.ListAsync(Request(), placement.ClientId, 2, 2, token);
            Assert.NotNull(next.Value);
            Assert.Single(next.Value);
            Assert.Equal(3, listed.Value.Concat(next.Value).Select(r => r.TokenId).Distinct().Count());
            Assert.Equal(AdministrationAccessDecision.Denied,
                (await operations.RevokeAsync(Request(), placement.ClientId, first.TokenId, token)).Access.Decision);

            await using (var connection = (NpgsqlConnection)await factory.OpenAsync(route, token))
            {
                await using var add = new NpgsqlCommand("""
                    INSERT INTO identity_access.identity_scope_administration_policy_statements
                        (identity_scope_id, application_key, policy_id, statement_id, model_version,
                         capability_resource, capability_feature, capability_action)
                    VALUES (@scope, @app, @authority, @statement, 1, 'identity-access', 'service-access-token', 'write');
                    """, connection);
                add.Parameters.AddWithValue("scope", scope);
                add.Parameters.AddWithValue("app", app.Value);
                add.Parameters.AddWithValue("authority", authority);
                add.Parameters.AddWithValue("statement", writeStatement);
                Assert.Equal(1, await add.ExecuteNonQueryAsync(token));
            }

            // Before migration 0035, absence of the required ledger row must roll back the update.
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                operations.RevokeAsync(Request(), placement.ClientId, first.TokenId, token).AsTask());
            var original = await adminStore.GetAsync(route, placement, first.TokenId, token);
            Assert.NotNull(original);
            Assert.Null(original.RevokedAt);
            Assert.NotNull(await Service().TryAuthenticateAsync(first.RevealBearer(), token));

            var readiness = new PostgreSqlServiceIdentitySchemaReadinessProbe(factory);
            var incomplete = await Assert.ThrowsAsync<PostgreSqlStorageException>(() => readiness.VerifyAsync(route, token));
            Assert.Equal(PostgreSqlStorageFailure.MigrationIntegrityViolation, incomplete.Failure);

            var history = await HistoricalAsync(native, token);
            var migrator = new PostgreSqlSchemaMigrator(factory);
            await migrator.MigrateWithStagedServiceTokenRevocationAuditAsync(route, token);
            await migrator.MigrateWithStagedServiceTokenRevocationAuditAsync(route, token);
            Assert.Equal(history, await HistoricalAsync(native, token));
            Assert.Equal(original, await adminStore.GetAsync(route, placement, first.TokenId, token));
            var earlier = await Assert.ThrowsAsync<PostgreSqlStorageException>(() =>
                migrator.MigrateWithStagedServiceAuditAsync(route, token));
            Assert.Equal(PostgreSqlStorageFailure.MigrationIntegrityViolation, earlier.Failure);

            await readiness.VerifyAsync(route, token);
            string FreshAssertion()
            {
                var instant = DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.ToUnixTimeSeconds());
                return ServiceAssertionTestSigner.Sign(rsa, key.KeyId, placement.ClientId, issuer,
                    Guid.NewGuid(), instant.AddSeconds(-5), instant.AddSeconds(-2), instant.AddSeconds(100));
            }
            var httpTokenId = await ServiceIdentityHostNativeScenario.RunAsync(factory, route, registered, inventory, placement,
                humans, context, externalRbac, FreshAssertion, token);
            await readiness.VerifyAsync(route, token);
            Assert.Equal(history, await HistoricalAsync(native, token));

            // The actor expected by the store must match the actual transaction's ledger row.
            AdministrationAuditActivityContext.Apply(context);
            var mismatch = new ServiceTokenRevocationActor(new SubjectReference(scope, Guid.NewGuid()),
                session, app, "fixture-human", "local-session", correlation);
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                adminStore.TryRevokeGovernedAsync(route, placement, first.TokenId, mismatch, token));
            Assert.Equal(original, await adminStore.GetAsync(route, placement, first.TokenId, token));

            Assert.Equal(AdministrationAccessDecision.Denied,
                (await operations.RevokeAsync(Request(), otherPlacement.ClientId, first.TokenId, token)).Access.Decision);
            Assert.Null((await operations.GetAsync(Request(), otherPlacement.ClientId, first.TokenId, token)).Value);
            var wrongRoute = Request();
            wrongRoute.Request.RouteValues["applicationKey"] = "other-worker";
            Assert.Equal(AdministrationAccessDecision.Denied,
                (await operations.RevokeAsync(wrongRoute, placement.ClientId, first.TokenId, token)).Access.Decision);

            // Real concurrent governed calls on the same token: exactly one mutation/ledger commit.
            var attempts = await Task.WhenAll(Enumerable.Range(0, 12).Select(i => Task.Run(async () =>
            {
                using var concurrent = new Activity("concurrent-governed-token-revocation").Start();
                concurrent.SetTag(SecurityAuditActivityTagNames.CorrelationId, correlation);
                return await operations.RevokeAsync(Request(), placement.ClientId, first.TokenId, token);
            }, token)));
            var successful = Assert.Single(attempts, r => r.Access.Decision == AdministrationAccessDecision.Allowed);
            Assert.NotNull(successful.Value);
            Assert.Equal(first.TokenId, successful.Value.TokenId);
            Assert.NotNull(successful.Value.RevokedAt);
            Assert.All(attempts.Where(r => r.Access.Decision != AdministrationAccessDecision.Allowed),
                r => { Assert.Equal(AdministrationAccessDecision.Denied, r.Access.Decision); Assert.Null(r.Value); });
            Assert.Null(await Service().TryAuthenticateAsync(first.RevealBearer(), token));
            Assert.NotNull(await Service().TryAuthenticateAsync(second.RevealBearer(), token));
            Assert.NotNull(await Service().TryAuthenticateAsync(third.RevealBearer(), token));

            // Suspended parents must not prevent the operator from explicitly revoking a token.
            await principals.TransitionAsync(route, principal, ServicePrincipalStatus.Active,
                ServicePrincipalStatus.Suspended, 2, token);
            var revoked = await operations.RevokeAsync(Request(), placement.ClientId, second.TokenId, token);
            Assert.Equal(AdministrationAccessDecision.Allowed, revoked.Access.Decision);
            Assert.NotNull(revoked.Value);
            Assert.NotNull(revoked.Value.RevokedAt);

            await using (var connection = (NpgsqlConnection)await factory.OpenAsync(route, token))
            {
                await using var remove = new NpgsqlCommand("""
                    DELETE FROM identity_access.identity_scope_administration_policy_statements
                    WHERE identity_scope_id = @scope AND application_key = @app
                      AND policy_id = @authority AND statement_id = @statement;
                    """, connection);
                remove.Parameters.AddWithValue("scope", scope);
                remove.Parameters.AddWithValue("app", app.Value);
                remove.Parameters.AddWithValue("authority", authority);
                remove.Parameters.AddWithValue("statement", writeStatement);
                Assert.Equal(1, await remove.ExecuteNonQueryAsync(token));
            }
            Assert.Equal(AdministrationAccessDecision.Denied,
                (await operations.RevokeAsync(Request(), placement.ClientId, third.TokenId, token)).Access.Decision);
            var retained = await operations.GetAsync(Request(), placement.ClientId, third.TokenId, token);
            Assert.Equal(AdministrationAccessDecision.Allowed, retained.Access.Decision);
            Assert.NotNull(retained.Value);
            Assert.Null(retained.Value.RevokedAt);

            // No evidence from rolled-back, refused, or duplicate attempts; exact human attribution.
            await using var ledger = new NpgsqlCommand("""
                SELECT operation, actor_identity_scope_id, actor_user_id, actor_session_id,
                       actor_client_id, actor_application_key, authentication_context_key, correlation_id,
                       record_key = jsonb_build_object('identity_scope_id', @scope, 'application_key', @app,
                           'service_principal_id', @principal, 'client_registration_id', @client,
                           'token_id', (record_key ->> 'token_id')::uuid),
                       (record_key ->> 'token_id')::uuid
                FROM identity_access.security_mutation_events
                WHERE table_name = 'service_access_tokens' AND identity_scope_id = @scope
                  AND record_key ->> 'token_id' <> @http_token
                  AND application_key = @app ORDER BY mutation_event_id;
                """, native);
            ledger.Parameters.AddWithValue("http_token", httpTokenId.ToString("D"));
            ledger.Parameters.AddWithValue("scope", scope);
            ledger.Parameters.AddWithValue("app", app.Value);
            ledger.Parameters.AddWithValue("principal", principal.ServicePrincipalId);
            ledger.Parameters.AddWithValue("client", placement.RegistrationId);
            await using var rows = await ledger.ExecuteReaderAsync(token);
            foreach (var expected in new[] { first.TokenId, second.TokenId })
            {
                Assert.True(await rows.ReadAsync(token));
                Assert.Equal("UPDATE", rows.GetString(0));
                Assert.Equal(scope, rows.GetGuid(1));
                Assert.Equal(subject.UserId, rows.GetGuid(2));
                Assert.Equal(session, rows.GetGuid(3));
                Assert.Equal("fixture-human", rows.GetString(4));
                Assert.Equal(app.Value, rows.GetString(5));
                Assert.Equal("local-session", rows.GetString(6));
                Assert.Equal(correlation, rows.GetString(7));
                Assert.True(rows.GetBoolean(8));
                Assert.Equal(expected, rows.GetGuid(9));
            }
            Assert.False(await rows.ReadAsync(token));
        }

        private static async Task<string> HistoricalAsync(NpgsqlConnection connection, CancellationToken token)
        {
            await using var command = new NpgsqlCommand("""
                SELECT jsonb_agg(to_jsonb(m) ORDER BY version)::text
                FROM identity_access.schema_migrations AS m WHERE version <= 34;
                """, connection);
            return (string)(await command.ExecuteScalarAsync(token)
                ?? throw new InvalidOperationException("Missing historical migration metadata."));
        }
    }
}
#endif
