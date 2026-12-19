#if SERVICE_IDENTITY_NATIVE_QUALIFICATION && SERVICE_OPERATION_MANDATE_NATIVE_QUALIFICATION
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using IdentityAccess.Application.Routing;
using IdentityAccess.Infrastructure.PostgreSql;
using Npgsql;

namespace IdentityAccess.Tests.PostgreSql
{
    internal sealed record MandateHttpsFixture(string Directory, string Core, string Abstractions,
        string Schema, string Container, int Port)
    {
        internal static async Task<MandateHttpsFixture> LoadAsync(CancellationToken token)
        {
            var path = Path.Combine(AppContext.BaseDirectory, "mandate-https-fixture.json");
            var fixture = JsonSerializer.Deserialize<MandateHttpsFixture>(await File.ReadAllTextAsync(path, token))
                ?? throw new InvalidOperationException("Missing isolated fixture.");
            if (fixture.Container.Length != 64 || !fixture.Container.All(Uri.IsHexDigit) ||
                fixture.Port is < 1024 or > 65535 or 5432) throw new InvalidOperationException("Invalid isolated fixture.");
            return fixture;
        }

        internal async Task<PostgreSqlConnectionFactory> CreateStoreAsync(ResolvedDatabaseRoute route, CancellationToken token, bool measure = false)
        {
            var database = ServicePrincipalQualificationConnectionFactory.DatabasePrefix + Guid.NewGuid().ToString("N");
            var password = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
            var start = new ProcessStartInfo("docker")
            {
                UseShellExecute = false, RedirectStandardInput = true, StandardInputEncoding = new UTF8Encoding(false)
            };
            foreach (var arg in new[] { "exec", "-i", Container, "sh", "-ec", """
                umask 077
                mkdir /tmp/mandate-bootstrap
                cat > /tmp/mandate-bootstrap/password
                initdb -D /tmp/mandate-bootstrap/data -U postgres --locale=C -E UTF8 --auth-host=scram-sha-256 --auth-local=trust --pwfile=/tmp/mandate-bootstrap/password >/dev/null
                rm /tmp/mandate-bootstrap/password
                printf 'host all all 0.0.0.0/0 scram-sha-256\n' >> /tmp/mandate-bootstrap/data/pg_hba.conf
                if [ "$2" = measure ]; then
                    echo "shared_preload_libraries = 'pg_stat_statements'" >> /tmp/mandate-bootstrap/data/postgresql.conf
                fi
                pg_ctl -D /tmp/mandate-bootstrap/data -l /tmp/mandate-bootstrap/server.log -o "-h '*' -k /tmp" -w start
                createdb -h /tmp -U postgres "$1"
                """, "fixture", database, measure ? "measure" : "normal" }) start.ArgumentList.Add(arg);
            using var bootstrap = Process.Start(start) ?? throw new InvalidOperationException("Docker exec unavailable.");
            await bootstrap.StandardInput.WriteAsync((password + "\n").AsMemory(), token);
            bootstrap.StandardInput.Close();
            await bootstrap.WaitForExitAsync(token);
            if (bootstrap.ExitCode != 0) throw new InvalidOperationException("Disposable cluster initialization failed.");
            var settings = new NpgsqlConnectionStringBuilder
            {
                Host = "127.0.0.1", Port = Port, Username = "postgres", Password = password,
                Database = database, Pooling = false, SslMode = SslMode.Disable, Timeout = 10
            };
            await using var db = new NpgsqlConnection(settings.ConnectionString);
            await db.OpenAsync(token);
            await using var check = new NpgsqlCommand("""
                SELECT current_database()=@database AND current_user='postgres' AND inet_server_port()=5432
                  AND current_setting('server_version_num')::integer / 10000 = 17
                  AND to_regnamespace('identity_access') IS NULL
                """, db);
            check.Parameters.AddWithValue("database", database);
            if (await check.ExecuteScalarAsync(token) is not true)
                throw new InvalidOperationException("Unexpected database. No migration attempted.");
            if (measure)
            {
                await using var extension = new NpgsqlCommand("CREATE EXTENSION pg_stat_statements", db);
                await extension.ExecuteNonQueryAsync(token);
            }
            var secret = new ServiceOperationMandateRegistryNativeTests.MandateScratchSecretResolver(
                settings.ConnectionString, database, route.ConnectionSecretReference);
            var factory = new PostgreSqlConnectionFactory(secret, new PostgreSqlStorageOptions());
            try
            {
                await new PostgreSqlSchemaMigrator(factory).MigrateAsync(route, token);
                var readiness = new PostgreSqlServiceIdentitySchemaReadinessProbe(factory);
                await readiness.VerifyAsync(route, token);
                await using var tx = await db.BeginTransactionAsync(token);
                foreach (var file in new[] { "0040_tenant_mandate_governance.sql", "0041_service_mandate_audit.sql" })
                {
                    var sql = await File.ReadAllTextAsync(Path.Combine(Schema, file), token);
                    await using var command = new NpgsqlCommand(sql, db, tx);
                    await command.ExecuteNonQueryAsync(token);
                }
                await tx.CommitAsync(token);
                await readiness.VerifyAsync(route, token);
                return factory;
            }
            catch
            {
                await factory.DisposeAsync();
                throw;
            }
        }
    }
}
#endif
