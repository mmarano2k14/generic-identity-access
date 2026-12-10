#if SERVICE_IDENTITY_NATIVE_QUALIFICATION
using System.Data.Common;
using System.Security.Cryptography;
using System.Text;
using IdentityAccess.Application.Routing;
using IdentityAccess.Application.Storage;
using IdentityAccess.Domain;
using IdentityAccess.Infrastructure.PostgreSql;
using IdentityAccess.Infrastructure.PostgreSql.Directory;
using Npgsql;

namespace IdentityAccess.Tests.PostgreSql
{
    /// <summary>Explicitly opted-in native qualification against a newly created local database.</summary>
    public sealed class ServicePrincipalNativePostgreSqlTests(ITestOutputHelper output)
    {
        private const string Destination = "service-identity-qualification";
        private const string DatabasePrefix = "identity_service_qual_";
        private static readonly ApplicationKey Application = new("example-worker");
        private static readonly ApplicationKey OtherApplication = new("other-worker");

        [Fact]
        public async Task FreshDatabaseQualifiesServiceDirectory()
        {
            var token = TestContext.Current.CancellationToken;
            var database = DatabasePrefix + Guid.NewGuid().ToString("N");
            var settings = MaintenanceSettings();
            await using (var maintenance = new NpgsqlConnection(settings.ConnectionString))
            {
                await maintenance.OpenAsync(token);
                await using var verify = new NpgsqlCommand("SELECT current_database();", maintenance);
                Assert.Equal("postgres", (string?)await verify.ExecuteScalarAsync(token));
                // The identifier is generated locally, never accepted from configuration or a caller.
                await using var create = new NpgsqlCommand(
                    $"CREATE DATABASE \"{database}\" WITH TEMPLATE template0;", maintenance);
                await create.ExecuteNonQueryAsync(token);
            }

            output.WriteLine("Isolated database: " + database);
            settings.Database = database;
            var factory = new QualificationConnectionFactory(settings.ConnectionString, database);
            var scopeA = Guid.NewGuid();
            var scopeB = Guid.NewGuid();
            var routeA = Route(scopeA, Application);
            var routeB = Route(scopeB, Application);
            var routeOther = Route(scopeA, OtherApplication);
            var migrator = new PostgreSqlSchemaMigrator(factory);
            await migrator.MigrateAsync(routeA, token);
            await migrator.MigrateAsync(routeA, token);
            output.WriteLine("PASS: existing embedded migrations and repeat checksum verification");

            var candidate = File.ReadAllText(Path.Combine(RepositoryRoot(), "docs", "service-identity",
                "service_principals.candidate.sql")).ReplaceLineEndings("\n");
            output.WriteLine("Candidate SHA-256 (normalized LF): " +
                Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(candidate))).ToLowerInvariant());
            await using (var connection = await factory.OpenNativeAsync(routeA, token))
            {
                await using var transaction = await connection.BeginTransactionAsync(token);
                await using var install = new NpgsqlCommand(candidate, connection, transaction);
                await install.ExecuteNonQueryAsync(token);
                await transaction.CommitAsync(token);
            }

            var store = new PostgreSqlServicePrincipalDirectoryStore(factory);
            var principalA = new ServicePrincipalReference(scopeA, Guid.NewGuid());
            var principalB = new ServicePrincipalReference(scopeB, principalA.ServicePrincipalId);
            var principalOther = new ServicePrincipalReference(scopeA, Guid.NewGuid());
            var initial = await store.CreateAsync(routeA, new ServicePrincipal(principalA, Application, "Worker A"), token);
            Assert.Equal(1L, initial.Version);
            Assert.Equal(ServicePrincipalStatus.Pending, initial.Value.Status);
            await store.CreateAsync(routeB, new ServicePrincipal(principalB, Application, "Worker B"), token);
            await store.CreateAsync(routeOther,
                new ServicePrincipal(principalOther, OtherApplication, "Other application"), token);

            var observed = await store.GetAsync(routeA, principalA, token);
            Assert.NotNull(observed);
            Assert.Equal("Worker A", observed.Value.DisplayName);
            Assert.Equal(principalA, Assert.Single(await store.ListAsync(routeA, 0, 100, token)).Value.Reference);
            Assert.Equal(principalB, Assert.Single(await store.ListAsync(routeB, 0, 100, token)).Value.Reference);
            Assert.Equal(principalOther, Assert.Single(await store.ListAsync(routeOther, 0, 100, token)).Value.Reference);
            Assert.Empty(await store.ListAsync(routeA, 1, 100, token));
            Assert.Null(await store.GetAsync(routeOther, principalA, token));
            Assert.Null(await store.GetAsync(routeA, principalOther, token));
            await Assert.ThrowsAsync<IdentityConcurrencyException>(() => store.TransitionAsync(routeOther,
                principalA, ServicePrincipalStatus.Pending, ServicePrincipalStatus.Active, 1, token));
            var duplicate = await Assert.ThrowsAsync<PostgresException>(() => store.CreateAsync(routeOther,
                new ServicePrincipal(principalA, OtherApplication, "Duplicate"), token));
            Assert.Equal("23505", duplicate.SqlState);
            output.WriteLine("PASS: native persistence, scoped reads, pagination and scoped uniqueness");

            await using (var guardConnection = await factory.OpenNativeAsync(routeA, token))
            {
                var invalidReference = new ServicePrincipalReference(scopeA, Guid.NewGuid());
                await RejectAsync(guardConnection, invalidReference, """
                    INSERT INTO identity_access.service_principals
                        (identity_scope_id, service_principal_id, application_key, display_name, status)
                    VALUES (@scope, @principal, 'example-worker', 'Invalid registration', 2);
                    """, "23514", token);
                Assert.Null(await store.GetAsync(routeA, invalidReference, token));
                Assert.Equal(0L, await LedgerCountAsync(guardConnection, null, invalidReference, Application, token));
                await RejectAsync(guardConnection, principalA, """
                    UPDATE identity_access.service_principals
                    SET status = 2
                    WHERE identity_scope_id = @scope AND service_principal_id = @principal;
                    """, "23514", token);
                await RejectAsync(guardConnection, principalA, """
                    UPDATE identity_access.service_principals
                    SET status = 2, row_version = row_version + 1, display_name = 'Changed'
                    WHERE identity_scope_id = @scope AND service_principal_id = @principal;
                    """, "23514", token);
            }
            output.WriteLine("PASS: pending-only insert, exact version increment and immutable metadata");

            async Task<bool> ActivateAsync()
            {
                try
                {
                    var result = await store.TransitionAsync(routeA, principalA,
                        ServicePrincipalStatus.Pending, ServicePrincipalStatus.Active, 1, token);
                    Assert.Equal(2L, result.Version);
                    Assert.Equal(ServicePrincipalStatus.Active, result.Value.Status);
                    return true;
                }
                catch (IdentityConcurrencyException)
                {
                    return false;
                }
            }

            // Separate store operations open separate physical connections; the same observed row version competes.
            var competing = await Task.WhenAll(ActivateAsync(), ActivateAsync());
            Assert.Single(competing, value => value);
            Assert.Single(competing, value => !value);
            var suspended = await store.TransitionAsync(routeA, principalA,
                ServicePrincipalStatus.Active, ServicePrincipalStatus.Suspended, 2, token);
            Assert.Equal(3L, suspended.Version);
            await Assert.ThrowsAsync<IdentityConcurrencyException>(() => store.TransitionAsync(routeA, principalA,
                ServicePrincipalStatus.Active, ServicePrincipalStatus.Retired, 2, token));
            var active = await store.TransitionAsync(routeA, principalA,
                ServicePrincipalStatus.Suspended, ServicePrincipalStatus.Active, 3, token);
            Assert.Equal(4L, active.Version);
            var retired = await store.TransitionAsync(routeA, principalA,
                ServicePrincipalStatus.Active, ServicePrincipalStatus.Retired, 4, token);
            Assert.Equal(5L, retired.Version);
            Assert.Equal(ServicePrincipalStatus.Retired, retired.Value.Status);
            await Assert.ThrowsAsync<InvalidOperationException>(() => store.TransitionAsync(routeA, principalA,
                ServicePrincipalStatus.Retired, ServicePrincipalStatus.Active, 5, token));
            foreach (var pair in new[] { (routeB, principalB), (routeOther, principalOther) })
            {
                var unchanged = await store.GetAsync(pair.Item1, pair.Item2, token);
                Assert.NotNull(unchanged);
                Assert.Equal(1L, unchanged.Version);
                Assert.Equal(ServicePrincipalStatus.Pending, unchanged.Value.Status);
            }
            output.WriteLine("PASS: concurrent compare-and-set, lifecycle, stale version and independent scopes");

            await using var native = await factory.OpenNativeAsync(routeA, token);
            await RejectAsync(native, principalA, """
                UPDATE identity_access.service_principals
                SET status = 2, row_version = row_version + 1
                WHERE identity_scope_id = @scope AND service_principal_id = @principal;
                """, "23514", token);
            await RejectAsync(native, principalA, """
                UPDATE identity_access.service_principals
                SET application_key = 'other-worker', row_version = row_version + 1
                WHERE identity_scope_id = @scope AND service_principal_id = @principal;
                """, "23514", token);
            await RejectAsync(native, principalA, """
                DELETE FROM identity_access.service_principals
                WHERE identity_scope_id = @scope AND service_principal_id = @principal;
                """, "55000", token);
            await RejectAsync(native, principalA, "TRUNCATE identity_access.service_principals;", "55000", token);
            var final = await store.GetAsync(routeA, principalA, token);
            Assert.NotNull(final);
            Assert.Equal(5L, final.Version);
            Assert.Equal(ServicePrincipalStatus.Retired, final.Value.Status);
            output.WriteLine("PASS: PostgreSQL terminal-state, immutable application and retention guards");

            Assert.Equal(5L, await LedgerCountAsync(native, null, principalA, Application, token));
            Assert.Equal(1L, await LedgerCountAsync(native, null, principalB, Application, token));
            Assert.Equal(1L, await LedgerCountAsync(native, null, principalOther, OtherApplication, token));

            var rollbackReference = new ServicePrincipalReference(scopeA, Guid.NewGuid());
            await using (var transaction = await native.BeginTransactionAsync(token))
            {
                await using var insert = new NpgsqlCommand("""
                    INSERT INTO identity_access.service_principals
                        (identity_scope_id, service_principal_id, application_key, display_name)
                    VALUES (@scope, @principal, @application, 'Rollback fixture');
                    """, native, transaction);
                Bind(insert, rollbackReference);
                insert.Parameters.AddWithValue("application", Application.Value);
                await insert.ExecuteNonQueryAsync(token);
                Assert.Equal(1L, await LedgerCountAsync(native, transaction, rollbackReference, Application, token));
                await transaction.RollbackAsync(token);
            }
            Assert.Null(await store.GetAsync(routeA, rollbackReference, token));
            Assert.Equal(0L, await LedgerCountAsync(native, null, rollbackReference, Application, token));
            await using var auditTotal = new NpgsqlCommand("""
                SELECT count(*) FROM identity_access.security_mutation_events
                WHERE table_name = 'service_principals';
                """, native);
            Assert.Equal(7L, (long)(await auditTotal.ExecuteScalarAsync(token)
                ?? throw new InvalidOperationException("Missing audit total.")));
            output.WriteLine("PASS: exact audit keys, co-committed mutations and transaction rollback");
            output.WriteLine("SI-02b NATIVE SCENARIO PASSED; database retained for inspection: " + database);
        }

        private static NpgsqlConnectionStringBuilder MaintenanceSettings()
        {
            if (Environment.GetEnvironmentVariable("IDENTITY_SERVICE_QUALIFICATION") != "1")
                throw new InvalidOperationException("Native service identity qualification requires explicit opt-in.");
            var user = Environment.GetEnvironmentVariable("IDENTITY_SERVICE_QUALIFICATION_PG_USER");
            if (string.IsNullOrWhiteSpace(user))
                throw new InvalidOperationException("A local PostgreSQL qualification user is required.");
            if (!int.TryParse(Environment.GetEnvironmentVariable("IDENTITY_SERVICE_QUALIFICATION_PG_PORT"), out var port)
                || port is < 1 or > 65535)
                throw new InvalidOperationException("A valid local qualification port is required.");
            return new NpgsqlConnectionStringBuilder
            {
                Host = "127.0.0.1",
                Port = port,
                Database = "postgres",
                Username = user,
                Password = Environment.GetEnvironmentVariable("IDENTITY_SERVICE_QUALIFICATION_PG_PASSWORD") ?? string.Empty,
                Pooling = false,
                Enlist = false,
                Timeout = 5,
                CommandTimeout = 60,
                PersistSecurityInfo = false
            };
        }

        private static async Task RejectAsync(NpgsqlConnection connection, ServicePrincipalReference reference,
            string sql, string expectedState, CancellationToken token)
        {
            await using var command = new NpgsqlCommand(sql, connection);
            if (sql.Contains("@scope", StringComparison.Ordinal))
                Bind(command, reference);
            var error = await Assert.ThrowsAsync<PostgresException>(() => command.ExecuteNonQueryAsync(token));
            Assert.Equal(expectedState, error.SqlState);
        }

        private static async Task<long> LedgerCountAsync(NpgsqlConnection connection, NpgsqlTransaction? transaction,
            ServicePrincipalReference reference, ApplicationKey application, CancellationToken token)
        {
            await using var command = new NpgsqlCommand("""
                SELECT count(*)
                FROM identity_access.security_mutation_events
                WHERE table_name = 'service_principals'
                  AND identity_scope_id = @scope
                  AND application_key = @application
                  AND record_key = jsonb_build_object(
                      'identity_scope_id', @scope, 'application_key', @application, 'service_principal_id', @principal);
                """, connection, transaction);
            Bind(command, reference);
            command.Parameters.AddWithValue("application", application.Value);
            return (long)(await command.ExecuteScalarAsync(token)
                ?? throw new InvalidOperationException("Missing ledger count."));
        }

        private static void Bind(NpgsqlCommand command, ServicePrincipalReference reference)
        {
            command.Parameters.AddWithValue("scope", reference.IdentityScopeId);
            command.Parameters.AddWithValue("principal", reference.ServicePrincipalId);
        }

        private static string RepositoryRoot()
        {
            for (DirectoryInfo? current = new DirectoryInfo(AppContext.BaseDirectory); current is not null; current = current.Parent)
                if (File.Exists(Path.Combine(current.FullName, "IdentityAccess.sln")))
                    return current.FullName;
            throw new InvalidOperationException("Repository root could not be located.");
        }

        private static ResolvedDatabaseRoute Route(Guid scope, ApplicationKey application) => new(
            new DatabaseRouteRequest(application, scope),
            Destination,
            new ConnectionSecretReference("env:IDENTITY_SERVICE_QUALIFICATION_TEST_ONLY"),
            1, 1);

        private sealed class QualificationConnectionFactory(string connectionString, string database)
            : IIdentityDatabaseConnectionFactory
        {
            public async ValueTask<DbConnection> OpenAsync(ResolvedDatabaseRoute route, CancellationToken cancellationToken) =>
                await OpenNativeAsync(route, cancellationToken);

            public async Task<NpgsqlConnection> OpenNativeAsync(ResolvedDatabaseRoute route, CancellationToken token)
            {
                if (route.DestinationKey != Destination || !database.StartsWith(DatabasePrefix, StringComparison.Ordinal))
                    throw new InvalidOperationException("Qualification route is invalid.");
                var connection = new NpgsqlConnection(connectionString);
                try
                {
                    await connection.OpenAsync(token);
                    await using var verify = new NpgsqlCommand("SELECT current_database();", connection);
                    if (!string.Equals((string?)await verify.ExecuteScalarAsync(token), database, StringComparison.Ordinal))
                        throw new InvalidOperationException("Qualification database mismatch.");
                    return connection;
                }
                catch
                {
                    await connection.DisposeAsync();
                    throw;
                }
            }
        }
    }
}
#endif
