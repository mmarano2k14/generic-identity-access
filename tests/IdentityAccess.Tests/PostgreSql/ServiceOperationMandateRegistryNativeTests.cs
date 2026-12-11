#if SERVICE_IDENTITY_NATIVE_QUALIFICATION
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
    /// <summary>Opt-in candidate DDL, real isolated PostgreSQL, no Identity host or live grant.</summary>
    public sealed class ServiceOperationMandateRegistryNativeTests(ITestOutputHelper output)
    {
        private const string ResourceName = "IdentityAccess.Tests.Qualification.ServiceOperationMandates.sql";
        private static readonly ApplicationKey App = new("mandate-worker");
        private sealed record Fixture(ResolvedDatabaseRoute Route, ServiceClientPlacement Placement,
            TenantReference Tenant, ResourceScopeReference Resource, int Model, string Manifest);
        private sealed record Head(long Revision, int Version, string Kind, DateTimeOffset Start,
            DateTimeOffset End, string Operation, Guid Resource);

        [Fact]
        public async Task Isolated_registry_qualifies_monotonic_history_and_concurrent_terminal_transitions()
        {
            var token = TestContext.Current.CancellationToken;
            var settings = MaintenanceSettings();
            var database = ServicePrincipalQualificationConnectionFactory.DatabasePrefix + Guid.NewGuid().ToString("N");
            await using (var maintenance = new NpgsqlConnection(settings.ConnectionString))
            {
                await maintenance.OpenAsync(token);
                await using var verify = new NpgsqlCommand("SELECT current_database()", maintenance);
                Assert.Equal("postgres", (string?)await verify.ExecuteScalarAsync(token));
                await using var create = new NpgsqlCommand($"CREATE DATABASE \"{database}\" WITH TEMPLATE template0;", maintenance);
                await create.ExecuteNonQueryAsync(token);
            }
            output.WriteLine("Isolated mandate qualification database: " + database);
            settings.Database = database;
            var factory = new ServicePrincipalQualificationConnectionFactory(settings.ConnectionString, database);
            var firstRoute = Route();
            var secondRoute = Route();
            await new PostgreSqlSchemaMigrator(factory).MigrateAsync(firstRoute, token);
            await using var db = await factory.OpenNativeAsync(firstRoute, token);
            var before = await MigrationSnapshot(db, token);
            Assert.Equal(35L, await ScalarLong(db, "SELECT count(*) FROM identity_access.schema_migrations", token));
            Assert.Equal(35L, await ScalarLong(db, "SELECT max(version)::bigint FROM identity_access.schema_migrations", token));
            using var stream = typeof(ServiceOperationMandateRegistryNativeTests).Assembly.GetManifestResourceStream(ResourceName)
                ?? throw new InvalidOperationException("Missing isolated mandate DDL resource.");
            using var reader = new StreamReader(stream);
            var sql = await reader.ReadToEndAsync(token);
            await using (var tx = await db.BeginTransactionAsync(token))
            {
                await using var ddl = new NpgsqlCommand(sql, db, tx);
                await ddl.ExecuteNonQueryAsync(token);
                await tx.CommitAsync(token);
            }
            Assert.Equal(before, await MigrationSnapshot(db, token));
            output.WriteLine("PASS: staged 0036 DDL on generated scratch database; canonical migration ledger unchanged");

            var a = await Seed(factory, firstRoute, token);
            var b = await Seed(factory, secondRoute, token);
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
            Assert.Equal(original, await ReadVersion(db, a, id, 1, token));
            Assert.Equal(otherOriginal, await ReadHead(db, b, id, token));
            output.WriteLine("PASS: twelve competing successors, one committed V4, previous V3 retained and separate route unchanged");

            var revocations = await Task.WhenAll(Enumerable.Range(0, 12).Select(_ =>
                Compete(factory, a, id, 3, 4, "revoked", successor.Start, successor.End, token)));
            Assert.Single(revocations, result => result);
            var revoked = await ReadHead(db, a, id, token);
            Assert.Equal(successor with { Revision = 3, Kind = "revoked" }, revoked);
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
            Assert.Equal(before, await MigrationSnapshot(db, token));
            output.WriteLine("PASS: seven retained events, exact co-committed mutation audit, rollback and unchanged canonical migration ledger");
            output.WriteLine("DYNAMIC MANDATE REGISTRY NATIVE FOUNDATION - GREEN");
            output.WriteLine("Scratch database retained for inspection: " + database + "; no operational schema, live Identity or worker effects changed.");
        }

        private static ResolvedDatabaseRoute Route() => new(new DatabaseRouteRequest(App, Guid.NewGuid()),
            ServicePrincipalQualificationConnectionFactory.Destination,
            new ConnectionSecretReference("env:IDENTITY_SERVICE_QUALIFICATION_TEST_ONLY"), 1, 1);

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
            long revision, int version, string kind, DateTimeOffset start, DateTimeOffset end,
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
            command.Parameters.AddWithValue("end", end);
            Assert.Equal(1, await command.ExecuteNonQueryAsync(token));
        }

        private static async Task<bool> Compete(ServicePrincipalQualificationConnectionFactory factory, Fixture f,
            Guid id, long revision, int version, string kind, DateTimeOffset start, DateTimeOffset end, CancellationToken token)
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
                r.GetFieldValue<DateTimeOffset>(3), r.GetFieldValue<DateTimeOffset>(4), r.GetString(5), r.GetGuid(6));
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

        private static async Task<string> MigrationSnapshot(NpgsqlConnection db, CancellationToken token)
        {
            await using var command = new NpgsqlCommand("""
                SELECT jsonb_agg(to_jsonb(m) ORDER BY version)::text FROM identity_access.schema_migrations m;
                """, db);
            return (string)(await command.ExecuteScalarAsync(token) ?? throw new InvalidOperationException("Missing migration snapshot."));
        }

        private static NpgsqlConnectionStringBuilder MaintenanceSettings()
        {
            if (Environment.GetEnvironmentVariable("IDENTITY_SERVICE_QUALIFICATION") != "1")
                throw new InvalidOperationException("Explicit opt-in to native qualification is required.");
            var user = Environment.GetEnvironmentVariable("IDENTITY_SERVICE_QUALIFICATION_PG_USER");
            if (string.IsNullOrWhiteSpace(user) ||
                !int.TryParse(Environment.GetEnvironmentVariable("IDENTITY_SERVICE_QUALIFICATION_PG_PORT"), out var port)
                || port is < 1 or > 65535)
                throw new InvalidOperationException("A local qualification user and port are required.");
            return new NpgsqlConnectionStringBuilder
            {
                Host = "127.0.0.1", Port = port, Database = "postgres", Username = user,
                Password = Environment.GetEnvironmentVariable("IDENTITY_SERVICE_QUALIFICATION_PG_PASSWORD") ?? string.Empty,
                Pooling = false, Enlist = false, Timeout = 5, CommandTimeout = 60, PersistSecurityInfo = false
            };
        }
    }
}
#endif
