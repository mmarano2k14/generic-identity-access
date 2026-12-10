using IdentityAccess.Application.Authentication;
using IdentityAccess.Application.Routing;
using IdentityAccess.Domain;

namespace IdentityAccess.Application.Storage
{
    /// <summary>
    /// Internal service-client and public-key persistence. Only trusted placement may be supplied.
    /// This contract does not establish registration authority, authentication or a verified admission.
    /// </summary>
    public interface IServiceClientDirectoryStore
    {
        Task<VersionedRecord<ServiceClientRegistration>?> GetClientAsync(ResolvedDatabaseRoute route,
            ServiceClientPlacement placement, CancellationToken cancellationToken);

        Task<long> CreateClientAsync(ResolvedDatabaseRoute route, ServiceClientPlacement placement,
            CancellationToken cancellationToken);

        Task<long> TransitionClientAsync(ResolvedDatabaseRoute route, ServiceClientPlacement placement,
            ServiceClientStatus expectedStatus, ServiceClientStatus nextStatus, long expectedVersion,
            CancellationToken cancellationToken);

        Task<(VersionedRecord<ServiceClientKeyRegistration> Record, byte[] PublicKeyDer)?> GetKeyAsync(
            ResolvedDatabaseRoute route, ServiceClientPlacement placement, Guid keyId,
            CancellationToken cancellationToken);

        Task<long> CreateKeyAsync(ResolvedDatabaseRoute route, ServiceClientPlacement placement,
            ServiceClientKeyRegistration registration, byte[] publicKeyDer, CancellationToken cancellationToken);

        Task<long> TransitionKeyAsync(ResolvedDatabaseRoute route, ServiceClientPlacement placement, Guid keyId,
            ServiceClientKeyStatus expectedStatus, ServiceClientKeyStatus nextStatus, long expectedVersion,
            CancellationToken cancellationToken);
    }
}
