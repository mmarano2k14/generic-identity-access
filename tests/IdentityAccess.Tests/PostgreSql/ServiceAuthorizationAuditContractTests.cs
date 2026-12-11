using IdentityAccess.Application.Authentication;
using IdentityAccess.Application.Routing;
using IdentityAccess.Application.Security;
using IdentityAccess.Domain;
using IdentityAccess.Infrastructure.PostgreSql;
using IdentityAccess.Infrastructure.PostgreSql.Security;

namespace IdentityAccess.Tests.PostgreSql
{
    public sealed class ServiceAuthorizationAuditContractTests
    {
        private static readonly Guid Scope = Guid.NewGuid();
        private static readonly ApplicationKey Application = new("audit-worker");
        private static readonly ServiceClientPlacement Actor = new(Guid.NewGuid(),
            new ServicePrincipalReference(Scope, Guid.NewGuid()), Application);
        private static readonly TenantReference Tenant = new(Scope, Guid.NewGuid());
        private static readonly ApplicationSecurityModelReference Model = new(Scope, Application, 1);
        private static readonly CapabilityKey Capability = new("asset", "registry", "read");
        private static readonly ApplicationKey Operation = new("read-asset");

        [Fact]
        public void Exact_actor_and_operation_are_retained_without_credential_fields()
        {
            var audit = Event();
            Assert.Equal(Actor, audit.Actor);
            Assert.Equal(Tenant, audit.Tenant);
            Assert.Equal(Operation, audit.Operation);
            Assert.Equal(Model, audit.Model);
            Assert.Equal(Capability, audit.Capability);
            Assert.Equal(ServiceAuthorizationAuditDecision.Allowed, audit.Decision);
            var names = typeof(ServiceAuthorizationAuditEvent).GetProperties().Select(p => p.Name).ToArray();
            foreach (var forbidden in new[] { "Bearer", "TokenSha256", "Digest", "UserId", "SessionId",
                "Assertion", "PrivateKey", "Payload", "ConnectionString", "Exception" })
                Assert.DoesNotContain(forbidden, names, StringComparer.OrdinalIgnoreCase);
        }

        [Theory]
        [InlineData("event")]
        [InlineData("token")]
        [InlineData("decision")]
        [InlineData("failure")]
        [InlineData("missing-failure")]
        [InlineData("partial-operation")]
        [InlineData("foreign-model")]
        [InlineData("foreign-tenant")]
        [InlineData("foreign-resource")]
        [InlineData("allowed-without-operation")]
        [InlineData("allowed-without-tenant")]
        public void Invalid_audit_metadata_is_refused(string variant)
        {
            var decision = variant is "missing-failure" ? ServiceAuthorizationAuditDecision.TechnicalFailure :
                variant == "decision" ? (ServiceAuthorizationAuditDecision)99 : ServiceAuthorizationAuditDecision.Allowed;
            var tenant = variant == "foreign-tenant" ? new TenantReference(Guid.NewGuid(), Guid.NewGuid()) :
                variant == "allowed-without-tenant" ? null : Tenant;
            var model = variant == "foreign-model" ? new ApplicationSecurityModelReference(Guid.NewGuid(), Application, 1) :
                variant is "partial-operation" or "allowed-without-operation" ? null : Model;
            Assert.ThrowsAny<ArgumentException>(() => new ServiceAuthorizationAuditEvent(
                variant == "event" ? Guid.Empty : Guid.NewGuid(), Actor,
                variant == "token" ? Guid.Empty : Guid.NewGuid(),
                variant == "allowed-without-operation" ? null : Operation,
                model, variant == "allowed-without-operation" ? null : Capability, tenant,
                variant == "foreign-resource" ? new ResourceScopeReference(Tenant,
                    new ApplicationKey("other-app"), Guid.NewGuid()) : null, decision,
                variant == "failure" ? ServiceAuthorizationAuditFailure.AuthenticationUnavailable : null));
        }

        [Theory]
        [InlineData("denied")]
        [InlineData("lost-authentication")]
        [InlineData("technical")]
        public void Nonpositive_evaluation_can_omit_untrusted_operation_and_target(string variant)
        {
            var decision = variant switch
            {
                "denied" => ServiceAuthorizationAuditDecision.Denied,
                "lost-authentication" => ServiceAuthorizationAuditDecision.Unauthenticated,
                _ => ServiceAuthorizationAuditDecision.TechnicalFailure
            };
            var value = new ServiceAuthorizationAuditEvent(Guid.NewGuid(), Actor, Guid.NewGuid(),
                null, null, null, null, null, decision,
                variant == "technical" ? ServiceAuthorizationAuditFailure.AuthorizationUnavailable : null);
            Assert.Null(value.Operation);
            Assert.Null(value.Tenant);
            Assert.Equal(decision, value.Decision);
        }

        [Theory]
        [InlineData("scope")]
        [InlineData("application")]
        public async Task Foreign_route_is_refused_before_connection(string variant)
        {
            var route = Route(variant == "scope" ? Guid.NewGuid() : Scope,
                variant == "application" ? new ApplicationKey("other-app") : Application);
            await Assert.ThrowsAsync<ArgumentException>(() => Writer().TryWriteAsync(
                route, Event(), TestContext.Current.CancellationToken));
        }

        [Fact]
        public async Task Cancellation_precedes_database_connection()
        {
            using var cancelled = new CancellationTokenSource();
            cancelled.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                Writer().TryWriteAsync(Route(), Event(), cancelled.Token));
        }

        [Fact]
        public void Migration_is_staged_and_uses_exact_token_actor_without_secret_columns()
        {
            Assert.Equal(Enumerable.Range(1, 35).ToArray(),
                PostgreSqlSchemaMigrator.LoadMigrations().Select(m => m.Version).ToArray());
            var migration = PostgreSqlSchemaMigrator.LoadStagedServiceAuditMigration();
            Assert.Equal(34, migration.Version);
            Assert.Equal("0034_service_authorization_audit.sql", migration.Name);
            Assert.Equal(MigrationChecksum.Compute(migration.Sql), migration.Checksum);
            Assert.Contains("fk_service_authorization_event_actor", migration.Sql, StringComparison.Ordinal);
            Assert.Contains("trg_service_authorization_event_immutable", migration.Sql, StringComparison.Ordinal);
            Assert.Contains("trg_service_authorization_event_no_truncate", migration.Sql, StringComparison.Ordinal);
            Assert.DoesNotContain("token_sha256", migration.Sql, StringComparison.Ordinal);
            Assert.DoesNotContain("actor_user_id", migration.Sql, StringComparison.Ordinal);
            Assert.DoesNotContain("actor_session_id", migration.Sql, StringComparison.Ordinal);
        }

        private static ServiceAuthorizationAuditEvent Event() => new(Guid.NewGuid(), Actor, Guid.NewGuid(),
            Operation, Model, Capability, Tenant, null, ServiceAuthorizationAuditDecision.Allowed);

        private static PostgreSqlServiceAuthorizationAuditWriter Writer() => new(new MustNotOpenConnectionFactory());
        private static ResolvedDatabaseRoute Route(Guid? scope = null, ApplicationKey? app = null) => new(
            new DatabaseRouteRequest(app ?? Application, scope ?? Scope), "identity-default",
            new ConnectionSecretReference("env:IDENTITY_ACCESS_POSTGRES_DEFAULT"), 1, 1);
    }
}
