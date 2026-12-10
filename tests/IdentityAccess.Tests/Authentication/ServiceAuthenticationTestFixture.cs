using System.Security.Cryptography;
using IdentityAccess.Application.Authentication;
using IdentityAccess.Application.Routing;
using IdentityAccess.Application.Storage;
using IdentityAccess.Domain;
using IdentityAccess.Infrastructure.Authentication;

namespace IdentityAccess.Tests.Authentication
{
    internal sealed class ServiceAuthenticationTestFixture : TimeProvider, IDisposable,
        IDatabaseRouteResolver, IServicePrincipalDirectoryStore, IServiceClientDirectoryStore,
        IServiceAssertionReplayStore
    {
        public const string Issuer = "https://identity.example.test";
        public static readonly DateTimeOffset InitialTime = new(2026, 12, 10, 12, 0, 0, TimeSpan.Zero);

        public RSA SigningKey { get; } = RSA.Create(2048);
        public ServiceClientPlacement Placement { get; } = new(Guid.NewGuid(),
            new ServicePrincipalReference(Guid.NewGuid(), Guid.NewGuid()), new ApplicationKey("fixture-worker"));
        public Guid KeyId { get; } = Guid.NewGuid();
        public Guid AssertionId { get; } = Guid.NewGuid();
        public DateTimeOffset Now { get; set; } = InitialTime;
        public ResolvedDatabaseRoute Route { get; }
        public ResolvedDatabaseRoute ResolvedRoute { get; set; }
        public ServiceClientInventorySnapshot Inventory { get; }
        public VersionedRecord<ServicePrincipal>? Principal { get; set; }
        public VersionedRecord<ServiceClientRegistration>? Client { get; set; }
        public VersionedRecord<ServiceClientKeyRegistration>? Key { get; set; }
        public byte[] PublicKeyDer { get; set; }
        public int RouteCalls { get; private set; }
        public int ReadCalls { get; private set; }
        public int ReplayCalls { get; private set; }
        public ServiceAssertionReplayReservation? LastReservation { get; private set; }
        public bool ConsumeResult { get; set; } = true;
        public Exception? ConsumeFailure { get; set; }
        public Action? AfterConsume { get; set; }
        public List<ResolvedDatabaseRoute> ObservedRoutes { get; } = [];

        public ServiceAuthenticationTestFixture()
        {
            Route = new ResolvedDatabaseRoute(new DatabaseRouteRequest(Placement.Application,
                Placement.Principal.IdentityScopeId), "identity-default",
                new ConnectionSecretReference("env:IDENTITY_ACCESS_POSTGRES_DEFAULT"), 1, 1);
            ResolvedRoute = Route;
            Inventory = ServiceClientInventorySnapshot.Create(Issuer, 1, [Placement]);
            Principal = new VersionedRecord<ServicePrincipal>(new ServicePrincipal(Placement.Principal,
                Placement.Application, "Fixture worker", ServicePrincipalStatus.Active), 7);
            Client = new VersionedRecord<ServiceClientRegistration>(new ServiceClientRegistration(
                Placement.RegistrationId, Placement.Principal, Placement.Application, ServiceClientStatus.Active), 8);
            PublicKeyDer = SigningKey.ExportSubjectPublicKeyInfo();
            Key = new VersionedRecord<ServiceClientKeyRegistration>(new ServiceClientKeyRegistration(
                Placement.RegistrationId, Placement.Principal, Placement.Application, KeyId,
                Convert.ToHexString(SHA256.HashData(PublicKeyDer)).ToLowerInvariant(),
                InitialTime.AddHours(-1), InitialTime.AddHours(1), ServiceClientKeyStatus.Active), 9);
        }

        public override DateTimeOffset GetUtcNow() => Now;

        public ServiceClientAuthenticationService Service(string? pin = null, long revision = 1,
            string issuer = Issuer, string humanClientId = "fixture-human") => new(
            new OidcOptions { Issuer = issuer }, Inventory, revision, pin ?? Inventory.Sha256,
            new ConfiguredAuthenticationClientRegistry([new AuthenticationClientRegistration(humanClientId,
                new ApplicationKey("human-app"), "login-context", ["https://fixture.example.test/callback"])]),
            this, this, this, this, this);

        public string Assertion(RSA? key = null, Guid? keyId = null, string? clientId = null,
            string issuer = Issuer, DateTimeOffset? notBefore = null) =>
            ServiceAssertionTestSigner.Sign(key ?? SigningKey, keyId ?? KeyId, clientId ?? Placement.ClientId,
                issuer, AssertionId, InitialTime.AddSeconds(-10), notBefore ?? InitialTime.AddSeconds(-2),
                InitialTime.AddSeconds(60));

        public ValueTask<ResolvedDatabaseRoute> ResolveAsync(DatabaseRouteRequest request, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            RouteCalls++;
            Assert.Equal(Route.Request, request);
            return ValueTask.FromResult(ResolvedRoute);
        }

        public Task<VersionedRecord<ServicePrincipal>?> GetAsync(ResolvedDatabaseRoute route,
            ServicePrincipalReference reference, CancellationToken token)
        {
            Observe(route, token);
            Assert.Equal(Placement.Principal, reference);
            return Task.FromResult(Principal);
        }

        public Task<VersionedRecord<ServiceClientRegistration>?> GetClientAsync(ResolvedDatabaseRoute route,
            ServiceClientPlacement placement, CancellationToken token)
        {
            Observe(route, token);
            Assert.Equal(Placement, placement);
            return Task.FromResult(Client);
        }

        public Task<(VersionedRecord<ServiceClientKeyRegistration> Record, byte[] PublicKeyDer)?> GetKeyAsync(
            ResolvedDatabaseRoute route, ServiceClientPlacement placement, Guid keyId, CancellationToken token)
        {
            Observe(route, token);
            Assert.Equal(Placement, placement);
            return Task.FromResult<(VersionedRecord<ServiceClientKeyRegistration>, byte[])?>(keyId == KeyId &&
                Key is { } key ? (key, PublicKeyDer) : null);
        }

        public Task<bool> TryConsumeAsync(ResolvedDatabaseRoute route, ServiceAssertionReplayReservation reservation,
            CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            ObservedRoutes.Add(route);
            ReplayCalls++;
            LastReservation = reservation;
            if (ConsumeFailure is { } failure)
                throw failure;
            AfterConsume?.Invoke();
            return Task.FromResult(ConsumeResult);
        }

        private void Observe(ResolvedDatabaseRoute route, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            ObservedRoutes.Add(route);
            ReadCalls++;
        }

        public Task<VersionedRecord<ServicePrincipal>> CreateAsync(ResolvedDatabaseRoute route,
            ServicePrincipal registration, CancellationToken token) => throw new NotSupportedException();

        public Task<VersionedRecord<ServicePrincipal>> TransitionAsync(ResolvedDatabaseRoute route,
            ServicePrincipalReference reference, ServicePrincipalStatus expectedStatus, ServicePrincipalStatus nextStatus,
            long expectedVersion, CancellationToken token) => throw new NotSupportedException();

        public Task<IReadOnlyList<VersionedRecord<ServicePrincipal>>> ListAsync(ResolvedDatabaseRoute route,
            int offset, int limit, CancellationToken token) => throw new NotSupportedException();

        public Task<long> CreateClientAsync(ResolvedDatabaseRoute route, ServiceClientPlacement placement,
            CancellationToken token) => throw new NotSupportedException();

        public Task<long> TransitionClientAsync(ResolvedDatabaseRoute route, ServiceClientPlacement placement,
            ServiceClientStatus expectedStatus, ServiceClientStatus nextStatus, long expectedVersion,
            CancellationToken token) => throw new NotSupportedException();

        public Task<long> CreateKeyAsync(ResolvedDatabaseRoute route, ServiceClientPlacement placement,
            ServiceClientKeyRegistration registration, byte[] publicKeyDer, CancellationToken token) =>
            throw new NotSupportedException();

        public Task<long> TransitionKeyAsync(ResolvedDatabaseRoute route, ServiceClientPlacement placement, Guid keyId,
            ServiceClientKeyStatus expectedStatus, ServiceClientKeyStatus nextStatus, long expectedVersion,
            CancellationToken token) => throw new NotSupportedException();

        public void Dispose() => SigningKey.Dispose();
    }
}
