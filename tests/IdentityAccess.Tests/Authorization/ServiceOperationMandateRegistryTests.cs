using System.Diagnostics;
using IdentityAccess.Api.Security;
using IdentityAccess.Application.Administration;
using IdentityAccess.Application.Authentication;
using IdentityAccess.Application.Routing;
using IdentityAccess.Application.Security;
using IdentityAccess.Application.Storage;
using IdentityAccess.Authorization;
using IdentityAccess.Domain;
using Microsoft.AspNetCore.Http;

namespace IdentityAccess.Tests.Authorization
{
    public sealed class ServiceOperationMandateRegistryTests
    {
        private static readonly DateTimeOffset Now = new(2026, 12, 11, 12, 0, 0, TimeSpan.Zero);
        private static readonly Guid Scope = Guid.NewGuid();
        private static readonly ApplicationKey App = new("mandate-fixture");
        private static readonly Guid User = Guid.NewGuid();
        private static readonly Guid Session = Guid.NewGuid();
        private static readonly ServiceClientPlacement Placement = new(Guid.NewGuid(),
            new ServicePrincipalReference(Scope, Guid.NewGuid()), App);
        private static readonly ResourceScopeReference Target = new(new TenantReference(Scope, Guid.NewGuid()), App, Guid.NewGuid());
        private static readonly Guid Id = Guid.NewGuid();
        private const string Feature = "service-operation-mandate";

        [Fact]
        public async Task Missing_expired_superseded_and_revoked_heads_never_fall_back()
        {
            var f = Fixture();
            var token = TestContext.Current.CancellationToken;
            Assert.Null(await f.Registry.ResolveAsync(f.Route, f.Template, 3, token));
            f.Store.Current = Head(f.Template, 1, 3, ServiceOperationMandateEventKind.Imported,
                f.Template.NotBefore, f.Template.ExpiresAt);
            Assert.Null(await f.Registry.ResolveAsync(f.Route, f.Template, 3, token));

            var next = Head(f.Template, 2, 4, ServiceOperationMandateEventKind.Activated, Now, Now.AddHours(1));
            f.Store.Current = next;
            Assert.Null(await f.Registry.ResolveAsync(f.Route, f.Template, 3, token));
            var admitted = await f.Registry.ResolveAsync(f.Route, f.Template, 4, token);
            Assert.NotNull(admitted);
            Assert.Equal(next, admitted.Head);
            Assert.Same(f.Template.Operation, admitted.Mandate.Operation);
            Assert.True(await f.Registry.ConfirmAsync(f.Route, f.Template, admitted, token));

            f.Store.Current = Head(f.Template, 3, 4, ServiceOperationMandateEventKind.Revoked, next.NotBefore, next.ExpiresAt);
            Assert.False(await f.Registry.ConfirmAsync(f.Route, f.Template, admitted, token));
            Assert.Null(await f.Registry.ResolveAsync(f.Route, f.Template, 4, token));
            Assert.Null(await f.Registry.ResolveAsync(f.Route, f.Template, 3, token));
            Assert.All(f.Store.Routes, route => Assert.Same(f.Route, route));
        }

        [Fact]
        public async Task Standing_head_is_current_until_revoked_or_explicit_change_of_lifetime_mode()
        {
            var f = Fixture();
            var token = TestContext.Current.CancellationToken;
            var standing = f.Template with { Version = 1, ExpiresAt = null };
            Assert.Null(await f.Registry.ResolveAsync(f.Route, standing, 1, token));
            var imported = Head(standing, 1, 1, ServiceOperationMandateEventKind.Imported, standing.NotBefore, null);
            f.Store.Current = imported;
            Assert.True(imported.IsStanding);
            Assert.True(imported.IsWithinValidityWindow(Now.AddYears(20)));
            var admitted = await f.Registry.ResolveAsync(f.Route, standing, 1, token);
            Assert.NotNull(admitted);
            Assert.Null(admitted.Mandate.ExpiresAt);
            Assert.True(await f.Registry.ConfirmAsync(f.Route, standing, admitted, token));
            Assert.False(ServiceOperationMandateRegistry.MatchesTemplate(f.Template, imported));
            var limited = Head(standing, 2, 2, ServiceOperationMandateEventKind.Activated, Now, Now.AddMonths(3));
            Assert.True(ServiceOperationMandateRegistry.MatchesTemplate(standing, limited));
            Assert.False(limited.IsWithinValidityWindow(Now.AddMonths(3)));
            var permanent = Head(f.Template, 2, 4, ServiceOperationMandateEventKind.Activated, Now, null);
            Assert.True(ServiceOperationMandateRegistry.MatchesTemplate(f.Template, permanent));
            Assert.True(permanent.IsWithinValidityWindow(Now.AddYears(20)));
            f.Store.Current = Head(standing, 2, 1, ServiceOperationMandateEventKind.Revoked, standing.NotBefore, null);
            Assert.False(await f.Registry.ConfirmAsync(f.Route, standing, admitted, token));
            Assert.Null(await f.Registry.ResolveAsync(f.Route, standing, 1, token));
        }

        [Fact]
        public async Task Immutable_pins_and_original_import_revision_are_not_replaceable()
        {
            var f = Fixture();
            var token = TestContext.Current.CancellationToken;
            f.Store.Current = Head(f.Template, 1, 4, ServiceOperationMandateEventKind.Imported, Now, Now.AddHours(1));
            await Assert.ThrowsAsync<InvalidOperationException>(() => f.Registry.ResolveAsync(f.Route, f.Template, 4, token));
            var foreign = f.Template with { Target = new ResourceScopeReference(Target.Tenant, App, Guid.NewGuid()) };
            f.Store.Current = Head(foreign, 2, 4, ServiceOperationMandateEventKind.Activated, Now, Now.AddHours(1));
            await Assert.ThrowsAsync<InvalidOperationException>(() => f.Registry.ResolveAsync(f.Route, f.Template, 4, token));
            var reads = f.Store.Routes.Count;
            var wrongRoute = new ResolvedDatabaseRoute(new DatabaseRouteRequest(App, Guid.NewGuid()),
                f.Route.DestinationKey, f.Route.ConnectionSecretReference, 1, 1);
            await Assert.ThrowsAsync<InvalidOperationException>(() => f.Registry.ResolveAsync(wrongRoute, f.Template, 4, token));
            Assert.Equal(reads, f.Store.Routes.Count);
            f.Store.Failure = new IOException("Fixture store unavailable.");
            await Assert.ThrowsAsync<IOException>(() => f.Registry.ResolveAsync(f.Route, f.Template, 4, token));
        }

        [Fact]
        public async Task Explicit_human_import_successor_and_revocation_pin_actor_and_current_head()
        {
            var f = Fixture();
            using var activity = new Activity("mandate-admin-fixture").Start();
            var correlation = Guid.NewGuid().ToString("D");
            activity.SetTag(SecurityAuditActivityTagNames.CorrelationId, correlation);
            var token = TestContext.Current.CancellationToken;
            var imported = await f.Operations.ImportAsync(Request(), Id, 3, token);
            Assert.Equal(AdministrationAccessDecision.Allowed, imported.Access.Decision);
            Assert.NotNull(imported.Value);
            Assert.Equal(ServiceOperationMandateEventKind.Imported, imported.Value.EventKind);
            Assert.Equal(f.Template.NotBefore, imported.Value.NotBefore);
            Assert.Equal(new CapabilityKey("identity-access", Feature, "write"), f.Authorization.Request?.Capability);
            var actor = Assert.IsType<ServiceOperationMandateMutationActor>(f.Store.Actor);
            Assert.Equal(new SubjectReference(Scope, User), actor.Subject);
            Assert.Equal(Session, actor.SessionId);
            Assert.Equal(correlation, actor.CorrelationId);

            await Assert.ThrowsAsync<IdentityConcurrencyException>(() =>
                f.Operations.SuccessorAsync(Request(), Id, 2, 3, 60, token).AsTask());
            Assert.Equal(1, f.Store.Writes);
            var active = await f.Operations.SuccessorAsync(Request(), Id, 1, 3, 60, token);
            Assert.NotNull(active.Value);
            Assert.Equal(4, active.Value.Version);
            Assert.Equal(2L, active.Value.Revision);
            var revoked = await f.Operations.RevokeAsync(Request(), Id, 2, 4, token);
            Assert.NotNull(revoked.Value);
            Assert.Equal(ServiceOperationMandateEventKind.Revoked, revoked.Value.EventKind);
            Assert.Equal(4, revoked.Value.Version);
            Assert.Equal(3L, revoked.Value.Revision);
            await Assert.ThrowsAsync<IdentityConcurrencyException>(() =>
                f.Operations.SuccessorAsync(Request(), Id, 3, 4, 60, token).AsTask());
            Assert.Equal(3, f.Store.Writes);
            Assert.Equal(revoked.Value, (await f.Operations.GetAsync(Request(), Id, token)).Value);
            Assert.Equal(new CapabilityKey("identity-access", Feature, "read"), f.Authorization.Request?.Capability);
        }

        [Theory]
        [InlineData("read-only")]
        [InlineData("other-feature")]
        [InlineData("denied")]
        [InlineData("foreign-route")]
        [InlineData("unknown-mandate")]
        public async Task Missing_dedicated_authority_or_template_never_mutates(string variant)
        {
            var f = Fixture(variant == "other-feature" ? "service-access-token" : Feature,
                variant != "read-only", variant == "denied" ? IdentityAuthorizationResult.Deny() : null);
            var request = Request();
            if (variant == "foreign-route") request.Request.RouteValues["identityScopeId"] = Guid.NewGuid().ToString("D");
            using var activity = new Activity("mandate-denial-fixture").Start();
            var result = await f.Operations.ImportAsync(request, variant == "unknown-mandate" ? Guid.NewGuid() : Id,
                3, TestContext.Current.CancellationToken);
            Assert.Equal(AdministrationAccessDecision.Denied, result.Access.Decision);
            Assert.Null(result.Value);
            Assert.Equal(0, f.Store.Writes);
            Assert.Empty(f.Store.Routes);
        }

        private static ServiceOperationMandateHead Head(ServiceOperationMandate template, long revision,
            int version, ServiceOperationMandateEventKind kind, DateTimeOffset start, DateTimeOffset? end) =>
            new(template.MandateId, revision, version, kind, template.Placement, template.Operation.OperationKey,
                template.Operation.Model, template.Operation.ManifestSha256, template.Target, template.ScopeType,
                template.ExternalResourceId, start, end, Now);

        private static DefaultHttpContext Request()
        {
            var http = new DefaultHttpContext();
            http.Request.RouteValues["identityScopeId"] = Scope.ToString("D");
            http.Request.RouteValues["applicationKey"] = App.Value;
            return http;
        }

        private static (ServiceOperationMandateRegistry Registry, ServiceOperationMandateAdministrationOperations Operations,
            ServiceOperationMandate Template, ResolvedDatabaseRoute Route, MemoryStore Store,
            ServicePrincipalTestScopeAuthorization Authorization) Fixture(string feature = Feature, bool includeWrite = true,
                IdentityAuthorizationResult? decision = null)
        {
            var caps = new List<ApplicationSecurityManifestCapability>
            {
                new(new CapabilityKey("identity-access", feature, "read"), "Read mandate metadata"),
                new(new CapabilityKey("asset", "registry", "read"), "Read asset")
            };
            if (includeWrite) caps.Add(new(new CapabilityKey("identity-access", feature, "write"), "Change mandate"));
            var manifest = new ApplicationSecurityManifest(1, App, 1, "fixture", ["admin"], caps);
            var hash = new ApplicationSecurityManifestFingerprint().Compute(manifest);
            var catalog = new RegisteredApplicationSecurityModel(Scope, manifest, hash);
            var route = new ResolvedDatabaseRoute(new DatabaseRouteRequest(App, Scope),
                "fixture-destination", new ConnectionSecretReference("qualification:fixture"), 1, 1);
            var authorization = new ServicePrincipalTestScopeAuthorization(decision ?? IdentityAuthorizationResult.Allow());
            var context = new AdministrationRequestContext(new SubjectReference(Scope, User), Session,
                "fixture-human", App, "local-session", DateTimeOffset.UtcNow.AddMinutes(10));
            var guard = new ServicePrincipalAdministrationGuard(
                new RbacAdministrationTestContextResolver(AdministrationAuthenticationResult.Authenticated(context)),
                authorization, new ServicePrincipalTestRouteResolver(route), new ServicePrincipalTestCatalogStore(catalog),
                new AdministrationAuthorizationOptions("fixture", "admin"), catalog.Reference, hash, TimeProvider.System);
            var operation = new ServiceOperationDefinition("read-resource", catalog.Reference, hash, "fixture", "admin",
                new CapabilityKey("asset", "registry", "read"), true);
            var template = new ServiceOperationMandate(Id, 3, true, Placement, operation, Target,
                new ResourceScopeTypeKey("business"), "fixture-resource", Now.AddHours(-2), Now.AddHours(-1));
            var store = new MemoryStore();
            var registry = new ServiceOperationMandateRegistry(store, new FixedClock());
            return (registry, new ServiceOperationMandateAdministrationOperations(guard, registry, store, [template]),
                template, route, store, authorization);
        }

        private sealed class FixedClock : TimeProvider
        {
            public override DateTimeOffset GetUtcNow() => Now;
        }

        private sealed class MemoryStore : IServiceOperationMandateStore, IServiceOperationMandateAdministrationStore
        {
            internal ServiceOperationMandateHead? Current { get; set; }
            internal ServiceOperationMandateMutationActor? Actor { get; private set; }
            internal Exception? Failure { get; set; }
            internal List<ResolvedDatabaseRoute> Routes { get; } = [];
            internal int Writes { get; private set; }

            public Task<ServiceOperationMandateHead?> GetHeadAsync(ResolvedDatabaseRoute route, Guid mandateId, CancellationToken token)
            {
                token.ThrowIfCancellationRequested();
                Routes.Add(route);
                if (Failure is not null) throw Failure;
                return Task.FromResult(Current);
            }

            public Task<ServiceOperationMandateHead> AppendGovernedAsync(ResolvedDatabaseRoute route,
                ServiceOperationMandateHead expected, ServiceOperationMandateEventKind transition, int? durationMinutes,
                ServiceOperationMandateMutationActor actor, CancellationToken token)
            {
                token.ThrowIfCancellationRequested();
                Writes++;
                Actor = actor;
                if (transition == ServiceOperationMandateEventKind.Imported ? Current is not null : Current != expected)
                    throw new IdentityConcurrencyException();
                var activated = transition == ServiceOperationMandateEventKind.Activated;
                var next = new ServiceOperationMandateHead(expected.MandateId,
                    transition == ServiceOperationMandateEventKind.Imported ? 1 : expected.Revision + 1,
                    activated ? expected.Version + 1 : expected.Version, transition, expected.Placement,
                    expected.OperationKey, expected.Model, expected.ManifestSha256, expected.Target, expected.ScopeType,
                    expected.ExternalResourceId, activated ? Now : expected.NotBefore,
                    activated ? Now.AddMinutes(durationMinutes!.Value) : expected.ExpiresAt, Now);
                Current = next;
                return Task.FromResult(next);
            }
        }
    }
}
