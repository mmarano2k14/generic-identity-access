using IdentityAccess.Application.Authentication;
using IdentityAccess.Application.Routing;
using IdentityAccess.Domain;
using IdentityAccess.Infrastructure.PostgreSql;
using IdentityAccess.Infrastructure.PostgreSql.Directory;

namespace IdentityAccess.Tests.PostgreSql
{
    public sealed class ServiceAccessTokenStoreContractTests
    {
        private static readonly ServiceClientPlacement Placement = new(Guid.NewGuid(),
            new ServicePrincipalReference(Guid.NewGuid(), Guid.NewGuid()), new ApplicationKey("token-worker"));
        private static readonly DateTimeOffset Start = new(2026, 12, 10, 12, 0, 0, TimeSpan.Zero);
        private static readonly ServiceAccessTokenProfile Profile = new(new OidcOptions
            { Issuer = "https://identity.example.test" });
        private static readonly string Digest = new('a', 64);

        [Theory]
        [InlineData("scope")]
        [InlineData("application")]
        public async Task Foreign_route_is_refused_before_storage(string variant)
        {
            var route = Route(variant == "scope" ? Guid.NewGuid() : Placement.Principal.IdentityScopeId,
                variant == "application" ? new ApplicationKey("other-worker") : Placement.Application);
            var store = Store();
            var token = TestContext.Current.CancellationToken;
            var registration = Registration();

            foreach (var call in new Func<Task>[]
            {
                () => store.TryIssueAsync(route, Profile, registration, Digest, token),
                () => store.FindCurrentAsync(route, Profile, Placement, Digest, token),
                () => store.TryRevokeAsync(route, Placement, registration.TokenId, token)
            })
            {
                var failure = await Assert.ThrowsAsync<InvalidOperationException>(call);
                Assert.DoesNotContain("Connection must not be opened", failure.Message, StringComparison.Ordinal);
            }
        }

        [Theory]
        [InlineData("digest")]
        [InlineData("public-key-pin")]
        [InlineData("inventory-pin")]
        [InlineData("token-id")]
        [InlineData("assertion-id")]
        [InlineData("key-id")]
        [InlineData("issuer")]
        [InlineData("audience")]
        [InlineData("lifetime")]
        [InlineData("zero-duration")]
        [InlineData("fractional-time")]
        [InlineData("non-utc")]
        public async Task Invalid_registration_is_refused_before_storage(string variant)
        {
            var value = Registration();
            value = variant switch
            {
                "public-key-pin" => value with { PublicKeySha256 = new string('A', 64) },
                "inventory-pin" => value with { InventorySha256 = "invalid" },
                "token-id" => value with { TokenId = Guid.Empty },
                "assertion-id" => value with { AssertionId = Guid.Empty },
                "key-id" => value with { KeyId = Guid.Empty },
                "issuer" => value with { Issuer = "https://other.example.test" },
                "audience" => value with { Audience = "identity-access-api" },
                "lifetime" => value with { ExpiresAt = Start.AddSeconds(301) },
                "zero-duration" => value with { ExpiresAt = Start },
                "fractional-time" => value with { IssuedAt = Start.AddTicks(1) },
                "non-utc" => value with { IssuedAt = Start.ToOffset(TimeSpan.FromHours(1)) },
                _ => value
            };

            await Assert.ThrowsAnyAsync<ArgumentException>(() => Store().TryIssueAsync(Route(), Profile,
                value, variant == "digest" ? "invalid" : Digest, TestContext.Current.CancellationToken));
        }

        [Theory]
        [InlineData("principal")]
        [InlineData("client")]
        [InlineData("key")]
        [InlineData("inventory")]
        public async Task Nonpositive_versions_are_refused_before_storage(string variant)
        {
            var value = Registration();
            value = variant switch
            {
                "principal" => value with { PrincipalVersion = 0 },
                "client" => value with { ClientVersion = 0 },
                "key" => value with { KeyVersion = -1 },
                _ => value with { InventoryRevision = 0 }
            };
            await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => Store().TryIssueAsync(
                Route(), Profile, value, Digest, TestContext.Current.CancellationToken));
        }

        [Fact]
        public async Task Lookup_and_revocation_validate_input_before_storage()
        {
            var token = TestContext.Current.CancellationToken;
            await Assert.ThrowsAsync<ArgumentException>(() => Store().FindCurrentAsync(
                Route(), Profile, Placement, "invalid", token));
            await Assert.ThrowsAsync<ArgumentException>(() => Store().TryRevokeAsync(
                Route(), Placement, Guid.Empty, token));
        }

        [Fact]
        public async Task Cancellation_does_not_open_storage()
        {
            using var cancelled = new CancellationTokenSource();
            cancelled.Cancel();
            var store = Store();
            var registration = Registration();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => store.TryIssueAsync(
                Route(), Profile, registration, Digest, cancelled.Token));
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => store.FindCurrentAsync(
                Route(), Profile, Placement, Digest, cancelled.Token));
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => store.TryRevokeAsync(
                Route(), Placement, registration.TokenId, cancelled.Token));
        }

        [Fact]
        public void Staged_schema_retains_digest_and_exact_consumed_receipt()
        {
            Assert.Equal(Enumerable.Range(1, 35).ToArray(),
                PostgreSqlSchemaMigrator.LoadMigrations().Select(m => m.Version).ToArray());
            Assert.Equal(31, PostgreSqlSchemaMigrator.LoadStagedServiceReplayMigration().Version);
            var migration = PostgreSqlSchemaMigrator.LoadStagedServiceTokenMigration();
            Assert.Equal(32, migration.Version);
            Assert.Equal("0032_service_access_tokens.sql", migration.Name);
            Assert.Equal(MigrationChecksum.Compute(migration.Sql), migration.Checksum);
            Assert.Contains("UNIQUE (client_registration_id, assertion_id)", migration.Sql, StringComparison.Ordinal);
            Assert.Contains("token_sha256 varchar(64) NOT NULL UNIQUE", migration.Sql, StringComparison.Ordinal);
            Assert.Contains("fk_service_token_exact_receipt", migration.Sql, StringComparison.Ordinal);
            Assert.Contains("trg_service_access_token_no_truncate", migration.Sql, StringComparison.Ordinal);
            Assert.DoesNotContain("public_key_der", migration.Sql, StringComparison.Ordinal);
            Assert.DoesNotContain("identity_access.user_sessions", migration.Sql, StringComparison.Ordinal);
        }

        private static PostgreSqlServiceAccessTokenStore Store() => new(new MustNotOpenConnectionFactory());
        private static ResolvedDatabaseRoute Route(Guid? scope = null, ApplicationKey? application = null) => new(
            new DatabaseRouteRequest(application ?? Placement.Application,
                scope ?? Placement.Principal.IdentityScopeId), "identity-default",
            new ConnectionSecretReference("env:IDENTITY_ACCESS_POSTGRES_DEFAULT"), 1, 1);

        private static ServiceAccessTokenRegistration Registration() => new(Guid.NewGuid(), Profile.Issuer,
            Profile.Audience, Placement, Guid.NewGuid(), Guid.NewGuid(), new string('b', 64), 1,
            new string('c', 64), 2, 2, 2, Start, Start.AddSeconds(300));
    }
}
