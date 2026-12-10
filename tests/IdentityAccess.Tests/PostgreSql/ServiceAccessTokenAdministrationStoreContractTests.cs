using IdentityAccess.Application.Authentication;
using IdentityAccess.Application.Routing;
using IdentityAccess.Application.Security;
using IdentityAccess.Domain;
using IdentityAccess.Infrastructure.PostgreSql;
using IdentityAccess.Infrastructure.PostgreSql.Directory;

namespace IdentityAccess.Tests.PostgreSql
{
    public sealed class ServiceAccessTokenAdministrationStoreContractTests
    {
        private static readonly ServiceClientPlacement Placement = new(Guid.NewGuid(),
            new ServicePrincipalReference(Guid.NewGuid(), Guid.NewGuid()), new ApplicationKey("token-admin-worker"));
        private static readonly Guid TokenId = Guid.NewGuid();
        private static readonly DateTimeOffset Start = new(2026, 12, 10, 12, 0, 0, TimeSpan.Zero);

        [Theory]
        [InlineData("route-scope")]
        [InlineData("route-application")]
        public async Task Foreign_route_precedes_connection(string variant)
        {
            var route = Route(variant == "route-scope" ? Guid.NewGuid() : Placement.Principal.IdentityScopeId,
                variant == "route-application" ? new ApplicationKey("other-worker") : Placement.Application);
            var store = Store();
            var token = TestContext.Current.CancellationToken;
            foreach (var call in new Func<Task>[]
            {
                () => store.GetAsync(route, Placement, TokenId, token),
                () => store.ListAsync(route, Placement, 0, 10, token),
                () => store.TryRevokeGovernedAsync(route, Placement, TokenId, Actor(), token)
            })
            {
                var error = await Assert.ThrowsAsync<InvalidOperationException>(call);
                Assert.DoesNotContain("Connection must not be opened", error.Message, StringComparison.Ordinal);
            }
        }

        [Theory]
        [InlineData("scope")]
        [InlineData("application")]
        public async Task Foreign_human_actor_precedes_connection(string variant)
        {
            var actor = Actor(variant == "scope" ? Guid.NewGuid() : Placement.Principal.IdentityScopeId,
                variant == "application" ? new ApplicationKey("other-worker") : Placement.Application);
            var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                Store().TryRevokeGovernedAsync(Route(), Placement, TokenId, actor, TestContext.Current.CancellationToken));
            Assert.DoesNotContain("Connection must not be opened", error.Message, StringComparison.Ordinal);
        }

        [Fact]
        public async Task Empty_token_identifier_is_refused_before_connection()
        {
            var token = TestContext.Current.CancellationToken;
            await Assert.ThrowsAsync<ArgumentException>(() => Store().GetAsync(Route(), Placement, Guid.Empty, token));
            await Assert.ThrowsAsync<ArgumentException>(() => Store().TryRevokeGovernedAsync(
                Route(), Placement, Guid.Empty, Actor(), token));
        }

        [Theory]
        [InlineData(-1, 10)]
        [InlineData(0, 0)]
        [InlineData(0, 201)]
        public async Task Listing_pagination_is_bounded(int offset, int limit)
        {
            await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => Store().ListAsync(
                Route(), Placement, offset, limit, TestContext.Current.CancellationToken));
        }

        [Fact]
        public async Task Cancellation_precedes_connection()
        {
            using var cancelled = new CancellationTokenSource();
            cancelled.Cancel();
            var store = Store();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => store.GetAsync(
                Route(), Placement, TokenId, cancelled.Token));
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => store.ListAsync(
                Route(), Placement, 0, 10, cancelled.Token));
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => store.TryRevokeGovernedAsync(
                Route(), Placement, TokenId, Actor(), cancelled.Token));
        }

        [Theory]
        [InlineData("token")]
        [InlineData("key")]
        [InlineData("duration")]
        [InlineData("long-duration")]
        [InlineData("non-utc")]
        [InlineData("fractional")]
        [InlineData("revoked-before-issue")]
        public void Invalid_lifecycle_metadata_is_refused(string variant)
        {
            var start = variant == "non-utc" ? Start.ToOffset(TimeSpan.FromHours(1)) :
                variant == "fractional" ? Start.AddTicks(1) : Start;
            var expires = variant == "duration" ? start : Start.AddSeconds(variant == "long-duration" ? 301 : 300);
            Assert.Throws<ArgumentException>(() => new ServiceAccessTokenAdministrationRecord(
                variant == "token" ? Guid.Empty : TokenId, Placement,
                variant == "key" ? Guid.Empty : Guid.NewGuid(), start, expires,
                variant == "revoked-before-issue" ? Start.AddSeconds(-1) : null));
        }

        [Theory]
        [InlineData("session")]
        [InlineData("client")]
        [InlineData("context")]
        [InlineData("correlation")]
        [InlineData("control")]
        public void Invalid_human_audit_metadata_is_refused(string variant)
        {
            Assert.Throws<ArgumentException>(() => new ServiceTokenRevocationActor(
                new SubjectReference(Placement.Principal.IdentityScopeId, Guid.NewGuid()),
                variant == "session" ? Guid.Empty : Guid.NewGuid(), Placement.Application,
                variant == "client" ? new string('a', 129) : "fixture-human",
                variant == "context" ? "" : "local-session",
                variant == "correlation" ? new string('a', 65) : variant == "control" ? "bad\nvalue" : "fixture"));
        }

        [Fact]
        public void Metadata_exposes_no_bearer_digest_or_assertion()
        {
            var record = new ServiceAccessTokenAdministrationRecord(TokenId, Placement, Guid.NewGuid(),
                Start, Start.AddMinutes(5), Start.AddMinutes(6));
            Assert.NotNull(record.RevokedAt);
            var properties = typeof(ServiceAccessTokenAdministrationRecord).GetProperties()
                .Select(property => property.Name).ToArray();
            Assert.Equal(new[] { "ExpiresAt", "IssuedAt", "KeyId", "Placement", "RevokedAt", "TokenId" },
                properties.OrderBy(name => name, StringComparer.Ordinal));
            Assert.DoesNotContain(TokenId.ToString(), record.ToString(), StringComparison.Ordinal);
        }

        [Fact]
        public void Audit_migration_is_additive_and_excludes_secret_material()
        {
            var migration = PostgreSqlSchemaMigrator.LoadStagedServiceTokenRevocationAuditMigration();
            Assert.Equal(35, migration.Version);
            Assert.Equal("0035_service_token_revocation_audit.sql", migration.Name);
            Assert.Equal(MigrationChecksum.Compute(migration.Sql), migration.Checksum);
            Assert.Contains("AFTER UPDATE ON identity_access.service_access_tokens", migration.Sql, StringComparison.Ordinal);
            Assert.Contains("OLD.revoked_at IS NULL AND NEW.revoked_at IS NOT NULL", migration.Sql, StringComparison.Ordinal);
            Assert.Contains("identity_access.capture_security_mutation", migration.Sql, StringComparison.Ordinal);
            Assert.DoesNotContain("token_sha256", migration.Sql, StringComparison.Ordinal);
            Assert.Equal(Enumerable.Range(1, 28).ToArray(),
                PostgreSqlSchemaMigrator.LoadMigrations().Select(m => m.Version).ToArray());
        }

        private static ServiceTokenRevocationActor Actor(Guid? scope = null, ApplicationKey? app = null) =>
            new(new SubjectReference(scope ?? Placement.Principal.IdentityScopeId, Guid.NewGuid()), Guid.NewGuid(),
                app ?? Placement.Application, "fixture-human", "local-session", "fixture");

        private static PostgreSqlServiceAccessTokenAdministrationStore Store() => new(new MustNotOpenConnectionFactory());

        private static ResolvedDatabaseRoute Route(Guid? scope = null, ApplicationKey? app = null) =>
            new(new DatabaseRouteRequest(app ?? Placement.Application, scope ?? Placement.Principal.IdentityScopeId),
                "identity-default", new ConnectionSecretReference("env:IDENTITY_ACCESS_POSTGRES_DEFAULT"), 1, 1);
    }
}
