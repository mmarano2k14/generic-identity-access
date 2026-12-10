using IdentityAccess.Application.Authentication;
using IdentityAccess.Application.Routing;
using IdentityAccess.Application.Storage;
using IdentityAccess.Domain;

namespace IdentityAccess.Api.Security
{
    /// <summary>
    /// Internal administration of pre-reserved service client placements and public-key metadata.
    /// Not registered in production DI. Does not publish inventory or authenticate a workload.
    /// </summary>
    internal sealed class ServiceClientAdministrationOperations(
        ServicePrincipalAdministrationGuard guard,
        IServiceClientPlacementRegistry placements,
        IServicePrincipalDirectoryStore principals,
        IServiceClientDirectoryStore directory,
        IServiceClientPublicKeyValidator publicKeys)
    {
        public ValueTask<(AdministrationAccessResult Access, VersionedRecord<ServiceClientRegistration>? Value)> GetClientAsync(
            HttpContext httpContext, string clientId, CancellationToken cancellationToken) =>
            guard.ExecuteClientReadAsync<VersionedRecord<ServiceClientRegistration>>(httpContext,
                async (route, token) =>
                {
                    var placement = FindPlacement(route, clientId);
                    return placement is null ? null : await ReadClientAsync(route, placement, token).ConfigureAwait(false);
                }, cancellationToken);

        public ValueTask<(AdministrationAccessResult Access, VersionedRecord<ServiceClientKeyRegistration>? Value)> GetKeyAsync(
            HttpContext httpContext, string clientId, Guid keyId, CancellationToken cancellationToken) =>
            guard.ExecuteKeyReadAsync<VersionedRecord<ServiceClientKeyRegistration>>(httpContext,
                async (route, token) =>
                {
                    var placement = FindPlacement(route, clientId);
                    if (placement is null) return null;
                    return await ReadKeyAsync(route, placement, keyId, token).ConfigureAwait(false);
                }, cancellationToken);

        public ValueTask<(AdministrationAccessResult Access, VersionedRecord<ServiceClientRegistration>? Value)> RegisterClientAsync(
            HttpContext httpContext, string clientId, CancellationToken cancellationToken) =>
            RequireMutationTargetAsync(guard.ExecuteClientWriteAsync<VersionedRecord<ServiceClientRegistration>>(httpContext,
                async (route, token) =>
                {
                    var placement = FindPlacement(route, clientId);
                    if (placement is null || !await IsActivePrincipalAsync(route, placement, token).ConfigureAwait(false))
                        return null;
                    var version = await directory.CreateClientAsync(route, placement, token).ConfigureAwait(false);
                    return new VersionedRecord<ServiceClientRegistration>(new ServiceClientRegistration(
                        placement.RegistrationId, placement.Principal, placement.Application), version);
                }, cancellationToken));

        public ValueTask<(AdministrationAccessResult Access, VersionedRecord<ServiceClientRegistration>? Value)> TransitionClientAsync(
            HttpContext httpContext, string clientId, ServiceClientStatus expectedStatus, ServiceClientStatus nextStatus,
            long expectedVersion, CancellationToken cancellationToken) =>
            RequireMutationTargetAsync(guard.ExecuteClientWriteAsync<VersionedRecord<ServiceClientRegistration>>(httpContext,
                async (route, token) =>
                {
                    var placement = FindPlacement(route, clientId);
                    if (placement is null) return null;
                    if (nextStatus == ServiceClientStatus.Active &&
                        !await IsActivePrincipalAsync(route, placement, token).ConfigureAwait(false))
                        return null;
                    var version = await directory.TransitionClientAsync(route, placement, expectedStatus,
                        nextStatus, expectedVersion, token).ConfigureAwait(false);
                    return new VersionedRecord<ServiceClientRegistration>(new ServiceClientRegistration(
                        placement.RegistrationId, placement.Principal, placement.Application, nextStatus), version);
                }, cancellationToken));

        public ValueTask<(AdministrationAccessResult Access, VersionedRecord<ServiceClientKeyRegistration>? Value)> RegisterKeyAsync(
            HttpContext httpContext, string clientId, byte[] publicKeyDer, DateTimeOffset notBefore,
            DateTimeOffset expiresAt, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(publicKeyDer);
            if (publicKeyDer.Length is < 1 or > 1024)
                throw new ArgumentException("Invalid public verification material length.", nameof(publicKeyDer));

            var material = (byte[])publicKeyDer.Clone();
            return RequireMutationTargetAsync(guard.ExecuteKeyWriteAsync<VersionedRecord<ServiceClientKeyRegistration>>(httpContext,
                async (route, token) =>
                {
                    var placement = FindPlacement(route, clientId);
                    if (placement is null || !await IsActivePrincipalAsync(route, placement, token).ConfigureAwait(false))
                        return null;

                    var client = await ReadClientAsync(route, placement, token).ConfigureAwait(false);
                    if (client is null || client.Value.Status is not (ServiceClientStatus.Pending or ServiceClientStatus.Active))
                        return null;

                    var registration = new ServiceClientKeyRegistration(placement.RegistrationId, placement.Principal,
                        placement.Application, Guid.NewGuid(), publicKeys.ValidateAndGetFingerprint(material),
                        notBefore, expiresAt);
                    var version = await directory.CreateKeyAsync(route, placement, registration, material, token)
                        .ConfigureAwait(false);
                    return new VersionedRecord<ServiceClientKeyRegistration>(registration, version);
                }, cancellationToken));
        }

        public ValueTask<(AdministrationAccessResult Access, VersionedRecord<ServiceClientKeyRegistration>? Value)> TransitionKeyAsync(
            HttpContext httpContext, string clientId, Guid keyId, ServiceClientKeyStatus expectedStatus,
            ServiceClientKeyStatus nextStatus, long expectedVersion, CancellationToken cancellationToken) =>
            RequireMutationTargetAsync(guard.ExecuteKeyWriteAsync<VersionedRecord<ServiceClientKeyRegistration>>(httpContext,
                async (route, token) =>
                {
                    var placement = FindPlacement(route, clientId);
                    if (placement is null) return null;
                    if (nextStatus == ServiceClientKeyStatus.Active)
                    {
                        if (!await IsActivePrincipalAsync(route, placement, token).ConfigureAwait(false))
                            return null;
                        var client = await ReadClientAsync(route, placement, token).ConfigureAwait(false);
                        if (client is null || client.Value.Status != ServiceClientStatus.Active)
                            return null;
                    }

                    var key = await ReadKeyAsync(route, placement, keyId, token).ConfigureAwait(false);
                    if (key is null) return null;
                    var observed = key.Value;
                    var version = await directory.TransitionKeyAsync(route, placement, keyId, expectedStatus,
                        nextStatus, expectedVersion, token).ConfigureAwait(false);
                    var registration = new ServiceClientKeyRegistration(placement.RegistrationId, placement.Principal,
                        placement.Application, keyId, observed.PublicKeySha256, observed.NotBefore, observed.ExpiresAt, nextStatus);
                    return new VersionedRecord<ServiceClientKeyRegistration>(registration, version);
                }, cancellationToken));

        private ServiceClientPlacement? FindPlacement(ResolvedDatabaseRoute route, string clientId)
        {
            if (!placements.TryGet(clientId, out var placement))
                return null;
            if (!string.Equals(clientId, placement.ClientId, StringComparison.Ordinal))
                throw new InvalidOperationException("Service client inventory provenance mismatch.");
            return placement.Principal.IdentityScopeId == route.Request.IdentityScopeId &&
                placement.Application == route.Request.Application ? placement : null;
        }

        private async Task<bool> IsActivePrincipalAsync(ResolvedDatabaseRoute route, ServiceClientPlacement placement,
            CancellationToken token)
        {
            var principal = await principals.GetAsync(route, placement.Principal, token).ConfigureAwait(false);
            return principal is not null && principal.Value.Reference == placement.Principal &&
                principal.Value.Application == placement.Application &&
                principal.Value.Status == ServicePrincipalStatus.Active;
        }

        private async Task<VersionedRecord<ServiceClientRegistration>?> ReadClientAsync(ResolvedDatabaseRoute route,
            ServiceClientPlacement placement, CancellationToken token)
        {
            var client = await directory.GetClientAsync(route, placement, token).ConfigureAwait(false);
            if (client is not null && (client.Value.RegistrationId != placement.RegistrationId ||
                client.Value.Principal != placement.Principal || client.Value.Application != placement.Application))
                throw new InvalidOperationException("Service client directory provenance mismatch.");
            return client;
        }

        private async Task<VersionedRecord<ServiceClientKeyRegistration>?> ReadKeyAsync(ResolvedDatabaseRoute route,
            ServiceClientPlacement placement, Guid keyId, CancellationToken token)
        {
            var key = await directory.GetKeyAsync(route, placement, keyId, token).ConfigureAwait(false);
            if (key is null) return null;
            var record = key.Value.Record;
            if (record.Value.KeyId != keyId || record.Value.ClientRegistrationId != placement.RegistrationId ||
                record.Value.Principal != placement.Principal || record.Value.Application != placement.Application)
                throw new InvalidOperationException("Service client key directory provenance mismatch.");
            return record;
        }

        private static async ValueTask<(AdministrationAccessResult Access, T? Value)> RequireMutationTargetAsync<T>(
            ValueTask<(AdministrationAccessResult Access, T? Value)> pending) where T : class
        {
            var result = await pending.ConfigureAwait(false);
            return result.Access.Decision == AdministrationAccessDecision.Allowed && result.Value is null
                ? (AdministrationAccessResult.Deny(AdministrationAccessFailureCode.AuthorizationTargetUnavailable), null)
                : result;
        }
    }
}
