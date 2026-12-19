#if SERVICE_OPERATION_MANDATE_NATIVE_QUALIFICATION
using System.Diagnostics;
using IdentityAccess.Api.Security;
using IdentityAccess.Application.Security;
using IdentityAccess.Application.Storage;
using IdentityAccess.Application.Administration;
using IdentityAccess.Application.Authentication;
using IdentityAccess.Application.Routing;
using IdentityAccess.Domain;
using IdentityAccess.Infrastructure.Authentication;
using IdentityAccess.Infrastructure.PostgreSql;
using IdentityAccess.Infrastructure.PostgreSql.Directory;
using IdentityAccess.Rbac;
using Npgsql;

namespace IdentityAccess.Tests.PostgreSql
{
    /// <summary>Opt-in canonical upgrade and routed store, real isolated PostgreSQL, no live grant.</summary>
    public sealed class ServiceOperationMandateRegistryNativeTests(ITestOutputHelper output)
    {
        private static readonly ApplicationKey App = new("mandate-worker");
        private sealed record Fixture(ResolvedDatabaseRoute Route, ServiceClientPlacement Placement,
            TenantReference Tenant, ResourceScopeReference Resource, int Model, string Manifest);
        private sealed record Head(long Revision, int Version, string Kind, DateTimeOffset Start,
            DateTimeOffset? End, string Operation, Guid Resource);

        [Fact]
        public async Task Isolated_registry_qualifies_monotonic_history_and_concurrent_terminal_transitions()
        {
            var token = TestContext.Current.CancellationToken;
            var settings = LocalMandateQualificationSettings.Load();
            var database = ServicePrincipalQualificationConnectionFactory.DatabasePrefix + Guid.NewGuid().ToString("N");
            await using (var maintenance = new NpgsqlConnection(settings.ConnectionString))
            {
                await maintenance.OpenAsync(token);
                await using var verify = new NpgsqlCommand("""
                    SELECT current_database() = 'postgres'
                        AND inet_server_addr() IN ('127.0.0.1'::inet, '::1'::inet)
                        AND inet_server_port() = @port
                        AND current_user::text = @username
                        AND COALESCE((SELECT rolcreatedb OR rolsuper FROM pg_catalog.pg_roles
                            WHERE rolname = current_user), FALSE);
                    """, maintenance);
                verify.Parameters.AddWithValue("port", settings.Port);
                verify.Parameters.AddWithValue("username", settings.Username!);
                if (await verify.ExecuteScalarAsync(token) is not true)
                    throw new InvalidOperationException("Local PostgreSQL maintenance destination and CREATEDB privilege required. No database created.");
                output.WriteLine("PASS: configured local PostgreSQL connection and CREATEDB privilege verified");
                await using var create = new NpgsqlCommand($"CREATE DATABASE \"{database}\" WITH TEMPLATE template0;", maintenance);
                await create.ExecuteNonQueryAsync(token);
            }
            output.WriteLine("Isolated mandate qualification database: " + database);
            settings.Database = database;
            var factory = new ServicePrincipalQualificationConnectionFactory(settings.ConnectionString, database);
            var firstRoute = Route();
            var secondRoute = Route();
            var migrator = new PostgreSqlSchemaMigrator(factory);
            await migrator.MigrateWithStagedServiceTokenRevocationAuditAsync(firstRoute, token);
            await using var db = await factory.OpenNativeAsync(firstRoute, token);
            var before = await MigrationSnapshot(db, token);
            Assert.Equal(35L, await ScalarLong(db, "SELECT count(*) FROM identity_access.schema_migrations", token));
            Assert.Equal(35L, await ScalarLong(db, "SELECT max(version)::bigint FROM identity_access.schema_migrations", token));
            var a = await Seed(factory, firstRoute, token);
            var b = await Seed(factory, secondRoute, token);
            var parents = await ParentSnapshot(db, token);
            var store = new PostgreSqlServiceOperationMandateStore(factory);
            var readiness = new PostgreSqlServiceIdentitySchemaReadinessProbe(factory);
            var notReady = await Assert.ThrowsAsync<PostgreSqlStorageException>(() => readiness.VerifyAsync(firstRoute, token));
            Assert.Equal(PostgreSqlStorageFailure.MigrationIntegrityViolation, notReady.Failure);
            var missing = await Assert.ThrowsAsync<PostgresException>(() => store.GetHeadAsync(firstRoute, Guid.NewGuid(), token));
            Assert.Equal("42P01", missing.SqlState);

            await migrator.MigrateWithStagedServiceMandatesAsync(firstRoute, token);
            var upgraded = await MigrationSnapshot(db, token);
            Assert.Equal(before, await MigrationSnapshot(db, token, 35));
            Assert.Equal(36L, await ScalarLong(db, "SELECT count(*) FROM identity_access.schema_migrations", token));
            Assert.Equal(36L, await ScalarLong(db, "SELECT max(version)::bigint FROM identity_access.schema_migrations", token));
            Assert.Equal(parents, await ParentSnapshot(db, token));
            Assert.Equal(0L, await ScalarLong(db, "SELECT count(*) FROM identity_access.service_operation_mandate_events", token));
            var migration = Assert.Single(PostgreSqlSchemaMigrator.LoadMigrations(), item => item.Version == 36);
            Assert.Equal("0036_service_operation_mandates.sql", migration.Name);
            await using (var checksum = new NpgsqlCommand("SELECT trim(checksum) FROM identity_access.schema_migrations WHERE version=36", db))
                Assert.Equal(migration.Checksum, (string?)await checksum.ExecuteScalarAsync(token));
            await migrator.MigrateWithStagedServiceMandatesAsync(firstRoute, token);
            Assert.Equal(upgraded, await MigrationSnapshot(db, token));
            var beforeStanding = await Assert.ThrowsAsync<PostgreSqlStorageException>(() => readiness.VerifyAsync(firstRoute, token));
            Assert.Equal(PostgreSqlStorageFailure.MigrationIntegrityViolation, beforeStanding.Failure);
            var oldCatalog = await Assert.ThrowsAsync<PostgreSqlStorageException>(() =>
                migrator.MigrateWithStagedServiceTokenRevocationAuditAsync(firstRoute, token));
            Assert.Equal(PostgreSqlStorageFailure.MigrationIntegrityViolation, oldCatalog.Failure);
            Assert.Equal(upgraded, await MigrationSnapshot(db, token));
            output.WriteLine("PASS: canonical 0035 to 0036 upgrade; prior ledger and registered parents unchanged; readiness and repeat migration verified");
            output.WriteLine("Migration 0036 SHA-256 (normalized LF): " + migration.Checksum);
            Assert.Null(await store.GetHeadAsync(firstRoute, Guid.NewGuid(), token));
            output.WriteLine("PASS: missing migration fails closed; empty upgraded registry returns no head");

            var id = Guid.NewGuid();
            var now = await Clock(db, token);
            var oldStart = now.AddHours(-2);
            var oldEnd = now.AddHours(-1);
            var liveStart = now.AddMinutes(-1);
            var liveEnd = now.AddHours(1);
            await Insert(db, null, a, id, 1, 3, "imported", oldStart, oldEnd, token);
            await Insert(db, null, b, id, 1, 1, "imported", liveStart, liveEnd, token);
            var original = await ReadHead(db, a, id, token);
            var otherOriginal = await ReadHead(db, b, id, token);
            Assert.Equal(3, original.Version);
            Assert.Equal(1, otherOriginal.Version);
            Assert.Equal("imported", original.Kind);
            var firstHead = await RequireStoreHead(store, a, id, original, token);
            var otherHead = await RequireStoreHead(store, b, id, otherOriginal, token);
            Assert.False(firstHead.IsWithinValidityWindow(await Clock(db, token)));
            Assert.True(otherHead.IsWithinValidityWindow(await Clock(db, token)));
            var otherApplicationRoute = new ResolvedDatabaseRoute(
                new DatabaseRouteRequest(new ApplicationKey("unrelated-app"), firstRoute.Request.IdentityScopeId),
                firstRoute.DestinationKey, firstRoute.ConnectionSecretReference,
                firstRoute.ConfigurationRevision, firstRoute.RouteVersion);
            Assert.Null(await store.GetHeadAsync(otherApplicationRoute, id, token));
            Assert.Null(await store.GetHeadAsync(secondRoute, Guid.NewGuid(), token));
            output.WriteLine("PASS: exact routed store readback, expired and live imported heads, same ID in distinct scopes, foreign application excluded");
            await Reject(() => Insert(db, null, b, id, 2, 2, "activated", liveStart, liveEnd, token), "23514");
            await Reject(() => Insert(db, null, a, id, 3, 4, "activated", liveStart, liveEnd, token), "23514");
            await Reject(() => Insert(db, null, a, id, 2, 5, "activated", liveStart, liveEnd, token), "23514");
            await Reject(() => Insert(db, null, a, id, 2, 4, "activated", liveStart, liveEnd, token, operation: "other-operation"), "23514");
            await Reject(() => Insert(db, null, a, id, 2, 4, "activated", liveStart, liveEnd, token, external: "foreign-resource"), "23514");
            await Reject(() => Insert(db, null, a, Guid.NewGuid(), 1, 1, "imported", liveStart, liveEnd, token, manifest: new string('0', 64)), "23514");
            await Reject(() => Insert(db, null, a, Guid.NewGuid(), 1, 1, "imported", liveStart, liveEnd, token, external: "foreign-resource"), "23514");
            await Reject(() => Insert(db, null, a, Guid.NewGuid(), 1, 1, "imported", liveStart, liveEnd.AddDays(2), token), "23514");
            Assert.Equal(original, await ReadHead(db, a, id, token));
            Assert.Equal(otherOriginal, await ReadHead(db, b, id, token));
            output.WriteLine("PASS: exact scoped baseline imports, no fabricated pre-import history, immutable pins, expiry and stale/gapped version refusal");

            // Independent physical connections compete for a single next revision.
            var transitionNow = await Clock(db, token);
            var start = transitionNow.AddSeconds(-1);
            var end = transitionNow.AddHours(1);
            var wins = await Task.WhenAll(Enumerable.Range(0, 12).Select(_ =>
                Compete(factory, a, id, 2, 4, "activated", start, end, token)));
            Assert.Single(wins, result => result);
            var successor = await ReadHead(db, a, id, token);
            Assert.Equal(2L, successor.Revision);
            Assert.Equal(4, successor.Version);
            Assert.Equal("activated", successor.Kind);
            var activeHead = await RequireStoreHead(store, a, id, successor, token);
            Assert.True(activeHead.IsWithinValidityWindow(await Clock(db, token)));
            Assert.Equal(4, activeHead.Version);
            Assert.Equal(otherHead, await store.GetHeadAsync(b.Route, id, token));
            Assert.Equal(original, await ReadVersion(db, a, id, 1, token));
            Assert.Equal(otherOriginal, await ReadHead(db, b, id, token));
            output.WriteLine("PASS: twelve competing successors, one committed V4, previous V3 retained and separate route unchanged");

            var revocations = await Task.WhenAll(Enumerable.Range(0, 12).Select(_ =>
                Compete(factory, a, id, 3, 4, "revoked", successor.Start, successor.End, token)));
            Assert.Single(revocations, result => result);
            var revoked = await ReadHead(db, a, id, token);
            Assert.Equal(successor with { Revision = 3, Kind = "revoked" }, revoked);
            var revokedHead = await RequireStoreHead(store, a, id, revoked, token);
            Assert.Equal(ServiceOperationMandateEventKind.Revoked, revokedHead.EventKind);
            Assert.False(revokedHead.IsWithinValidityWindow(await Clock(db, token)));
            Assert.Equal(4, revokedHead.Version);
            Assert.Equal(3L, revokedHead.Revision);
            Assert.Equal(otherHead, await store.GetHeadAsync(b.Route, id, token));
            output.WriteLine("PASS: fresh store resolves successor then terminal revocation; never resurrects older active version");
            Assert.Equal(successor, await ReadVersion(db, a, id, 2, token));
            await Reject(() => Insert(db, null, a, id, 4, 5, "activated", start, end, token), "23514");
            await Reject(() => Insert(db, null, a, id, 4, 4, "revoked", successor.Start, successor.End, token), "23514");
            output.WriteLine("PASS: twelve competing revocations, one terminal event, current-head resolution cannot fall back to V4 or V3");

            // A successor and revocation of an expired version race for the same revision.
            var raceId = Guid.NewGuid();
            await Insert(db, null, a, raceId, 1, 3, "imported", oldStart, oldEnd, token);
            var raceNow = await Clock(db, token);
            var race = await Task.WhenAll(
                Compete(factory, a, raceId, 2, 4, "activated", raceNow.AddSeconds(-1), raceNow.AddHours(1), token),
                Compete(factory, a, raceId, 2, 3, "revoked", oldStart, oldEnd, token));
            Assert.Single(race, result => result);
            var raceHead = await ReadHead(db, a, raceId, token);
            Assert.Equal(2L, raceHead.Revision);
            Assert.Equal(race[0] ? "activated" : "revoked", raceHead.Kind);
            Assert.Equal(race[0] ? 4 : 3, raceHead.Version);
            output.WriteLine("PASS: succession versus revocation CAS race, no split authority");

            // Revocation must not require an active parent; new admissions must.
            var clients = new PostgreSqlServiceClientDirectoryStore(factory, new RsaServiceClientPublicKeyValidator());
            await clients.TransitionClientAsync(b.Route, b.Placement, ServiceClientStatus.Active, ServiceClientStatus.Suspended, 2, token);
            await Reject(() => Insert(db, null, b, Guid.NewGuid(), 1, 1, "imported", liveStart, liveEnd, token), "23514");
            await Insert(db, null, b, id, 2, 1, "revoked", otherOriginal.Start, otherOriginal.End, token);
            Assert.Equal("revoked", (await ReadHead(db, b, id, token)).Kind);
            Assert.Equal(revoked, await ReadHead(db, a, id, token));
            await Reject(() => Execute(db, "UPDATE identity_access.service_operation_mandate_events SET operation_key='changed'", token), "55000");
            await Reject(() => Execute(db, "DELETE FROM identity_access.service_operation_mandate_events", token), "55000");
            await Reject(() => Execute(db, "TRUNCATE identity_access.service_operation_mandate_events", token), "55000");
            output.WriteLine("PASS: disabled parent blocks new imports but permits terminal revocation; UPDATE/DELETE/TRUNCATE refused");

            var eventCount = await ScalarLong(db, "SELECT count(*) FROM identity_access.service_operation_mandate_events", token);
            var rollbackId = Guid.NewGuid();
            await using (var tx = await db.BeginTransactionAsync(token))
            {
                await Insert(db, tx, a, rollbackId, 1, 3, "imported", oldStart, oldEnd, token);
                await using var audit = new NpgsqlCommand("""
                    SELECT count(*) FROM identity_access.security_mutation_events
                    WHERE table_name='service_operation_mandate_events'
                      AND transaction_id=pg_current_xact_id()::text AND record_key->>'mandate_id'=@id;
                    """, db, tx);
                audit.Parameters.AddWithValue("id", rollbackId.ToString("D"));
                Assert.Equal(1L, (long)(await audit.ExecuteScalarAsync(token) ?? throw new InvalidOperationException("Missing audit count")));
                await tx.RollbackAsync(token);
            }
            Assert.Equal(eventCount, await ScalarLong(db, "SELECT count(*) FROM identity_access.service_operation_mandate_events", token));
            Assert.Null(await store.GetHeadAsync(a.Route, rollbackId, token));
            Assert.Equal(7L, eventCount);
            Assert.Equal(eventCount, await ScalarLong(db, """
                SELECT count(*) FROM identity_access.security_mutation_events
                WHERE table_name='service_operation_mandate_events';
                """, token));
            Assert.Equal(eventCount, await ScalarLong(db, """
                SELECT count(*) FROM identity_access.service_operation_mandate_events e
                JOIN identity_access.security_mutation_events m
                  ON m.identity_scope_id=e.identity_scope_id AND m.application_key=e.application_key
                 AND m.table_name='service_operation_mandate_events' AND m.operation='INSERT'
                 AND m.record_key=jsonb_build_object(
                   'identity_scope_id',e.identity_scope_id,'application_key',e.application_key,
                   'mandate_id',e.mandate_id,'revision',e.revision,'mandate_version',e.mandate_version,
                   'event_kind',e.event_kind,'service_principal_id',e.service_principal_id,
                   'client_registration_id',e.client_registration_id,'tenant_id',e.tenant_id,
                   'resource_scope_id',e.resource_scope_id);
                """, token));
            Assert.Equal(upgraded, await MigrationSnapshot(db, token));
            Assert.Equal(revokedHead, await store.GetHeadAsync(a.Route, id, token));
            output.WriteLine("PASS: seven retained events, exact co-committed mutation audit, rollback and unchanged canonical migration ledger");
            await QualifyGovernedMutationsAsync(settings.ConnectionString, database, a, db, token);
            Assert.Equal(upgraded, await MigrationSnapshot(db, token));
            // Upgrade a populated 0036 registry. Previous temporary and revoked
            // heads and every audit receipt must survive byte-for-byte in JSON.
            var oldEvents = await MandateSnapshot(db, token);
            await migrator.MigrateAsync(firstRoute, token);
            Assert.Equal((long)PostgreSqlSchemaMigrator.LoadMigrations().Count, await ScalarLong(db, "SELECT count(*) FROM identity_access.schema_migrations", token));
            Assert.Equal(upgraded, await MigrationSnapshot(db, token, 36));
            Assert.Equal(oldEvents, await MandateSnapshot(db, token));
            await readiness.VerifyAsync(firstRoute, token);
            await readiness.VerifyAsync(secondRoute, token);
            await migrator.MigrateAsync(firstRoute, token);
            Assert.Equal(oldEvents, await MandateSnapshot(db, token));
            Assert.Equal(revokedHead, await store.GetHeadAsync(a.Route, id, token));

            var standingId = Guid.NewGuid();
            await Insert(db, null, a, standingId, 1, 1, "imported", liveStart, null, token);
            var standing = await store.GetHeadAsync(a.Route, standingId, token);
            Assert.NotNull(standing);
            Assert.True(standing.IsStanding);
            Assert.Null(standing.ExpiresAt);
            Assert.True(standing.IsWithinValidityWindow(now.AddYears(20)));
            await Reject(() => Insert(db, null, a, standingId, 2, 2, "activated", liveStart, liveEnd, token), "23514");
            await Reject(() => Insert(db, null, a, standingId, 2, 1, "revoked", liveStart, liveEnd, token), "23514");
            var temporaryId = Guid.NewGuid();
            await Insert(db, null, a, temporaryId, 1, 1, "imported", oldStart, oldEnd, token);
            await Reject(() => Insert(db, null, a, temporaryId, 2, 2, "activated", liveStart, null, token), "23514");
            await Reject(() => Insert(db, null, a, temporaryId, 2, 1, "revoked", oldStart, null, token), "23514");
            var standingRevocations = await Task.WhenAll(Enumerable.Range(0, 12).Select(_ =>
                Compete(factory, a, standingId, 2, 1, "revoked", liveStart, null, token)));
            Assert.Single(standingRevocations, result => result);
            var terminal = await store.GetHeadAsync(a.Route, standingId, token);
            Assert.NotNull(terminal);
            Assert.True(terminal.IsStanding);
            Assert.Equal(ServiceOperationMandateEventKind.Revoked, terminal.EventKind);
            Assert.False(terminal.IsWithinValidityWindow(now.AddYears(20)));
            await Reject(() => Insert(db, null, a, standingId, 3, 2, "activated", liveStart, liveEnd, token), "23514");
            await QualifyGovernedStandingAsync(settings.ConnectionString, database, a, db, token);
            output.WriteLine("STANDING MANDATES 0037 - NATIVE GREEN");
            output.WriteLine("DYNAMIC MANDATE GOVERNED MUTATION STORE - GREEN");
            output.WriteLine("DYNAMIC MANDATE REGISTRY NATIVE FOUNDATION - GREEN");
            output.WriteLine("DYNAMIC MANDATE CANONICAL MIGRATION AND ROUTED STORE - GREEN");
            output.WriteLine("Scratch database retained for inspection: " + database + "; no operational schema, live Identity or worker effects changed.");
        }

        // Actual PostgreSQL connection factory, transaction and mutation ledger.
        // The human context is a test fixture; live human authorization/HTTP remains the final campaign.
        private async Task QualifyGovernedMutationsAsync(string connectionString, string database,
            Fixture fixture, NpgsqlConnection db, CancellationToken token)
        {
            await using var factory = new PostgreSqlConnectionFactory(
                new MandateScratchSecretResolver(connectionString, database, fixture.Route.ConnectionSecretReference),
                new PostgreSqlStorageOptions { MinimumPoolSize = 0, MaximumPoolSize = 8 });
            var reads = new PostgreSqlServiceOperationMandateStore(factory);
            var writes = new PostgreSqlServiceOperationMandateAdministrationStore(factory);
            await using (var routed = (NpgsqlConnection)await factory.OpenAsync(fixture.Route, token))
            {
                await using var verify = new NpgsqlCommand("SELECT current_database()", routed);
                Assert.Equal(database, (string?)await verify.ExecuteScalarAsync(token));
            }
            var now = await Clock(db, token);
            var baseline = new ServiceOperationMandateHead(Guid.NewGuid(), 1, 3,
                ServiceOperationMandateEventKind.Imported, fixture.Placement, "read-resource",
                new ApplicationSecurityModelReference(fixture.Route.Request.IdentityScopeId, fixture.Route.Request.Application, fixture.Model),
                fixture.Manifest, fixture.Resource, new ResourceScopeTypeKey("business"), "fixture-resource",
                now.AddHours(-2), now.AddHours(-1), now);
            var context = new AdministrationRequestContext(
                new SubjectReference(fixture.Route.Request.IdentityScopeId, Guid.NewGuid()), Guid.NewGuid(),
                "fixture-human", fixture.Route.Request.Application, "local-session", now.AddMinutes(10));
            var correlation = Guid.NewGuid().ToString("D");
            using var activity = new Activity("mandate-native-human-audit").Start();
            activity.SetTag(SecurityAuditActivityTagNames.CorrelationId, correlation);
            AdministrationAuditActivityContext.Apply(context);
            var actor = new ServiceOperationMandateMutationActor(context.Subject, context.SessionId,
                context.Application, context.ClientId, context.AuthenticationContextKey, correlation, context.ExpiresAt);
            var wrongActor = new ServiceOperationMandateMutationActor(
                new SubjectReference(context.Subject.IdentityScopeId, Guid.NewGuid()), context.SessionId,
                context.Application, context.ClientId, context.AuthenticationContextKey, correlation, context.ExpiresAt);
            var expiredActor = new ServiceOperationMandateMutationActor(context.Subject, context.SessionId,
                context.Application, context.ClientId, context.AuthenticationContextKey, correlation, now.AddSeconds(-1));

            var before = await ScalarLong(db, "SELECT count(*) FROM identity_access.service_operation_mandate_events", token);
            await Assert.ThrowsAsync<InvalidOperationException>(() => writes.AppendGovernedAsync(fixture.Route, baseline,
                ServiceOperationMandateEventKind.Imported, null, wrongActor, token));
            Assert.Null(await reads.GetHeadAsync(fixture.Route, baseline.MandateId, token));
            await Assert.ThrowsAsync<InvalidOperationException>(() => writes.AppendGovernedAsync(fixture.Route, baseline,
                ServiceOperationMandateEventKind.Imported, null, expiredActor, token));
            Assert.Null(await reads.GetHeadAsync(fixture.Route, baseline.MandateId, token));
            Assert.Equal(before, await ScalarLong(db, "SELECT count(*) FROM identity_access.service_operation_mandate_events", token));
            output.WriteLine("PASS: mismatched or expired human audit actor rolls back the complete append");

            var imported = await writes.AppendGovernedAsync(fixture.Route, baseline,
                ServiceOperationMandateEventKind.Imported, null, actor, token);
            Assert.Equal(3, imported.Version);
            Assert.Equal(1L, imported.Revision);
            Assert.Equal(imported, await reads.GetHeadAsync(fixture.Route, baseline.MandateId, token));
            await Assert.ThrowsAsync<IdentityConcurrencyException>(() => writes.AppendGovernedAsync(fixture.Route, baseline,
                ServiceOperationMandateEventKind.Imported, null, actor, token));

            async Task<ServiceOperationMandateHead?> Compete()
            {
                try
                {
                    return await writes.AppendGovernedAsync(fixture.Route, imported,
                        ServiceOperationMandateEventKind.Activated, 60, actor, token);
                }
                catch (IdentityConcurrencyException) { return null; }
            }
            var competitors = await Task.WhenAll(Compete(), Compete());
            var successor = Assert.Single(competitors.OfType<ServiceOperationMandateHead>());
            Assert.Equal(4, successor.Version);
            Assert.Equal(2L, successor.Revision);
            Assert.Equal(TimeSpan.FromMinutes(60), successor.ExpiresAt!.Value - successor.NotBefore);
            Assert.True(successor.NotBefore >= imported.ExpiresAt!.Value);
            await Assert.ThrowsAsync<IdentityConcurrencyException>(() => writes.AppendGovernedAsync(fixture.Route, imported,
                ServiceOperationMandateEventKind.Revoked, null, actor, token));
            var revoked = await writes.AppendGovernedAsync(fixture.Route, successor,
                ServiceOperationMandateEventKind.Revoked, null, actor, token);
            Assert.Equal(4, revoked.Version);
            Assert.Equal(3L, revoked.Revision);
            Assert.Equal(ServiceOperationMandateEventKind.Revoked, revoked.EventKind);
            Assert.Equal(revoked, await reads.GetHeadAsync(fixture.Route, baseline.MandateId, token));
            await Assert.ThrowsAsync<IdentityConcurrencyException>(() => writes.AppendGovernedAsync(fixture.Route, revoked,
                ServiceOperationMandateEventKind.Activated, 60, actor, token));

            await using var audit = new NpgsqlCommand("""
                SELECT count(*) FROM identity_access.security_mutation_events
                WHERE table_name='service_operation_mandate_events' AND operation='INSERT'
                  AND identity_scope_id=@scope AND application_key=@app
                  AND record_key->>'mandate_id'=@mandate
                  AND actor_identity_scope_id=@scope AND actor_user_id=@user
                  AND actor_session_id=@session AND actor_client_id=@client AND actor_application_key=@app
                  AND authentication_context_key=@auth_context AND correlation_id=@correlation;
                """, db);
            audit.Parameters.AddWithValue("scope", actor.Subject.IdentityScopeId);
            audit.Parameters.AddWithValue("app", actor.Application.Value);
            audit.Parameters.AddWithValue("mandate", baseline.MandateId.ToString("D"));
            audit.Parameters.AddWithValue("user", actor.Subject.UserId);
            audit.Parameters.AddWithValue("session", actor.SessionId);
            audit.Parameters.AddWithValue("client", actor.ClientId);
            audit.Parameters.AddWithValue("auth_context", actor.AuthenticationContextKey);
            audit.Parameters.AddWithValue("correlation", actor.CorrelationId);
            Assert.Equal(3L, (long)(await audit.ExecuteScalarAsync(token) ?? throw new InvalidOperationException("Missing audit count.")));
            Assert.Equal(before + 3, await ScalarLong(db, "SELECT count(*) FROM identity_access.service_operation_mandate_events", token));
            output.WriteLine("PASS: governed import, one concurrent successor, terminal revocation and three exact human mutation receipts");
        }

        private static async Task<string> MandateSnapshot(NpgsqlConnection db, CancellationToken token)
        {
            await using var command = new NpgsqlCommand("""
                SELECT jsonb_build_object(
                    'events',(SELECT jsonb_agg(to_jsonb(e) - 'reviewed_renewal' ORDER BY identity_scope_id,application_key,mandate_id,revision)
                              FROM identity_access.service_operation_mandate_events e),
                    'audits',(SELECT jsonb_agg(to_jsonb(m) ORDER BY (to_jsonb(m))::text)
                              FROM identity_access.security_mutation_events m WHERE table_name='service_operation_mandate_events'))::text;
                """, db);
            return (string)(await command.ExecuteScalarAsync(token) ?? throw new InvalidOperationException("Mandate snapshot missing."));
        }

        private static async Task QualifyGovernedStandingAsync(string connectionString, string database,
            Fixture fixture, NpgsqlConnection db, CancellationToken token)
        {
            await using var factory = new PostgreSqlConnectionFactory(
                new MandateScratchSecretResolver(connectionString, database, fixture.Route.ConnectionSecretReference),
                new PostgreSqlStorageOptions { MinimumPoolSize = 0, MaximumPoolSize = 8 });
            var reads = new PostgreSqlServiceOperationMandateStore(factory);
            var writes = new PostgreSqlServiceOperationMandateAdministrationStore(factory);
            var now = await Clock(db, token);
            var baseline = new ServiceOperationMandateHead(Guid.NewGuid(), 1, 1, ServiceOperationMandateEventKind.Imported,
                fixture.Placement,"read-resource",new ApplicationSecurityModelReference(fixture.Route.Request.IdentityScopeId,
                fixture.Route.Request.Application,fixture.Model),fixture.Manifest,fixture.Resource,new ResourceScopeTypeKey("business"),
                "fixture-resource",now,null,now);
            var context = new AdministrationRequestContext(new SubjectReference(fixture.Route.Request.IdentityScopeId,Guid.NewGuid()),
                Guid.NewGuid(),"fixture-human",fixture.Route.Request.Application,"local-session",now.AddMinutes(10));
            var correlation = Guid.NewGuid().ToString("D");
            using var activity = new Activity("standing-mandate-human-audit").Start();
            activity.SetTag(SecurityAuditActivityTagNames.CorrelationId,correlation);
            AdministrationAuditActivityContext.Apply(context);
            var actor = new ServiceOperationMandateMutationActor(context.Subject,context.SessionId,context.Application,
                context.ClientId,context.AuthenticationContextKey,correlation,context.ExpiresAt);
            var imported = await writes.AppendGovernedAsync(fixture.Route,baseline,ServiceOperationMandateEventKind.Imported,null,actor,token);
            Assert.True(imported.IsStanding);
            Assert.Equal(imported,await reads.GetHeadAsync(fixture.Route,baseline.MandateId,token));
            await Assert.ThrowsAsync<IdentityConcurrencyException>(() => writes.AppendGovernedAsync(fixture.Route,imported,
                ServiceOperationMandateEventKind.Activated,60,actor,token));
            var until = new DateTimeOffset(now.Year,now.Month,now.Day,12,0,0,TimeSpan.Zero).AddMonths(1);
            var limited = await writes.RenewGovernedAsync(fixture.Route,imported,new ReviewedMandateValidity(until),actor,token);
            Assert.Equal(until,limited.ExpiresAt);
            await Assert.ThrowsAsync<IdentityConcurrencyException>(() => writes.RenewGovernedAsync(fixture.Route,imported,
                new ReviewedMandateValidity(until.AddMonths(1)),actor,token));
            var permanent = await writes.RenewGovernedAsync(fixture.Route,limited,new ReviewedMandateValidity(null),actor,token);
            Assert.True(permanent.IsStanding);
            Assert.Equal(3,permanent.Version);
            var revoked = await writes.AppendGovernedAsync(fixture.Route,permanent,ServiceOperationMandateEventKind.Revoked,null,actor,token);
            Assert.Null(revoked.ExpiresAt);
            Assert.Equal(4L,revoked.Revision);
            Assert.False(revoked.IsWithinValidityWindow(now));
            Assert.Equal(revoked,await reads.GetHeadAsync(fixture.Route,baseline.MandateId,token));
            await Assert.ThrowsAsync<IdentityConcurrencyException>(() => writes.AppendGovernedAsync(fixture.Route,revoked,
                ServiceOperationMandateEventKind.Activated,60,actor,token));
        }

        internal sealed class MandateScratchSecretResolver : IConnectionSecretResolver
        {
            private readonly string connectionString;
            private readonly ConnectionSecretReference expectedReference;

            internal MandateScratchSecretResolver(string connectionString, string database, ConnectionSecretReference reference)
            {
                var settings = new NpgsqlConnectionStringBuilder(connectionString);
                const string prefix = ServicePrincipalQualificationConnectionFactory.DatabasePrefix;
                if (settings.Host is not ("localhost" or "127.0.0.1" or "::1") ||
                    settings.Database != database || !database.StartsWith(prefix, StringComparison.Ordinal) ||
                    !Guid.TryParseExact(database[prefix.Length..], "N", out _))
                    throw new InvalidOperationException("Only the generated local mandate scratch database is permitted.");
                this.connectionString = settings.ConnectionString;
                expectedReference = reference;
            }

            public ValueTask<string> ResolveAsync(ConnectionSecretReference reference, CancellationToken token)
            {
                token.ThrowIfCancellationRequested();
                if (reference != expectedReference)
                    throw new InvalidOperationException("Unexpected qualification connection reference.");
                return ValueTask.FromResult(connectionString);
            }
        }

        private static async Task<ServiceOperationMandateHead> RequireStoreHead(IServiceOperationMandateStore store,
            Fixture fixture, Guid id, Head expected, CancellationToken token)
        {
            var observed = await store.GetHeadAsync(fixture.Route, id, token);
            Assert.NotNull(observed);
            Assert.Equal(id, observed.MandateId);
            Assert.Equal(expected.Revision, observed.Revision);
            Assert.Equal(expected.Version, observed.Version);
            Assert.Equal(expected.Kind, observed.EventKind.ToString().ToLowerInvariant());
            Assert.Equal(expected.Start, observed.NotBefore);
            Assert.Equal(expected.End, observed.ExpiresAt);
            Assert.Equal(expected.Operation, observed.OperationKey);
            Assert.Equal(fixture.Resource, observed.Target);
            Assert.Equal(expected.Resource, observed.Target.ResourceScopeId);
            Assert.Equal(fixture.Placement, observed.Placement);
            Assert.Equal(fixture.Manifest, observed.ManifestSha256);
            Assert.Equal(new ApplicationSecurityModelReference(fixture.Route.Request.IdentityScopeId,
                fixture.Route.Request.Application, fixture.Model), observed.Model);
            Assert.Equal(new ResourceScopeTypeKey("business"), observed.ScopeType);
            Assert.Equal("fixture-resource", observed.ExternalResourceId);
            return observed;
        }

        private static async Task<string> ParentSnapshot(NpgsqlConnection db, CancellationToken token)
        {
            await using var command = new NpgsqlCommand("""
                SELECT jsonb_build_object(
                    'principals', (SELECT jsonb_agg(to_jsonb(p) ORDER BY p.identity_scope_id, p.service_principal_id) FROM identity_access.service_principals p),
                    'clients', (SELECT jsonb_agg(to_jsonb(c) ORDER BY c.client_registration_id) FROM identity_access.service_client_registrations c),
                    'models', (SELECT jsonb_agg(to_jsonb(m) ORDER BY m.identity_scope_id, m.application_key, m.model_version) FROM identity_access.application_security_model_registrations m),
                    'resources', (SELECT jsonb_agg(to_jsonb(r) ORDER BY r.identity_scope_id, r.tenant_id, r.application_key, r.resource_scope_id) FROM identity_access.resource_scopes r)
                )::text;
                """, db);
            return (string)(await command.ExecuteScalarAsync(token) ?? throw new InvalidOperationException("Missing registered parent snapshot."));
        }

        private static ResolvedDatabaseRoute Route() => new(new DatabaseRouteRequest(App, Guid.NewGuid()),
            ServicePrincipalQualificationConnectionFactory.Destination,
            new ConnectionSecretReference("qualification:local-mandate-scratch"), 1, 1);

        private static async Task<Fixture> Seed(ServicePrincipalQualificationConnectionFactory factory, ResolvedDatabaseRoute route, CancellationToken token)
        {
            var scope = route.Request.IdentityScopeId;
            var principal = new ServicePrincipalReference(scope, Guid.NewGuid());
            var placement = new ServiceClientPlacement(Guid.NewGuid(), principal, App);
            var tenant = new TenantReference(scope, Guid.NewGuid());
            var resource = new ResourceScopeReference(tenant, App, Guid.NewGuid());
            var manifest = new ApplicationSecurityManifest(1, App, 1, "fixture", ["services"],
                [new ApplicationSecurityManifestCapability(new CapabilityKey("asset", "registry", "read"), "Read asset")]);
            var pin = new ApplicationSecurityManifestFingerprint().Compute(manifest);
            var registered = await new PostgreSqlApplicationSecurityCatalogStore(factory).RegisterAsync(route,
                new RegisteredApplicationSecurityModel(scope, manifest, pin), token);
            var principals = new PostgreSqlServicePrincipalDirectoryStore(factory);
            await principals.CreateAsync(route, new ServicePrincipal(principal, App, "Mandate fixture"), token);
            await principals.TransitionAsync(route, principal, ServicePrincipalStatus.Pending, ServicePrincipalStatus.Active, 1, token);
            var clients = new PostgreSqlServiceClientDirectoryStore(factory, new RsaServiceClientPublicKeyValidator());
            await clients.CreateClientAsync(route, placement, token);
            await clients.TransitionClientAsync(route, placement, ServiceClientStatus.Pending, ServiceClientStatus.Active, 1, token);
            await new PostgreSqlTenantDirectoryStore(factory).CreateAsync(route, new Tenant(tenant, "Fixture tenant"), token);
            await using (var native = await factory.OpenNativeAsync(route, token))
            {
                await using var seed = new NpgsqlCommand("""
                    INSERT INTO identity_access.application_scope_types
                    (identity_scope_id,application_key,model_version,scope_type_key,display_name,can_attach_to_tenant)
                    VALUES (@scope,@app,@model,'business','Fixture resource type',TRUE);
                    """, native);
                seed.Parameters.AddWithValue("scope", scope);
                seed.Parameters.AddWithValue("app", App.Value);
                seed.Parameters.AddWithValue("model", registered.Reference.Version);
                await seed.ExecuteNonQueryAsync(token);
            }
            await new PostgreSqlResourceScopeStore(factory).CreateAsync(route,
                new ResourceScope(resource, registered.Reference.Version, new ResourceScopeTypeKey("business"),
                    "fixture-resource", "Fixture resource", null), token);
            return new Fixture(route, placement, tenant, resource, registered.Reference.Version, pin);
        }

        private static async Task Insert(NpgsqlConnection db, NpgsqlTransaction? tx, Fixture f, Guid id,
            long revision, int version, string kind, DateTimeOffset start, DateTimeOffset? end,
            CancellationToken token, string operation = "read-resource", string external = "fixture-resource", string? manifest = null)
        {
            await using var command = new NpgsqlCommand("""
                INSERT INTO identity_access.service_operation_mandate_events
                    (identity_scope_id,application_key,mandate_id,revision,mandate_version,event_kind,
                    service_principal_id,client_registration_id,operation_key,model_version,manifest_sha256,
                    tenant_id,resource_scope_id,scope_type_key,external_resource_id,not_before,expires_at)
                VALUES (@scope,@app,@id,@revision,@version,@kind,@principal,@client,@operation,@model,
                    @manifest,@tenant,@resource,'business',@external,@start,@end);
                """, db, tx);
            Bind(command, f, id);
            command.Parameters.AddWithValue("revision", revision);
            command.Parameters.AddWithValue("version", version);
            command.Parameters.AddWithValue("kind", kind);
            command.Parameters.AddWithValue("principal", f.Placement.Principal.ServicePrincipalId);
            command.Parameters.AddWithValue("client", f.Placement.RegistrationId);
            command.Parameters.AddWithValue("operation", operation);
            command.Parameters.AddWithValue("model", f.Model);
            command.Parameters.AddWithValue("manifest", manifest ?? f.Manifest);
            command.Parameters.AddWithValue("tenant", f.Tenant.TenantId);
            command.Parameters.AddWithValue("resource", f.Resource.ResourceScopeId);
            command.Parameters.AddWithValue("external", external);
            command.Parameters.AddWithValue("start", start);
            command.Parameters.AddWithValue("end", NpgsqlTypes.NpgsqlDbType.TimestampTz, (object?)end ?? DBNull.Value);
            Assert.Equal(1, await command.ExecuteNonQueryAsync(token));
        }

        private static async Task<bool> Compete(ServicePrincipalQualificationConnectionFactory factory, Fixture f,
            Guid id, long revision, int version, string kind, DateTimeOffset start, DateTimeOffset? end, CancellationToken token)
        {
            await using var db = await factory.OpenNativeAsync(f.Route, token);
            try { await Insert(db, null, f, id, revision, version, kind, start, end, token); return true; }
            catch (PostgresException ex) when (ex.SqlState is "23505" or "23514") { return false; }
        }

        private static Task<Head> ReadHead(NpgsqlConnection db, Fixture f, Guid id, CancellationToken token) =>
            Read(db, f, id, null, token);
        private static Task<Head> ReadVersion(NpgsqlConnection db, Fixture f, Guid id, long revision, CancellationToken token) =>
            Read(db, f, id, revision, token);

        private static async Task<Head> Read(NpgsqlConnection db, Fixture f, Guid id, long? revision, CancellationToken token)
        {
            const string columns = "revision,mandate_version,event_kind,not_before,expires_at,operation_key,resource_scope_id";
            var sql = revision.HasValue
                ? "SELECT " + columns + " FROM identity_access.service_operation_mandate_events WHERE identity_scope_id=@scope AND application_key=@app AND mandate_id=@id AND revision=@revision"
                : "SELECT " + columns + " FROM identity_access.service_operation_mandate_heads WHERE identity_scope_id=@scope AND application_key=@app AND mandate_id=@id";
            await using var command = new NpgsqlCommand(sql, db);
            Bind(command, f, id);
            if (revision.HasValue) command.Parameters.AddWithValue("revision", revision.Value);
            await using var r = await command.ExecuteReaderAsync(token);
            Assert.True(await r.ReadAsync(token));
            var result = new Head(r.GetInt64(0), r.GetInt32(1), r.GetString(2),
                r.GetFieldValue<DateTimeOffset>(3), r.IsDBNull(4) ? null : r.GetFieldValue<DateTimeOffset>(4), r.GetString(5), r.GetGuid(6));
            Assert.False(await r.ReadAsync(token));
            return result;
        }

        private static void Bind(NpgsqlCommand command, Fixture f, Guid id)
        {
            command.Parameters.AddWithValue("scope", f.Route.Request.IdentityScopeId);
            command.Parameters.AddWithValue("app", f.Route.Request.Application.Value);
            command.Parameters.AddWithValue("id", id);
        }

        private static async Task Reject(Func<Task> operation, string state)
        {
            var error = await Assert.ThrowsAsync<PostgresException>(operation);
            Assert.Equal(state, error.SqlState);
        }

        private static async Task Execute(NpgsqlConnection db, string sql, CancellationToken token)
        {
            await using var command = new NpgsqlCommand(sql, db);
            await command.ExecuteNonQueryAsync(token);
        }

        private static async Task<long> ScalarLong(NpgsqlConnection db, string sql, CancellationToken token)
        {
            await using var command = new NpgsqlCommand(sql, db);
            return (long)(await command.ExecuteScalarAsync(token) ?? throw new InvalidOperationException("Missing count."));
        }

        private static async Task<DateTimeOffset> Clock(NpgsqlConnection db, CancellationToken token)
        {
            await using var command = new NpgsqlCommand("SELECT clock_timestamp()", db);
            await using var r = await command.ExecuteReaderAsync(token);
            Assert.True(await r.ReadAsync(token));
            return r.GetFieldValue<DateTimeOffset>(0);
        }

        private static async Task<string> MigrationSnapshot(NpgsqlConnection db, CancellationToken token, int through = int.MaxValue)
        {
            await using var command = new NpgsqlCommand("""
                SELECT jsonb_agg(to_jsonb(m) ORDER BY version)::text FROM identity_access.schema_migrations m
                WHERE version <= @through;
                """, db);
            command.Parameters.AddWithValue("through", through);
            return (string)(await command.ExecuteScalarAsync(token) ?? throw new InvalidOperationException("Missing migration snapshot."));
        }

    }
}
#endif
