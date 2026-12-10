using IdentityAccess.Application.Storage;
using IdentityAccess.Domain;

namespace IdentityAccess.Api.Security
{
    /// <summary>
    /// Internal governed service directory operations. Not registered as an endpoint or in production DI.
    /// Each invocation obtains fresh admission and retains its route; no reusable authorization receipt.
    /// </summary>
    internal sealed class ServicePrincipalAdministrationOperations(
        ServicePrincipalAdministrationGuard guard, IServicePrincipalDirectoryStore directory)
    {
        public ValueTask<(AdministrationAccessResult Access, VersionedRecord<ServicePrincipal>? Value)> GetAsync(
            HttpContext httpContext, Guid principalId, CancellationToken cancellationToken) =>
            guard.ExecuteReadAsync<VersionedRecord<ServicePrincipal>>(httpContext,
                (route, token) => directory.GetAsync(route,
                    new ServicePrincipalReference(route.Request.IdentityScopeId, principalId), token),
                cancellationToken);

        public ValueTask<(AdministrationAccessResult Access, IReadOnlyList<VersionedRecord<ServicePrincipal>>? Value)> ListAsync(
            HttpContext httpContext, int offset, int limit, CancellationToken cancellationToken) =>
            guard.ExecuteReadAsync<IReadOnlyList<VersionedRecord<ServicePrincipal>>>(httpContext,
                async (route, token) => await directory.ListAsync(route, offset, limit, token).ConfigureAwait(false),
                cancellationToken);

        public ValueTask<(AdministrationAccessResult Access, VersionedRecord<ServicePrincipal>? Value)> RegisterAsync(
            HttpContext httpContext, string displayName, CancellationToken cancellationToken) =>
            guard.ExecuteWriteAsync<VersionedRecord<ServicePrincipal>>(httpContext,
                async (route, token) => await directory.CreateAsync(route,
                    new ServicePrincipal(new ServicePrincipalReference(route.Request.IdentityScopeId, Guid.NewGuid()),
                        route.Request.Application, displayName), token).ConfigureAwait(false),
                cancellationToken);

        public ValueTask<(AdministrationAccessResult Access, VersionedRecord<ServicePrincipal>? Value)> TransitionAsync(
            HttpContext httpContext, Guid principalId, ServicePrincipalStatus expectedStatus,
            ServicePrincipalStatus nextStatus, long expectedVersion, CancellationToken cancellationToken) =>
            guard.ExecuteWriteAsync<VersionedRecord<ServicePrincipal>>(httpContext,
                async (route, token) => await directory.TransitionAsync(route,
                    new ServicePrincipalReference(route.Request.IdentityScopeId, principalId), expectedStatus,
                    nextStatus, expectedVersion, token).ConfigureAwait(false),
                cancellationToken);
    }
}
