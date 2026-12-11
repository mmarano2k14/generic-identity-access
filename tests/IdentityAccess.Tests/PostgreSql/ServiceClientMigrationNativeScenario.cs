#if SERVICE_IDENTITY_NATIVE_QUALIFICATION
using IdentityAccess.Application.Routing;
using IdentityAccess.Infrastructure.PostgreSql;
using Npgsql;

namespace IdentityAccess.Tests.PostgreSql
{
    /// <summary>Qualifies the staged 0029 to 0030 upgrade on the generated scratch database.</summary>
    internal static class ServiceClientMigrationNativeScenario
    {
        public static async Task<string> RunAsync(ServicePrincipalQualificationConnectionFactory factory,
            ResolvedDatabaseRoute route, CancellationToken token)
        {
            var migrator = new PostgreSqlSchemaMigrator(factory);
            var before = await ReadMetadataAsync(factory, route, token);
            Assert.Equal(Enumerable.Range(1, 29).ToArray(), before.Select(row => row.Version).ToArray());
            Assert.Equal(PostgreSqlSchemaMigrator.LoadStagedServiceIdentityMigration().Checksum, before[28].Checksum);

            string principals;
            await using (var connection = await factory.OpenNativeAsync(route, token))
            {
                await using var missing = new NpgsqlCommand("""
                    SELECT to_regclass('identity_access.service_client_registrations') IS NULL
                       AND to_regclass('identity_access.service_client_keys') IS NULL;
                    """, connection);
                Assert.True((bool)(await missing.ExecuteScalarAsync(token)
                    ?? throw new InvalidOperationException("Missing schema presence result.")));
                principals = await ReadPrincipalsAsync(connection, token);
                Assert.NotEqual("[]", principals);
            }

            var staged = PostgreSqlSchemaMigrator.LoadStagedServiceClientMigration();
            await migrator.MigrateWithStagedServiceClientsAsync(route, token);
            var after = await ReadMetadataAsync(factory, route, token);
            Assert.Equal(30, after.Count);
            Assert.Equal(before.ToArray(), after.Take(before.Count).ToArray());
            Assert.Equal(staged.Version, after[29].Version);
            Assert.Equal(staged.Name, after[29].Name);
            Assert.Equal(staged.Checksum, after[29].Checksum);

            await migrator.MigrateWithStagedServiceClientsAsync(route, token);
            Assert.Equal(after.ToArray(), (await ReadMetadataAsync(factory, route, token)).ToArray());

            // Earlier version sets must reject the upgraded schema rather than ignoring 0030.
            var priorStaged = await Assert.ThrowsAsync<PostgreSqlStorageException>(() =>
                migrator.MigrateWithStagedServiceIdentityAsync(route, token));
            Assert.Equal(PostgreSqlStorageFailure.MigrationIntegrityViolation, priorStaged.Failure);
            var ordinary = await Assert.ThrowsAsync<PostgreSqlStorageException>(() =>
                migrator.MigrateBaselineForQualificationAsync(route, token));
            Assert.Equal(PostgreSqlStorageFailure.MigrationIntegrityViolation, ordinary.Failure);
            Assert.Equal(after.ToArray(), (await ReadMetadataAsync(factory, route, token)).ToArray());

            await using var verified = await factory.OpenNativeAsync(route, token);
            Assert.Equal(principals, await ReadPrincipalsAsync(verified, token));
            await using var empty = new NpgsqlCommand("""
                SELECT (SELECT count(*) FROM identity_access.service_client_registrations)
                     + (SELECT count(*) FROM identity_access.service_client_keys);
                """, verified);
            Assert.Equal(0L, (long)(await empty.ExecuteScalarAsync(token)
                ?? throw new InvalidOperationException("Missing client/key count.")));

            return staged.Checksum;
        }

        private static async Task<string> ReadPrincipalsAsync(NpgsqlConnection connection, CancellationToken token)
        {
            await using var command = new NpgsqlCommand("""
                SELECT COALESCE(jsonb_agg(to_jsonb(p) ORDER BY identity_scope_id, service_principal_id),
                    '[]'::jsonb)::text
                FROM identity_access.service_principals AS p;
                """, connection);
            return (string)(await command.ExecuteScalarAsync(token)
                ?? throw new InvalidOperationException("Missing principal snapshot."));
        }

        private static async Task<IReadOnlyList<(int Version, string Name, string Checksum, DateTime AppliedAt)>>
            ReadMetadataAsync(ServicePrincipalQualificationConnectionFactory factory, ResolvedDatabaseRoute route,
                CancellationToken token)
        {
            await using var connection = await factory.OpenNativeAsync(route, token);
            await using var command = new NpgsqlCommand("""
                SELECT version, name, checksum, applied_at
                FROM identity_access.schema_migrations
                ORDER BY version;
                """, connection);
            var rows = new List<(int Version, string Name, string Checksum, DateTime AppliedAt)>();
            await using var reader = await command.ExecuteReaderAsync(token);
            while (await reader.ReadAsync(token))
                rows.Add((reader.GetInt32(0), reader.GetString(1), reader.GetString(2).Trim(), reader.GetDateTime(3)));
            return rows;
        }
    }
}
#endif
