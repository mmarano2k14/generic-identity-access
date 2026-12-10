using IdentityAccess.Application.Routing;
using IdentityAccess.Application.Storage;
using IdentityAccess.Authorization;
using IdentityAccess.Domain;

namespace IdentityAccess.Api.Security
{
    /// <summary>
    /// Candidate admission gate for service-directory administration by an authenticated human.
    /// It does not issue a service context, mutate the directory or register a new endpoint.
    /// The model reference and fingerprint must come from trusted host configuration.
    /// </summary>
    internal sealed class ServicePrincipalAdministrationGuard(
        IAdministrationRequestContextResolver contextResolver,
        IIdentityScopeAuthorizationService scopeAuthorization,
        IDatabaseRouteResolver routeResolver,
        IApplicationSecurityCatalogStore catalogs,
        AdministrationAuthorizationOptions options,
        ApplicationSecurityModelReference modelPin,
        string manifestSha256,
        TimeProvider clock)
    {
        internal const string Feature = "service-principal";

        /// <summary>Checks the exact read capability.</summary>
        public ValueTask<AdministrationAccessResult> AuthorizeReadAsync(HttpContext httpContext,
            CancellationToken cancellationToken) =>
            AuthorizeAsync(httpContext, IdentityAccessAdministrationCapabilities.Read, cancellationToken);

        /// <summary>Checks the exact write capability for registration or lifecycle management.</summary>
        public ValueTask<AdministrationAccessResult> AuthorizeWriteAsync(HttpContext httpContext,
            CancellationToken cancellationToken) =>
            AuthorizeAsync(httpContext, IdentityAccessAdministrationCapabilities.Write, cancellationToken);

        private async ValueTask<AdministrationAccessResult> AuthorizeAsync(HttpContext httpContext, string action,
            CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(httpContext);
            cancellationToken.ThrowIfCancellationRequested();

            AdministrationAuthenticationResult authentication;
            try
            {
                authentication = await contextResolver.ResolveAsync(httpContext, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { throw; }
            catch
            {
                return AdministrationAccessResult.Unavailable(AdministrationAccessFailureCode.AuthenticationUnavailable);
            }

            if (authentication.Decision == AdministrationAuthenticationDecision.Unavailable)
                return AdministrationAccessResult.Unavailable(AdministrationAccessFailureCode.AuthenticationUnavailable);
            if (authentication.Decision != AdministrationAuthenticationDecision.Authenticated ||
                authentication.Context is null || authentication.Context.ExpiresAt <= clock.GetUtcNow())
                return AdministrationAccessResult.Unauthenticated(AdministrationAccessFailureCode.AuthenticationRequired);

            var context = authentication.Context;
            // Directory registration is identity-scope administration, never tenant-local authority.
            if (!httpContext.Request.RouteValues.ContainsKey("identityScopeId") ||
                !httpContext.Request.RouteValues.ContainsKey("applicationKey") ||
                httpContext.Request.RouteValues.ContainsKey("tenantId") ||
                !AdministrationRequestBoundary.Matches(httpContext, context) ||
                context.Subject.IdentityScopeId != modelPin.IdentityScopeId ||
                context.Application != modelPin.Application)
                return AdministrationAccessResult.Deny(AdministrationAccessFailureCode.AuthenticationContextMismatch);

            var capability = new CapabilityKey(IdentityAccessAdministrationCapabilities.Resource, Feature, action);
            try
            {
                if (manifestSha256 is null || manifestSha256.Length != 64 ||
                    manifestSha256.Any(c => !((c >= '0' && c <= '9') || (c >= 'a' && c <= 'f'))))
                    return AdministrationAccessResult.Unavailable(AdministrationAccessFailureCode.AuthorizationTargetUnavailable);

                var request = new DatabaseRouteRequest(context.Application, context.Subject.IdentityScopeId);
                var route = await routeResolver.ResolveAsync(request, cancellationToken).ConfigureAwait(false);
                if (route.Request != request)
                    return AdministrationAccessResult.Unavailable(AdministrationAccessFailureCode.AuthorizationTargetUnavailable);

                var registered = await catalogs.GetAsync(route, modelPin, cancellationToken).ConfigureAwait(false);
                if (registered is null || registered.Reference != modelPin ||
                    !string.Equals(registered.ManifestSha256, manifestSha256, StringComparison.Ordinal) ||
                    !string.Equals(registered.Manifest.RbacProject, options.RbacProject, StringComparison.Ordinal) ||
                    !registered.Manifest.RbacNamespaces.Contains(options.RbacNamespace, StringComparer.Ordinal))
                    return AdministrationAccessResult.Unavailable(AdministrationAccessFailureCode.AuthorizationTargetUnavailable);

                if (!registered.Capabilities.Any(c => c.Model == modelPin && c.Key == capability))
                    return AdministrationAccessResult.Deny();

                var result = await scopeAuthorization.AuthorizeAsync(new IdentityScopeAuthorizationRequest(
                    context.Subject.IdentityScopeId, context.Subject, context.Application,
                    options.RbacProject, options.RbacNamespace, capability), cancellationToken).ConfigureAwait(false);

                if (context.ExpiresAt <= clock.GetUtcNow())
                    return AdministrationAccessResult.Unauthenticated(AdministrationAccessFailureCode.AuthenticationRequired);

                if (result.Decision == IdentityAuthorizationDecision.Allowed)
                {
                    AdministrationAuditActivityContext.Apply(context);
                    return AdministrationAccessResult.Allow();
                }

                return result.Decision == IdentityAuthorizationDecision.Denied
                    ? AdministrationAccessResult.Deny()
                    : AdministrationAccessResult.Unavailable(AdministrationAccessFailureCode.AuthorizationTechnicalFailure);
            }
            catch (OperationCanceledException) { throw; }
            catch
            {
                return AdministrationAccessResult.Unavailable(AdministrationAccessFailureCode.AuthorizationTechnicalFailure);
            }
        }
    }
}
