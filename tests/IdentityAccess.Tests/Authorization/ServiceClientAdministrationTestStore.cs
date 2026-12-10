using System.Diagnostics;
using IdentityAccess.Application.Authentication;
using IdentityAccess.Application.Routing;
using IdentityAccess.Application.Security;
using IdentityAccess.Application.Storage;
using IdentityAccess.Domain;

namespace IdentityAccess.Tests.Authorization
{
    internal sealed class ServiceClientAdministrationTestStore : IServicePrincipalDirectoryStore, IServiceClientDirectoryStore
    {
        public VersionedRecord<ServicePrincipal>? Principal { get; set; }
        public VersionedRecord<ServiceClientRegistration>? Client { get; set; }
        public VersionedRecord<ServiceClientKeyRegistration>? Key { get; set; }
        public byte[]? PublicKeyDer { get; private set; }
        public ResolvedDatabaseRoute? Route { get; private set; }
        public ServiceClientPlacement? Placement { get; private set; }
        public string? Mutation { get; private set; }
        public int Reads { get; private set; }
        public int Writes { get; private set; }
        public object? AuditActor { get; private set; }

        public Task<VersionedRecord<ServicePrincipal>?> GetAsync(ResolvedDatabaseRoute route,
            ServicePrincipalReference reference, CancellationToken cancellationToken)
        {
            Observe(route, cancellationToken);
            Reads++;
            return Task.FromResult(Principal);
        }

        public Task<VersionedRecord<ServiceClientRegistration>?> GetClientAsync(ResolvedDatabaseRoute route,
            ServiceClientPlacement placement, CancellationToken cancellationToken)
        {
            Observe(route, cancellationToken);
            Placement = placement;
            Reads++;
            return Task.FromResult(Client);
        }

        public Task<(VersionedRecord<ServiceClientKeyRegistration> Record, byte[] PublicKeyDer)?> GetKeyAsync(
            ResolvedDatabaseRoute route, ServiceClientPlacement placement, Guid keyId,
            CancellationToken cancellationToken)
        {
            Observe(route, cancellationToken);
            Placement = placement;
            Reads++;
            return Task.FromResult<(VersionedRecord<ServiceClientKeyRegistration> Record, byte[] PublicKeyDer)?>(
                Key is { } key ? (key, PublicKeyDer ?? []) : null);
        }

        public Task<long> CreateClientAsync(ResolvedDatabaseRoute route, ServiceClientPlacement placement,
            CancellationToken cancellationToken)
        {
            RecordMutation(route, placement, "register-client", cancellationToken);
            Client = new VersionedRecord<ServiceClientRegistration>(new ServiceClientRegistration(
                placement.RegistrationId, placement.Principal, placement.Application), 1);
            return Task.FromResult(1L);
        }

        public Task<long> TransitionClientAsync(ResolvedDatabaseRoute route, ServiceClientPlacement placement,
            ServiceClientStatus expectedStatus, ServiceClientStatus nextStatus, long expectedVersion,
            CancellationToken cancellationToken)
        {
            RecordMutation(route, placement, "transition-client", cancellationToken);
            if (Client is not { } client || client.Version != expectedVersion || client.Value.Status != expectedStatus)
                throw new IdentityConcurrencyException();
            Client = new VersionedRecord<ServiceClientRegistration>(new ServiceClientRegistration(
                placement.RegistrationId, placement.Principal, placement.Application, nextStatus), expectedVersion + 1);
            return Task.FromResult(expectedVersion + 1);
        }

        public Task<long> CreateKeyAsync(ResolvedDatabaseRoute route, ServiceClientPlacement placement,
            ServiceClientKeyRegistration registration, byte[] publicKeyDer, CancellationToken cancellationToken)
        {
            RecordMutation(route, placement, "register-key", cancellationToken);
            Key = new VersionedRecord<ServiceClientKeyRegistration>(registration, 1);
            PublicKeyDer = (byte[])publicKeyDer.Clone();
            return Task.FromResult(1L);
        }

        public Task<long> TransitionKeyAsync(ResolvedDatabaseRoute route, ServiceClientPlacement placement, Guid keyId,
            ServiceClientKeyStatus expectedStatus, ServiceClientKeyStatus nextStatus, long expectedVersion,
            CancellationToken cancellationToken)
        {
            RecordMutation(route, placement, "transition-key", cancellationToken);
            if (Key is not { } key || key.Value.KeyId != keyId ||
                key.Version != expectedVersion || key.Value.Status != expectedStatus)
                throw new IdentityConcurrencyException();
            var observed = key.Value;
            Key = new VersionedRecord<ServiceClientKeyRegistration>(new ServiceClientKeyRegistration(
                placement.RegistrationId, placement.Principal, placement.Application, keyId,
                observed.PublicKeySha256, observed.NotBefore, observed.ExpiresAt, nextStatus), expectedVersion + 1);
            return Task.FromResult(expectedVersion + 1);
        }

        public Task<IReadOnlyList<VersionedRecord<ServicePrincipal>>> ListAsync(ResolvedDatabaseRoute route,
            int offset, int limit, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<VersionedRecord<ServicePrincipal>> CreateAsync(ResolvedDatabaseRoute route,
            ServicePrincipal registration, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<VersionedRecord<ServicePrincipal>> TransitionAsync(ResolvedDatabaseRoute route,
            ServicePrincipalReference reference, ServicePrincipalStatus expectedStatus, ServicePrincipalStatus nextStatus,
            long expectedVersion, CancellationToken cancellationToken) => throw new NotSupportedException();

        private void Observe(ResolvedDatabaseRoute route, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Route = route;
        }

        private void RecordMutation(ResolvedDatabaseRoute route, ServiceClientPlacement placement,
            string operation, CancellationToken cancellationToken)
        {
            Observe(route, cancellationToken);
            Placement = placement;
            Mutation = operation;
            Writes++;
            AuditActor = Activity.Current?.GetTagItem(SecurityAuditActivityTagNames.ActorUserId);
        }
    }
}
