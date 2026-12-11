#if SERVICE_IDENTITY_NATIVE_QUALIFICATION
using IdentityAccess.Application.Routing;
using IdentityAccess.Domain;
using IdentityAccess.Infrastructure.PostgreSql;
using IdentityAccess.Infrastructure.PostgreSql.Directory;
using Npgsql;

namespace IdentityAccess.Tests.PostgreSql
{
    /// <summary>Qualifies the explicit staged migration on a newly created scratch database.</summary>
    internal static class ServicePrincipalMigrationNativeScenario
    {
        public static async Task RunAsync(ServicePrincipalQualificationConnectionFactory factory,
            ResolvedDatabaseRoute route, CancellationToken token)
        {
            var migrator = new PostgreSqlSchemaMigrator(factory);
            var before = await ReadMetadataAsync(factory, route, token);
            Assert.Equal(Enumerable.Range(1, 28).ToArray(), before.Select(row => row.Version).ToArray());

            await using (var connection = await factory.OpenNativeAsync(route, token))
            {
                await using var missing = new NpgsqlCommand(
                    "SELECT to_regclass('identity_access.service_principals') IS NULL;", connection);
                Assert.True((bool)(await missing.ExecuteScalarAsync(token)
                    ?? throw new InvalidOperationException("Missing schema presence result.")));
            }

            // A human directory record already exists before the new schema is added.
            var users = new PostgreSqlUserDirectoryStore(factory);
            var human = new SubjectReference(route.Request.IdentityScopeId, Guid.NewGuid());
            var original = await users.CreateAsync(route, new User(human, "Migration fixture human"), token);

            var staged = PostgreSqlSchemaMigrator.LoadStagedServiceIdentityMigration();
            await migrator.MigrateWithStagedServiceIdentityAsync(route, token);
            var after = await ReadMetadataAsync(factory, route, token);
            Assert.Equal(29, after.Count);
            Assert.Equal(before.ToArray(), after.Take(before.Count).ToArray());
            Assert.Equal(staged.Version, after[28].Version);
            Assert.Equal(staged.Name, after[28].Name);
            Assert.Equal(staged.Checksum, after[28].Checksum);

            await migrator.MigrateWithStagedServiceIdentityAsync(route, token);
            Assert.Equal(after.ToArray(), (await ReadMetadataAsync(factory, route, token)).ToArray());

            // The historical baseline retains fail-closed behavior for a newer schema.
            // This exercises the same version-set check, not a separately compiled old executable.
            var rejected = await Assert.ThrowsAsync<PostgreSqlStorageException>(() => migrator.MigrateBaselineForQualificationAsync(route, token));
            Assert.Equal(PostgreSqlStorageFailure.MigrationIntegrityViolation, rejected.Failure);
            Assert.Equal(after.ToArray(), (await ReadMetadataAsync(factory, route, token)).ToArray());

            var retained = await users.GetAsync(route, human, token);
            Assert.NotNull(retained);
            Assert.Equal(original.Version, retained.Version);
            Assert.Equal(original.Value.Subject, retained.Value.Subject);
            Assert.Equal(original.Value.DisplayName, retained.Value.DisplayName);
            Assert.Equal(original.Value.Status, retained.Value.Status);

            await using var verified = await factory.OpenNativeAsync(route, token);
            await using var empty = new NpgsqlCommand(
                "SELECT count(*) FROM identity_access.service_principals;", verified);
            Assert.Equal(0L, (long)(await empty.ExecuteScalarAsync(token)
                ?? throw new InvalidOperationException("Missing service registration count.")));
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
