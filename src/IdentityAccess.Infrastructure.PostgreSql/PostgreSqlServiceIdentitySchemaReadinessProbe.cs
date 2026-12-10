using IdentityAccess.Application.Routing;
using IdentityAccess.Application.Storage;
using Npgsql;

namespace IdentityAccess.Infrastructure.PostgreSql
{
    /// <summary>Read-only, exact migration-set verification for explicit host preparation.</summary>
    internal sealed class PostgreSqlServiceIdentitySchemaReadinessProbe(IIdentityDatabaseConnectionFactory connectionFactory)
        : IServiceIdentitySchemaReadinessProbe
    {
        public async Task VerifyAsync(ResolvedDatabaseRoute route, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(route);
            cancellationToken.ThrowIfCancellationRequested();
            var expected = PostgreSqlSchemaMigrator.LoadMigrations()
                .Append(PostgreSqlSchemaMigrator.LoadStagedServiceIdentityMigration())
                .Append(PostgreSqlSchemaMigrator.LoadStagedServiceClientMigration())
                .Append(PostgreSqlSchemaMigrator.LoadStagedServiceReplayMigration())
                .Append(PostgreSqlSchemaMigrator.LoadStagedServiceTokenMigration())
                .Append(PostgreSqlSchemaMigrator.LoadStagedServiceAssignmentMigration())
                .Append(PostgreSqlSchemaMigrator.LoadStagedServiceAuditMigration())
                .Append(PostgreSqlSchemaMigrator.LoadStagedServiceTokenRevocationAuditMigration())
                .OrderBy(m => m.Version).ToArray();

            try
            {
                await using var connection = (NpgsqlConnection)await connectionFactory.OpenAsync(route, cancellationToken)
                    .ConfigureAwait(false);
                await using var command = new NpgsqlCommand("""
                    SELECT version, name, checksum
                    FROM identity_access.schema_migrations ORDER BY version;
                    """, connection);
                await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
                foreach (var migration in expected)
                {
                    if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false) ||
                        reader.GetInt32(0) != migration.Version ||
                        reader.GetString(1) != migration.Name ||
                        reader.IsDBNull(2) || reader.GetString(2).Trim() != migration.Checksum)
                        throw IntegrityFailure();
                }
                if (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                    throw IntegrityFailure();
                cancellationToken.ThrowIfCancellationRequested();
            }
            catch (PostgresException error) when (error.SqlState is "42P01" or "42703" or "3F000")
            {
                throw IntegrityFailure();
            }
        }

        private static PostgreSqlStorageException IntegrityFailure() =>
            new(PostgreSqlStorageFailure.MigrationIntegrityViolation);
    }
}
