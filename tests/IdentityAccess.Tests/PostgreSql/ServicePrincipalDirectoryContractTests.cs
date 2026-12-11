using IdentityAccess.Application.Routing;
using IdentityAccess.Domain;
using IdentityAccess.Infrastructure.PostgreSql;
using IdentityAccess.Infrastructure.PostgreSql.Directory;

namespace IdentityAccess.Tests.PostgreSql
{
    public sealed class ServicePrincipalDirectoryContractTests
    {
        private static readonly Guid Scope = Guid.Parse("00000000-0000-4000-8000-000000000031");
        private static readonly Guid Principal = Guid.Parse("00000000-0000-4000-8000-000000000032");
        private static readonly ApplicationKey Application = new("example-worker");
        private static readonly ServicePrincipalReference Reference = new(Scope, Principal);

        [Theory]
        [InlineData(ServicePrincipalStatus.Pending, ServicePrincipalStatus.Pending, false)]
        [InlineData(ServicePrincipalStatus.Pending, ServicePrincipalStatus.Active, true)]
        [InlineData(ServicePrincipalStatus.Pending, ServicePrincipalStatus.Suspended, false)]
        [InlineData(ServicePrincipalStatus.Pending, ServicePrincipalStatus.Retired, true)]
        [InlineData(ServicePrincipalStatus.Active, ServicePrincipalStatus.Pending, false)]
        [InlineData(ServicePrincipalStatus.Active, ServicePrincipalStatus.Active, false)]
        [InlineData(ServicePrincipalStatus.Active, ServicePrincipalStatus.Suspended, true)]
        [InlineData(ServicePrincipalStatus.Active, ServicePrincipalStatus.Retired, true)]
        [InlineData(ServicePrincipalStatus.Suspended, ServicePrincipalStatus.Pending, false)]
        [InlineData(ServicePrincipalStatus.Suspended, ServicePrincipalStatus.Active, true)]
        [InlineData(ServicePrincipalStatus.Suspended, ServicePrincipalStatus.Suspended, false)]
        [InlineData(ServicePrincipalStatus.Suspended, ServicePrincipalStatus.Retired, true)]
        [InlineData(ServicePrincipalStatus.Retired, ServicePrincipalStatus.Pending, false)]
        [InlineData(ServicePrincipalStatus.Retired, ServicePrincipalStatus.Active, false)]
        [InlineData(ServicePrincipalStatus.Retired, ServicePrincipalStatus.Suspended, false)]
        [InlineData(ServicePrincipalStatus.Retired, ServicePrincipalStatus.Retired, false)]
        public void LifecyclePermitsOnlyExplicitTransitions(ServicePrincipalStatus current,
            ServicePrincipalStatus next, bool allowed)
        {
            Assert.Equal(allowed, ServicePrincipalLifecycle.CanTransition(current, next));
        }

        [Fact]
        public async Task WrongIdentityScopeIsRejectedBeforeOpeningConnection()
        {
            var store = new PostgreSqlServicePrincipalDirectoryStore(new MustNotOpenConnectionFactory());
            var route = Route(Guid.NewGuid());
            var token = TestContext.Current.CancellationToken;
            await Assert.ThrowsAsync<InvalidOperationException>(() => store.GetAsync(route, Reference, token));
            await Assert.ThrowsAsync<InvalidOperationException>(() => store.CreateAsync(route,
                new ServicePrincipal(Reference, Application, "Worker"), token));
            await Assert.ThrowsAsync<InvalidOperationException>(() => store.TransitionAsync(route, Reference,
                ServicePrincipalStatus.Pending, ServicePrincipalStatus.Active, 1, token));
        }

        [Fact]
        public async Task WrongApplicationOrActiveCreationIsRejectedBeforeOpeningConnection()
        {
            var store = new PostgreSqlServicePrincipalDirectoryStore(new MustNotOpenConnectionFactory());
            var token = TestContext.Current.CancellationToken;
            await Assert.ThrowsAsync<InvalidOperationException>(() => store.CreateAsync(Route(Scope),
                new ServicePrincipal(Reference, new ApplicationKey("other-app"), "Worker"), token));
            await Assert.ThrowsAsync<InvalidOperationException>(() => store.CreateAsync(Route(Scope),
                new ServicePrincipal(Reference, Application, "Worker", ServicePrincipalStatus.Active), token));
        }

        [Fact]
        public async Task InvalidVersionOrLifecycleTransitionIsRejectedBeforeOpeningConnection()
        {
            var store = new PostgreSqlServicePrincipalDirectoryStore(new MustNotOpenConnectionFactory());
            var token = TestContext.Current.CancellationToken;
            await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => store.TransitionAsync(Route(Scope),
                Reference, ServicePrincipalStatus.Pending, ServicePrincipalStatus.Active, 0, token));
            await Assert.ThrowsAsync<InvalidOperationException>(() => store.TransitionAsync(Route(Scope),
                Reference, ServicePrincipalStatus.Retired, ServicePrincipalStatus.Active, 1, token));
        }

        [Fact]
        public async Task ListingBoundsAreCheckedBeforeOpeningConnection()
        {
            var store = new PostgreSqlServicePrincipalDirectoryStore(new MustNotOpenConnectionFactory());
            var token = TestContext.Current.CancellationToken;
            await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => store.ListAsync(Route(Scope), -1, 10, token));
            await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => store.ListAsync(Route(Scope), 0, 0, token));
            await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => store.ListAsync(Route(Scope), 0, 101, token));
        }

        [Fact]
        public void PromotedSchemaIsInCanonicalMigrationsAndRetainsIdentityAndMutationLedgerContracts()
        {
            var ordinary = PostgreSqlSchemaMigrator.LoadMigrations();
            Assert.Contains(ordinary, migration => migration.Version == 29 &&
                migration.Name == "0029_service_principals.sql");

            var staged = PostgreSqlSchemaMigrator.LoadStagedServiceIdentityMigration();
            Assert.Equal(29, staged.Version);
            Assert.Equal("0029_service_principals.sql", staged.Name);

            var root = new DirectoryInfo(AppContext.BaseDirectory);
            while (root is not null && !File.Exists(Path.Combine(root.FullName, "IdentityAccess.sln")))
                root = root.Parent;
            Assert.NotNull(root);
            var sql = File.ReadAllText(Path.Combine(root.FullName, "docs", "service-identity",
                "service_principals.candidate.sql")).ReplaceLineEndings("\n");

            Assert.Equal(sql, staged.Sql.ReplaceLineEndings("\n"));
            Assert.Equal(MigrationChecksum.Compute(sql), staged.Checksum);

            Assert.Contains("PRIMARY KEY (identity_scope_id, service_principal_id)", sql, StringComparison.Ordinal);
            Assert.Contains("row_version bigint NOT NULL DEFAULT 1", sql, StringComparison.Ordinal);
            Assert.Contains("NEW.row_version <> OLD.row_version + 1", sql, StringComparison.Ordinal);
            Assert.Contains("trg_service_principals_no_truncate", sql, StringComparison.Ordinal);
            Assert.Contains("trg_security_mutation_service_principals", sql, StringComparison.Ordinal);
            Assert.Contains("EXECUTE FUNCTION identity_access.capture_security_mutation(", sql, StringComparison.Ordinal);
            Assert.DoesNotContain("identity_access.users", sql, StringComparison.Ordinal);
            Assert.DoesNotContain("identity_access.user_sessions", sql, StringComparison.Ordinal);
        }

        [Fact]
        public void OrdinaryMigrationHistoryIsCompleteAndPromotionIsAppendOnly()
        {
            var ordinary = PostgreSqlSchemaMigrator.LoadMigrations();
            Assert.Equal(Enumerable.Range(1, 35).ToArray(), ordinary.Select(migration => migration.Version).ToArray());
            var staged = PostgreSqlSchemaMigrator.LoadStagedServiceIdentityMigration();
            Assert.Equal(ordinary.Single(migration => migration.Version == 28).Version + 1, staged.Version);
            Assert.Equal(ordinary.Single(migration => migration.Version == 29), staged);
            Assert.Equal(64, staged.Checksum.Length);
        }

        private static ResolvedDatabaseRoute Route(Guid scope) => new(
            new DatabaseRouteRequest(Application, scope),
            "identity-default",
            new ConnectionSecretReference("env:IDENTITY_ACCESS_POSTGRES_DEFAULT"),
            1, 1);
    }
}
