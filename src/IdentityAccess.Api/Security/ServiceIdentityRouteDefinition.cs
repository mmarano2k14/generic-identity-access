using IdentityAccess.Application.Routing;
using IdentityAccess.Domain;

namespace IdentityAccess.Api.Security
{
    /// <summary>Explicit server-owned route, model pin and eligible operation inventory.</summary>
    internal sealed record ServiceIdentityRouteDefinition(
        ApplicationSecurityModelReference Model,
        string ManifestSha256,
        IReadOnlyList<ServiceOperationDefinition> Operations,
        AdministrationAuthorizationOptions? RouteAuthorization = null,
        ApplicationSecurityModelReference? AdministrationModel = null,
        string? AdministrationManifestSha256 = null)
    {
        internal DatabaseRouteRequest Request => new(Model.Application, Model.IdentityScopeId);
        internal ApplicationSecurityModelReference AdministrationModelPin => AdministrationModel ?? Model;
        internal string AdministrationFingerprint => AdministrationManifestSha256 ?? ManifestSha256;
    }
}
