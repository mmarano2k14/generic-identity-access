using IdentityAccess.Application.Routing;
using IdentityAccess.Application.Storage;
using Microsoft.Extensions.Configuration;

namespace IdentityAccess.Infrastructure.PostgreSql.Secrets
{
    /// <summary>Resolves only config: references against an immutable trusted configuration snapshot.</summary>
    internal sealed class ConfigurationConnectionSecretResolver : IConnectionSecretResolver
    {
        private readonly Dictionary<string, string> secrets = new(StringComparer.Ordinal);

        internal ConfigurationConnectionSecretResolver(IConfigurationSection section)
        {
            ArgumentNullException.ThrowIfNull(section);
            if (section.Value is not null)
                throw new PostgreSqlStorageException(PostgreSqlStorageFailure.InvalidConfiguration);

            foreach (var child in section.GetChildren())
            {
                if (child.GetChildren().Any() || string.IsNullOrWhiteSpace(child.Value))
                    throw new PostgreSqlStorageException(PostgreSqlStorageFailure.InvalidConfiguration);
                try { _ = new ConnectionSecretReference("config:" + child.Key); }
                catch (ArgumentException)
                {
                    throw new PostgreSqlStorageException(PostgreSqlStorageFailure.InvalidConfiguration);
                }

                if (!secrets.TryAdd(child.Key, child.Value!))
                    throw new PostgreSqlStorageException(PostgreSqlStorageFailure.InvalidConfiguration);
            }
        }

        public ValueTask<string> ResolveAsync(ConnectionSecretReference reference,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ArgumentNullException.ThrowIfNull(reference);

            if (!reference.Value.StartsWith("config:", StringComparison.Ordinal))
                throw new PostgreSqlStorageException(PostgreSqlStorageFailure.UnsupportedSecretScheme);

            if (!secrets.TryGetValue(reference.Value["config:".Length..], out var secret))
                throw new PostgreSqlStorageException(PostgreSqlStorageFailure.SecretNotFound);

            return ValueTask.FromResult(secret);
        }
    }
}
