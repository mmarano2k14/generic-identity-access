using System.Text.Json;

namespace IdentityAccess.Tests.PostgreSql
{
    public sealed class LocalMandateQualificationSettingsTests
    {
        private static string Json(string connection) => JsonSerializer.Serialize(new
        {
            ConnectionStrings = new { IdentityAccessDefault = connection }
        });

        [Theory]
        [InlineData("localhost")]
        [InlineData("127.0.0.1")]
        [InlineData("::1")]
        public void Preserves_configured_local_credentials_and_selects_maintenance_database(string host)
        {
            var settings = LocalMandateQualificationSettings.Parse(Json(
                $"Host={host};Port=5544;Database=generic_identity_access_default;Username=fixture-user;Password=\"fixture;password=1\""));
            Assert.Equal(host, settings.Host);
            Assert.Equal(5544, settings.Port);
            Assert.Equal("fixture-user", settings.Username);
            Assert.Equal("fixture;password=1", settings.Password);
            Assert.Equal("postgres", settings.Database);
            Assert.False(settings.Pooling);
            Assert.False(settings.Enlist);
            Assert.False(settings.PersistSecurityInfo);
            Assert.False(settings.IncludeErrorDetail);
        }

        [Theory]
        [InlineData("Host=example.test;Database=generic_identity_access_default;Username=fixture;Password=fixture")]
        [InlineData("Host=localhost,example.test;Database=generic_identity_access_default;Username=fixture;Password=fixture")]
        [InlineData("Host=localhost;Database=another_database;Username=fixture;Password=fixture")]
        [InlineData("Host=localhost;Database=generic_identity_access_default;Password=fixture")]
        [InlineData("Host=localhost;Database=generic_identity_access_default;Username=fixture")]
        [InlineData("REPLACE_LOCALLY")]
        public void Refuses_nonlocal_or_incomplete_configuration(string connection)
        {
            Assert.Throws<InvalidOperationException>(() => LocalMandateQualificationSettings.Parse(Json(connection)));
        }

        [Fact]
        public void Invalid_connection_is_reported_without_parser_secret()
        {
            const string secret = "synthetic-secret-do-not-echo";
            var error = Assert.Throws<InvalidOperationException>(() =>
                LocalMandateQualificationSettings.Parse(Json($"UnsupportedKeyword={secret}")));
            Assert.DoesNotContain(secret, error.ToString(), StringComparison.Ordinal);
            Assert.Null(error.InnerException);
        }

        [Fact]
        public void Missing_json_field_is_refused()
        {
            Assert.Throws<InvalidOperationException>(() => LocalMandateQualificationSettings.Parse("{}"));
        }
    }
}
