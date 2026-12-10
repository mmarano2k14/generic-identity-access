using System.Security.Cryptography;
using IdentityAccess.Application.Authentication;
using IdentityAccess.Application.Routing;
using IdentityAccess.Domain;
using IdentityAccess.Infrastructure.Authentication;
using IdentityAccess.Infrastructure.PostgreSql;
using IdentityAccess.Infrastructure.PostgreSql.Directory;

namespace IdentityAccess.Tests.PostgreSql
{
    public sealed class ServiceClientDirectoryContractTests
    {
        private static readonly Guid Scope = Guid.Parse("00000000-0000-4000-8000-000000000071");
        private static readonly Guid PrincipalId = Guid.Parse("00000000-0000-4000-8000-000000000072");
        private static readonly Guid RegistrationId = Guid.Parse("00000000-0000-4000-8000-000000000073");
        private static readonly Guid KeyId = Guid.Parse("00000000-0000-4000-8000-000000000074");
        private static readonly ApplicationKey Application = new("fixture-worker");
        private static readonly ServicePrincipalReference Principal = new(Scope, PrincipalId);
        private static readonly ServiceClientPlacement Placement = new(RegistrationId, Principal, Application);
        private static readonly DateTimeOffset Start = new(2026, 12, 10, 0, 0, 0, TimeSpan.Zero);

        [Fact]
        public async Task ClientOperationsRejectForeignScopeBeforeOpeningConnection()
        {
            var store = Store();
            var route = Route(scope: Guid.NewGuid());
            var token = TestContext.Current.CancellationToken;

            foreach (var operation in new Func<Task>[]
            {
                () => store.GetClientAsync(route, Placement, token),
                () => store.CreateClientAsync(route, Placement, token),
                () => store.TransitionClientAsync(route, Placement, ServiceClientStatus.Pending, ServiceClientStatus.Active, 1, token),
                () => store.GetKeyAsync(route, Placement, KeyId, token),
                () => store.CreateKeyAsync(route, Placement, Key(), new byte[] { 1 }, token),
                () => store.TransitionKeyAsync(route, Placement, KeyId, ServiceClientKeyStatus.Pending, ServiceClientKeyStatus.Active, 1, token)
            })
            {
                var error = await Assert.ThrowsAsync<InvalidOperationException>(operation);
                Assert.Equal("The record identity scope does not match the resolved database route.", error.Message);
            }
        }

        [Fact]
        public async Task ClientOperationsRejectForeignApplicationBeforeOpeningConnection()
        {
            var store = Store();
            var route = Route(application: new ApplicationKey("other-worker"));
            var token = TestContext.Current.CancellationToken;
            var error = await Assert.ThrowsAsync<InvalidOperationException>(() => store.GetClientAsync(route, Placement, token));
            Assert.Equal("The client application does not match the resolved database route.", error.Message);
        }

        [Theory]
        [InlineData("client")]
        [InlineData("principal")]
        [InlineData("application")]
        public async Task KeyCreationRejectsMismatchedRegistrationBinding(string mismatch)
        {
            var registration = new ServiceClientKeyRegistration(
                mismatch == "client" ? Guid.NewGuid() : RegistrationId,
                mismatch == "principal" ? new ServicePrincipalReference(Scope, Guid.NewGuid()) : Principal,
                mismatch == "application" ? new ApplicationKey("other-worker") : Application,
                KeyId, new string('a', 64), Start, Start.AddDays(1));
            var error = await Assert.ThrowsAsync<InvalidOperationException>(() => Store().CreateKeyAsync(
                Route(), Placement, registration, new byte[] { 1 }, TestContext.Current.CancellationToken));
            Assert.Equal("The key registration does not match the client placement.", error.Message);
        }

        [Fact]
        public async Task KeyCreationRequiresPendingMetadata()
        {
            var error = await Assert.ThrowsAsync<InvalidOperationException>(() => Store().CreateKeyAsync(
                Route(), Placement, Key(status: ServiceClientKeyStatus.Active), new byte[] { 1 },
                TestContext.Current.CancellationToken));
            Assert.Equal("A new service client key must be pending.", error.Message);
        }

        [Fact]
        public async Task InvalidPublicMaterialAndMismatchedFingerprintAreRejectedBeforeStorage()
        {
            var token = TestContext.Current.CancellationToken;
            var store = Store();
            await Assert.ThrowsAsync<ArgumentException>(() => store.CreateKeyAsync(
                Route(), Placement, Key(), Array.Empty<byte>(), token));
            await Assert.ThrowsAsync<ArgumentException>(() => store.CreateKeyAsync(
                Route(), Placement, Key(), new byte[] { 1, 2, 3 }, token));

            using var rsa = RSA.Create(2048);
            var der = rsa.ExportSubjectPublicKeyInfo();
            var actual = Convert.ToHexString(SHA256.HashData(der)).ToLowerInvariant();
            var wrong = new string(actual[0] == 'a' ? 'b' : 'a', 64);
            var error = await Assert.ThrowsAsync<ArgumentException>(() => store.CreateKeyAsync(
                Route(), Placement, Key(fingerprint: wrong), der, token));
            Assert.Equal("Public verification material does not match the registration fingerprint.", error.Message);
        }

        [Fact]
        public async Task LossyPostgreSqlValidityTimestampIsRejected()
        {
            await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => Store().CreateKeyAsync(
                Route(), Placement, Key(start: Start.AddTicks(1)), new byte[] { 1 },
                TestContext.Current.CancellationToken));
        }

        [Fact]
        public async Task TerminalTransitionsAndNonPositiveVersionsAreRejectedBeforeConnection()
        {
            var store = Store();
            var token = TestContext.Current.CancellationToken;
            var client = await Assert.ThrowsAsync<InvalidOperationException>(() => store.TransitionClientAsync(
                Route(), Placement, ServiceClientStatus.Retired, ServiceClientStatus.Active, 1, token));
            Assert.Equal("The requested service client transition is not permitted.", client.Message);
            var key = await Assert.ThrowsAsync<InvalidOperationException>(() => store.TransitionKeyAsync(
                Route(), Placement, KeyId, ServiceClientKeyStatus.Revoked, ServiceClientKeyStatus.Active, 1, token));
            Assert.Equal("The requested service client key transition is not permitted.", key.Message);
            await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => store.TransitionClientAsync(
                Route(), Placement, ServiceClientStatus.Pending, ServiceClientStatus.Active, 0, token));
            await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => store.TransitionKeyAsync(
                Route(), Placement, KeyId, ServiceClientKeyStatus.Pending, ServiceClientKeyStatus.Active, -1, token));
            await Assert.ThrowsAsync<ArgumentException>(() => store.GetKeyAsync(Route(), Placement, Guid.Empty, token));
        }

        [Fact]
        public void StagedClientSchemaIsOutsideOrdinaryDiscoveryAndUsesExactForeignKeysAndIdentifierOnlyAudit()
        {
            var ordinary = PostgreSqlSchemaMigrator.LoadMigrations();
            Assert.Equal(Enumerable.Range(1, 28).ToArray(), ordinary.Select(migration => migration.Version).ToArray());
            var prior = PostgreSqlSchemaMigrator.LoadStagedServiceIdentityMigration();
            var staged = PostgreSqlSchemaMigrator.LoadStagedServiceClientMigration();
            Assert.Equal(29, prior.Version);
            Assert.Equal(prior.Version + 1, staged.Version);
            Assert.Equal("0030_service_client_directory.sql", staged.Name);
            var root = new DirectoryInfo(AppContext.BaseDirectory);
            while (root is not null && !File.Exists(Path.Combine(root.FullName, "IdentityAccess.sln")))
                root = root.Parent;
            Assert.NotNull(root);
            var sql = File.ReadAllText(Path.Combine(root.FullName, "docs", "service-identity",
                "service_client_directory.candidate.sql")).ReplaceLineEndings("\n");

            Assert.Equal(sql, staged.Sql.ReplaceLineEndings("\n"));
            Assert.Equal(MigrationChecksum.Compute(sql), staged.Checksum);
            Assert.Equal(64, staged.Checksum.Length);

            Assert.Contains("PRIMARY KEY (client_registration_id)", sql, StringComparison.Ordinal);
            Assert.Contains("FOREIGN KEY (identity_scope_id, application_key, service_principal_id)", sql, StringComparison.Ordinal);
            Assert.Contains("FOREIGN KEY (identity_scope_id, application_key, service_principal_id, client_registration_id)", sql, StringComparison.Ordinal);
            Assert.Contains("UNIQUE (public_key_sha256)", sql, StringComparison.Ordinal);
            Assert.Contains("encode(sha256(public_key_der), 'hex') = public_key_sha256", sql, StringComparison.Ordinal);
            Assert.Contains("trg_service_client_registrations_no_truncate", sql, StringComparison.Ordinal);
            Assert.Contains("trg_service_client_keys_no_truncate", sql, StringComparison.Ordinal);
            Assert.Contains("'identity_scope_id', 'application_key', 'service_principal_id', 'client_registration_id', 'key_id'", sql, StringComparison.Ordinal);
            Assert.DoesNotContain("'public_key_der'", sql, StringComparison.Ordinal);
            Assert.DoesNotContain("'public_key_sha256'", sql, StringComparison.Ordinal);
            Assert.DoesNotContain("identity_access.users", sql, StringComparison.Ordinal);
            Assert.DoesNotContain("identity_access.user_sessions", sql, StringComparison.Ordinal);
        }

        private static PostgreSqlServiceClientDirectoryStore Store() =>
            new(new MustNotOpenConnectionFactory(), new RsaServiceClientPublicKeyValidator());

        private static ResolvedDatabaseRoute Route(Guid? scope = null, ApplicationKey? application = null) => new(
            new DatabaseRouteRequest(application ?? Application, scope ?? Scope), "identity-default",
            new ConnectionSecretReference("env:IDENTITY_ACCESS_POSTGRES_DEFAULT"), 1, 1);

        private static ServiceClientKeyRegistration Key(string? fingerprint = null,
            ServiceClientKeyStatus status = ServiceClientKeyStatus.Pending, DateTimeOffset? start = null) =>
            new(RegistrationId, Principal, Application, KeyId, fingerprint ?? new string('a', 64),
                start ?? Start, Start.AddDays(1), status);
    }
}
