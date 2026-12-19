#if SERVICE_IDENTITY_NATIVE_QUALIFICATION || SERVICE_OPERATION_MANDATE_NATIVE_QUALIFICATION || SCOPED_GROUP_MEMBERSHIP_NATIVE_QUALIFICATION
using System.Data.Common;
using IdentityAccess.Application.Routing;
using IdentityAccess.Application.Storage;
using Npgsql;

namespace IdentityAccess.Tests.PostgreSql
{
    internal sealed class ServicePrincipalQualificationConnectionFactory(string connectionString, string database)
        : IIdentityDatabaseConnectionFactory
    {
        internal const string Destination = "service-identity-qualification";
        internal const string DatabasePrefix = "identity_service_qual_";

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
#endif
