using IdentityAccess.Application.Authentication;
using IdentityAccess.Application.Routing;
using IdentityAccess.Domain;
using IdentityAccess.Infrastructure.PostgreSql;
using IdentityAccess.Infrastructure.PostgreSql.Directory;

namespace IdentityAccess.Tests.PostgreSql
{
    public sealed class ServiceAssertionReplayContractTests
    {
        private static readonly Guid Scope = Guid.Parse("11111111-2222-4333-8444-555555555555");
        private static readonly ApplicationKey Application = new("replay-worker");
        private static readonly ServiceClientPlacement Placement = new(Guid.NewGuid(),
            new ServicePrincipalReference(Scope, Guid.NewGuid()), Application);
        private static readonly DateTimeOffset Start = new(2026, 12, 10, 12, 0, 0, TimeSpan.Zero);

        [Theory]
        [InlineData("scope")]
        [InlineData("application")]
        public async Task Foreign_route_is_rejected_before_connection(string variant)
        {
            var route = Route(variant == "scope" ? Guid.NewGuid() : Scope,
                variant == "application" ? new ApplicationKey("other-worker") : Application);
            var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                Store().TryConsumeAsync(route, Reservation(), TestContext.Current.CancellationToken));
            Assert.DoesNotContain("Connection must not be opened", error.Message, StringComparison.Ordinal);
        }

        [Theory]
        [InlineData("principal-version")]
        [InlineData("client-version")]
        [InlineData("key-version")]
        public async Task Nonpositive_directory_versions_are_rejected(string variant)
        {
            var input = Reservation();
            input = variant switch
            {
                "principal-version" => input with { PrincipalVersion = 0 },
                "client-version" => input with { ClientVersion = -1 },
                _ => input with { KeyVersion = 0 }
            };
            await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
                Store().TryConsumeAsync(Route(), input, TestContext.Current.CancellationToken));
        }

        [Theory]
        [InlineData("empty-key")]
        [InlineData("empty-assertion")]
        [InlineData("bad-fingerprint")]
        [InlineData("uppercase-fingerprint")]
        [InlineData("empty-interval")]
        [InlineData("long-interval")]
        [InlineData("fractional-time")]
        [InlineData("non-utc")]
        [InlineData("nbf-before-iat")]
        [InlineData("nbf-at-expiry")]
        [InlineData("fractional-nbf")]
        [InlineData("non-utc-nbf")]
        public async Task Invalid_reservation_shape_is_rejected(string variant)
        {
            var input = Reservation();
            input = variant switch
            {
                "empty-key" => input with { KeyId = Guid.Empty },
                "empty-assertion" => input with { AssertionId = Guid.Empty },
                "bad-fingerprint" => input with { PublicKeySha256 = "bad" },
                "uppercase-fingerprint" => input with { PublicKeySha256 = new string('A', 64) },
                "empty-interval" => input with { ExpiresAt = Start },
                "long-interval" => input with { ExpiresAt = Start.AddSeconds(121) },
                "fractional-time" => input with { IssuedAt = Start.AddTicks(1) },
                "nbf-before-iat" => input with { NotBefore = Start.AddSeconds(-1) },
                "nbf-at-expiry" => input with { NotBefore = Start.AddSeconds(60) },
                "fractional-nbf" => input with { NotBefore = Start.AddTicks(1) },
                "non-utc-nbf" => input with { NotBefore = Start.ToOffset(TimeSpan.FromHours(1)) },
                _ => input with { IssuedAt = Start.ToOffset(TimeSpan.FromHours(1)) }
            };
            await Assert.ThrowsAsync<ArgumentException>(() =>
                Store().TryConsumeAsync(Route(), input, TestContext.Current.CancellationToken));
        }

        [Fact]
        public async Task Cancellation_precedes_database_access()
        {
            using var cancellation = new CancellationTokenSource();
            cancellation.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                Store().TryConsumeAsync(Route(), Reservation(), cancellation.Token));
        }

        [Fact]
        public void Staged_schema_retains_client_wide_receipts_without_credentials()
        {
            Assert.Equal(Enumerable.Range(1, 35).ToArray(),
                PostgreSqlSchemaMigrator.LoadMigrations().Select(m => m.Version).ToArray());
            Assert.Equal(30, PostgreSqlSchemaMigrator.LoadStagedServiceClientMigration().Version);
            var migration = PostgreSqlSchemaMigrator.LoadStagedServiceReplayMigration();
            Assert.Equal(31, migration.Version);
            Assert.Equal("0031_service_assertion_replay.sql", migration.Name);
            Assert.Equal(MigrationChecksum.Compute(migration.Sql), migration.Checksum);
            var sql = migration.Sql;
            Assert.Contains("PRIMARY KEY (client_registration_id, assertion_id)", sql, StringComparison.Ordinal);
            Assert.Contains("FOREIGN KEY (client_registration_id, key_id)", sql, StringComparison.Ordinal);
            Assert.Contains("trg_service_assertion_receipt_immutable", sql, StringComparison.Ordinal);
            Assert.Contains("trg_service_assertion_receipt_no_truncate", sql, StringComparison.Ordinal);
            Assert.DoesNotContain("public_key_der", sql, StringComparison.Ordinal);
            Assert.DoesNotContain("identity_access.users", sql, StringComparison.Ordinal);
            Assert.DoesNotContain("identity_access.user_sessions", sql, StringComparison.Ordinal);
        }

        private static PostgreSqlServiceAssertionReplayStore Store() => new(new MustNotOpenConnectionFactory());

        private static ServiceAssertionReplayReservation Reservation() =>
            new(Placement, Guid.NewGuid(), new string('a', 64), Guid.NewGuid(), Start, Start.AddSeconds(60),
                2, 2, 2);

        private static ResolvedDatabaseRoute Route(Guid? scope = null, ApplicationKey? application = null) =>
            new(new DatabaseRouteRequest(application ?? Application, scope ?? Scope), "identity-default",
                new ConnectionSecretReference("env:IDENTITY_ACCESS_POSTGRES_DEFAULT"), 1, 1);
    }
}
