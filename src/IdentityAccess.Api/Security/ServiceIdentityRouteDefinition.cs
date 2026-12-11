using IdentityAccess.Application.Routing;
using IdentityAccess.Domain;

namespace IdentityAccess.Api.Security
{
    /// <summary>Explicit server-owned route, model pin and eligible operation inventory.</summary>
    internal sealed record ServiceIdentityRouteDefinition(
        ApplicationSecurityModelReference Model,
        string ManifestSha256,
        IReadOnlyList<ServiceOperationDefinition> Operations,
        AdministrationAuthorizationOptions? RouteAuthorization = null)
    {
        internal DatabaseRouteRequest Request => new(Model.Application, Model.IdentityScopeId);
    }
}
