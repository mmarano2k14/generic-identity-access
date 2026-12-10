using IdentityAccess.Application.Routing;
using IdentityAccess.Application.Storage;
using IdentityAccess.Domain;

namespace IdentityAccess.Tests.Authorization
{
    internal sealed class ServicePrincipalTestCatalogStore(RegisteredApplicationSecurityModel? registered)
        : IApplicationSecurityCatalogStore
    {
        public ApplicationSecurityModelReference? RequestedModel { get; private set; }
        public ResolvedDatabaseRoute? Route { get; private set; }

        public Task<RegisteredApplicationSecurityModel?> GetAsync(ResolvedDatabaseRoute route,
            ApplicationSecurityModelReference model, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Route = route;
            RequestedModel = model;
            return Task.FromResult(registered);
        }

        public Task<IReadOnlyList<RegisteredApplicationSecurityModel>> ListAsync(ResolvedDatabaseRoute route,
            Guid identityScopeId, ApplicationKey application, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("Admission must never enumerate model versions.");

        public Task<RegisteredApplicationSecurityModel> RegisterAsync(ResolvedDatabaseRoute route,
            RegisteredApplicationSecurityModel model, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("Admission must never register a model.");
    }
}
