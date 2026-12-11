using IdentityAccess.Application.Routing;
using IdentityAccess.Infrastructure.PostgreSql;
using IdentityAccess.Infrastructure.PostgreSql.Secrets;
using Microsoft.Extensions.Configuration;

namespace IdentityAccess.Tests.PostgreSql
{
    public sealed class ConfigurationConnectionSecretResolverTests
    {
        [Fact]
        public async Task Config_reference_resolves_from_frozen_snapshot()
        {
            const string value = "Host=127.0.0.1;Database=test;Username=test;Password=fixture";
            var configuration = new ConfigurationBuilder().AddInMemoryCollection(
                new Dictionary<string, string?> { ["ConnectionStrings:Primary"] = value }).Build();
            var resolver = new ConfigurationConnectionSecretResolver(configuration.GetSection("ConnectionStrings"));
            configuration["ConnectionStrings:Primary"] = "changed";
            var reference = new ConnectionSecretReference("config:Primary");

            Assert.Equal(value, await resolver.ResolveAsync(reference, TestContext.Current.CancellationToken));
            Assert.DoesNotContain("fixture", reference.ToString());
        }

        [Fact]
        public async Task Missing_config_reference_fails_without_fallback()
        {
            var configuration = new ConfigurationBuilder().AddInMemoryCollection(
                new Dictionary<string, string?> { ["ConnectionStrings:Primary"] = "fixture" }).Build();
            var resolver = new ConfigurationConnectionSecretResolver(configuration.GetSection("ConnectionStrings"));
            var error = await Assert.ThrowsAsync<PostgreSqlStorageException>(async () =>
                await resolver.ResolveAsync(new ConnectionSecretReference("config:Unknown"), TestContext.Current.CancellationToken));

            Assert.Equal(PostgreSqlStorageFailure.SecretNotFound, error.Failure);
            Assert.DoesNotContain("Unknown", error.Message);
        }

        [Fact]
        public async Task Config_mode_rejects_environment_reference()
        {
            var configuration = new ConfigurationBuilder().AddInMemoryCollection(
                new Dictionary<string, string?> { ["ConnectionStrings:Primary"] = "fixture" }).Build();
            var resolver = new ConfigurationConnectionSecretResolver(configuration.GetSection("ConnectionStrings"));
            var error = await Assert.ThrowsAsync<PostgreSqlStorageException>(async () =>
                await resolver.ResolveAsync(new ConnectionSecretReference("env:Primary"), TestContext.Current.CancellationToken));

            Assert.Equal(PostgreSqlStorageFailure.UnsupportedSecretScheme, error.Failure);
        }

        [Fact]
        public void Non_scalar_secret_configuration_is_rejected()
        {
            var configuration = new ConfigurationBuilder().AddInMemoryCollection(
                new Dictionary<string, string?> { ["ConnectionStrings:Primary:Nested"] = "fixture" }).Build();
            var error = Assert.Throws<PostgreSqlStorageException>(() =>
                new ConfigurationConnectionSecretResolver(configuration.GetSection("ConnectionStrings")));
            Assert.Equal(PostgreSqlStorageFailure.InvalidConfiguration, error.Failure);
        }
    }
}
