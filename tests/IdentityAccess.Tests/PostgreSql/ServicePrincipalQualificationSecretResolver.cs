#if SERVICE_IDENTITY_NATIVE_QUALIFICATION
using IdentityAccess.Application.Routing;
using IdentityAccess.Application.Storage;
using Npgsql;

namespace IdentityAccess.Tests.PostgreSql
{
    /// <summary>Test-only secret resolver restricted to the generated local scratch database.</summary>
    internal sealed class ServicePrincipalQualificationSecretResolver : IConnectionSecretResolver
    {
        private readonly string connectionString;
        private readonly ConnectionSecretReference expectedReference;

        public ServicePrincipalQualificationSecretResolver(string connectionString, string database,
            ConnectionSecretReference expectedReference)
        {
            var settings = new NpgsqlConnectionStringBuilder(connectionString);
            var prefix = ServicePrincipalQualificationConnectionFactory.DatabasePrefix;
            if (Environment.GetEnvironmentVariable("IDENTITY_SERVICE_QUALIFICATION") != "1" ||
                settings.Host != "127.0.0.1" || settings.Database != database ||
                !database.StartsWith(prefix, StringComparison.Ordinal) ||
                !Guid.TryParseExact(database[prefix.Length..], "N", out _))
                throw new InvalidOperationException("The qualification connection must target the generated local database.");

            this.connectionString = settings.ConnectionString;
            this.expectedReference = expectedReference;
        }

        public ValueTask<string> ResolveAsync(ConnectionSecretReference reference, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (reference != expectedReference)
                throw new InvalidOperationException("Unexpected qualification secret reference.");
            return ValueTask.FromResult(connectionString);
        }
    }
}
#endif
