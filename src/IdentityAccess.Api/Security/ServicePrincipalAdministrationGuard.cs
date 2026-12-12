using System.Diagnostics;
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
        IRouteBoundIdentityScopeAuthorizationService scopeAuthorization,
        IDatabaseRouteResolver routeResolver,
        IApplicationSecurityCatalogStore catalogs,
        AdministrationAuthorizationOptions options,
        ApplicationSecurityModelReference modelPin,
        string manifestSha256,
        TimeProvider clock)
    {
        internal const string Feature = "service-principal";
        internal const string ClientFeature = "service-client";
        internal const string KeyFeature = "service-client-key";
        internal const string AssignmentFeature = "service-policy-assignment";
        internal const string TokenFeature = "service-access-token";
        internal const string MandateFeature = "service-operation-mandate";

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
            var admitted = await CheckAsync(httpContext, Feature, action, cancellationToken).ConfigureAwait(false);
            return admitted.Access;
        }

        internal ValueTask<(AdministrationAccessResult Access, T? Value)> ExecuteReadAsync<T>(
            HttpContext httpContext, Func<ResolvedDatabaseRoute, CancellationToken, Task<T?>> operation,
            CancellationToken cancellationToken) where T : class =>
            ExecuteAsync(httpContext, Feature, IdentityAccessAdministrationCapabilities.Read, operation, cancellationToken);

        internal ValueTask<(AdministrationAccessResult Access, T? Value)> ExecuteWriteAsync<T>(
            HttpContext httpContext, Func<ResolvedDatabaseRoute, CancellationToken, Task<T?>> operation,
            CancellationToken cancellationToken) where T : class =>
            ExecuteAsync(httpContext, Feature, IdentityAccessAdministrationCapabilities.Write, operation, cancellationToken);

        internal ValueTask<(AdministrationAccessResult Access, T? Value)> ExecuteClientReadAsync<T>(
            HttpContext httpContext, Func<ResolvedDatabaseRoute, CancellationToken, Task<T?>> operation,
            CancellationToken cancellationToken) where T : class =>
            ExecuteAsync(httpContext, ClientFeature, IdentityAccessAdministrationCapabilities.Read, operation, cancellationToken);

        internal ValueTask<(AdministrationAccessResult Access, T? Value)> ExecuteClientWriteAsync<T>(
            HttpContext httpContext, Func<ResolvedDatabaseRoute, CancellationToken, Task<T?>> operation,
            CancellationToken cancellationToken) where T : class =>
            ExecuteAsync(httpContext, ClientFeature, IdentityAccessAdministrationCapabilities.Write, operation, cancellationToken);

        internal ValueTask<(AdministrationAccessResult Access, T? Value)> ExecuteKeyReadAsync<T>(
            HttpContext httpContext, Func<ResolvedDatabaseRoute, CancellationToken, Task<T?>> operation,
            CancellationToken cancellationToken) where T : class =>
            ExecuteAsync(httpContext, KeyFeature, IdentityAccessAdministrationCapabilities.Read, operation, cancellationToken);

        internal ValueTask<(AdministrationAccessResult Access, T? Value)> ExecuteKeyWriteAsync<T>(
            HttpContext httpContext, Func<ResolvedDatabaseRoute, CancellationToken, Task<T?>> operation,
            CancellationToken cancellationToken) where T : class =>
            ExecuteAsync(httpContext, KeyFeature, IdentityAccessAdministrationCapabilities.Write, operation, cancellationToken);

        internal ValueTask<(AdministrationAccessResult Access, T? Value)> ExecuteAssignmentReadAsync<T>(
            HttpContext httpContext, Func<ResolvedDatabaseRoute, CancellationToken, Task<T?>> operation,
            CancellationToken cancellationToken) where T : class =>
            ExecuteAsync(httpContext, AssignmentFeature, IdentityAccessAdministrationCapabilities.Read, operation, cancellationToken);

        internal ValueTask<(AdministrationAccessResult Access, T? Value)> ExecuteAssignmentWriteAsync<T>(
            HttpContext httpContext, Func<ResolvedDatabaseRoute, CancellationToken, Task<T?>> operation,
            CancellationToken cancellationToken) where T : class =>
            ExecuteAsync(httpContext, AssignmentFeature, IdentityAccessAdministrationCapabilities.Write, operation, cancellationToken);

        internal ValueTask<(AdministrationAccessResult Access, T? Value)> ExecuteTokenReadAsync<T>(
            HttpContext httpContext, Func<ResolvedDatabaseRoute, CancellationToken, Task<T?>> operation,
            CancellationToken cancellationToken) where T : class =>
            ExecuteAsync(httpContext, TokenFeature, IdentityAccessAdministrationCapabilities.Read, operation, cancellationToken);

        internal ValueTask<(AdministrationAccessResult Access, T? Value)> ExecuteTokenWriteAsync<T>(
            HttpContext httpContext, Func<ResolvedDatabaseRoute, AdministrationRequestContext, CancellationToken, Task<T?>> operation,
            CancellationToken cancellationToken) where T : class =>
            ExecuteWithContextAsync(httpContext, TokenFeature, IdentityAccessAdministrationCapabilities.Write, operation, cancellationToken);

        internal ValueTask<(AdministrationAccessResult Access, T? Value)> ExecuteMandateReadAsync<T>(
            HttpContext httpContext, Func<ResolvedDatabaseRoute, CancellationToken, Task<T?>> operation,
            CancellationToken cancellationToken) where T : class =>
            ExecuteAsync(httpContext, MandateFeature, IdentityAccessAdministrationCapabilities.Read, operation, cancellationToken);

        internal ValueTask<(AdministrationAccessResult Access, T? Value)> ExecuteMandateWriteAsync<T>(
            HttpContext httpContext, Func<ResolvedDatabaseRoute, AdministrationRequestContext, CancellationToken, Task<T?>> operation,
            CancellationToken cancellationToken) where T : class =>
            ExecuteWithContextAsync(httpContext, MandateFeature, IdentityAccessAdministrationCapabilities.Write, operation, cancellationToken);

        private ValueTask<(AdministrationAccessResult Access, T? Value)> ExecuteAsync<T>(
            HttpContext httpContext, string feature, string action,
            Func<ResolvedDatabaseRoute, CancellationToken, Task<T?>> operation,
            CancellationToken cancellationToken) where T : class
        {
            ArgumentNullException.ThrowIfNull(operation);
            return ExecuteWithContextAsync<T>(httpContext, feature, action,
                (route, _, token) => operation(route, token), cancellationToken);
        }

        private async ValueTask<(AdministrationAccessResult Access, T? Value)> ExecuteWithContextAsync<T>(
            HttpContext httpContext, string feature, string action,
            Func<ResolvedDatabaseRoute, AdministrationRequestContext, CancellationToken, Task<T?>> operation,
            CancellationToken cancellationToken) where T : class
        {
            ArgumentNullException.ThrowIfNull(operation);
            var admitted = await CheckAsync(httpContext, feature, action, cancellationToken).ConfigureAwait(false);
            if (admitted.Access.Decision != AdministrationAccessDecision.Allowed ||
                admitted.Route is null || admitted.Context is null)
                return (admitted.Access, null);

            cancellationToken.ThrowIfCancellationRequested();
            if (admitted.Context.ExpiresAt <= clock.GetUtcNow())
                return (AdministrationAccessResult.Unauthenticated(AdministrationAccessFailureCode.AuthenticationRequired), null);

            if (action == IdentityAccessAdministrationCapabilities.Write && Activity.Current is null)
                return (AdministrationAccessResult.Unavailable(AdministrationAccessFailureCode.AuthorizationUnavailable), null);

            AdministrationAuditActivityContext.Apply(admitted.Context);
            // No catch around the actual operation: a concurrency/storage failure is not an authorization decision.
            return (admitted.Access, await operation(admitted.Route, admitted.Context, cancellationToken).ConfigureAwait(false));
        }

        private static (AdministrationAccessResult Access, ResolvedDatabaseRoute? Route, AdministrationRequestContext? Context)
            Refused(AdministrationAccessResult access) => (access, null, null);

        private async ValueTask<(AdministrationAccessResult Access, ResolvedDatabaseRoute? Route, AdministrationRequestContext? Context)>
            CheckAsync(HttpContext httpContext, string feature, string action, CancellationToken cancellationToken)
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
                return Refused(AdministrationAccessResult.Unavailable(AdministrationAccessFailureCode.AuthenticationUnavailable));
            }

            if (authentication.Decision == AdministrationAuthenticationDecision.Unavailable)
                return Refused(AdministrationAccessResult.Unavailable(AdministrationAccessFailureCode.AuthenticationUnavailable));
            if (authentication.Decision != AdministrationAuthenticationDecision.Authenticated ||
                authentication.Context is null || authentication.Context.ExpiresAt <= clock.GetUtcNow())
                return Refused(AdministrationAccessResult.Unauthenticated(AdministrationAccessFailureCode.AuthenticationRequired));

            var context = authentication.Context;
            // Directory registration is identity-scope administration, never tenant-local authority.
            if (!httpContext.Request.RouteValues.ContainsKey("identityScopeId") ||
                !httpContext.Request.RouteValues.ContainsKey("applicationKey") ||
                httpContext.Request.RouteValues.ContainsKey("tenantId") ||
                !AdministrationRequestBoundary.Matches(httpContext, context) ||
                context.Subject.IdentityScopeId != modelPin.IdentityScopeId ||
                context.Application != modelPin.Application)
                return Refused(AdministrationAccessResult.Deny(AdministrationAccessFailureCode.AuthenticationContextMismatch));

            var capability = new CapabilityKey(IdentityAccessAdministrationCapabilities.Resource, feature, action);
            try
            {
                if (manifestSha256 is null || manifestSha256.Length != 64 ||
                    manifestSha256.Any(c => !((c >= '0' && c <= '9') || (c >= 'a' && c <= 'f'))))
                    return Refused(AdministrationAccessResult.Unavailable(AdministrationAccessFailureCode.AuthorizationTargetUnavailable));

                var request = new DatabaseRouteRequest(context.Application, context.Subject.IdentityScopeId);
                var route = await routeResolver.ResolveAsync(request, cancellationToken).ConfigureAwait(false);
                if (route.Request != request)
                    return Refused(AdministrationAccessResult.Unavailable(AdministrationAccessFailureCode.AuthorizationTargetUnavailable));

                var registered = await catalogs.GetAsync(route, modelPin, cancellationToken).ConfigureAwait(false);
                if (registered is null || registered.Reference != modelPin ||
                    !string.Equals(registered.ManifestSha256, manifestSha256, StringComparison.Ordinal) ||
                    !string.Equals(registered.Manifest.RbacProject, options.RbacProject, StringComparison.Ordinal) ||
                    !registered.Manifest.RbacNamespaces.Contains(options.RbacNamespace, StringComparer.Ordinal))
                    return Refused(AdministrationAccessResult.Unavailable(AdministrationAccessFailureCode.AuthorizationTargetUnavailable));

                if (!registered.Capabilities.Any(c => c.Model == modelPin && c.Key == capability))
                    return Refused(AdministrationAccessResult.Deny());

                var result = await scopeAuthorization.AuthorizeOnRouteAsync(new IdentityScopeAuthorizationRequest(
                    context.Subject.IdentityScopeId, context.Subject, context.Application,
                    options.RbacProject, options.RbacNamespace, capability), route, cancellationToken).ConfigureAwait(false);

                if (context.ExpiresAt <= clock.GetUtcNow())
                    return Refused(AdministrationAccessResult.Unauthenticated(AdministrationAccessFailureCode.AuthenticationRequired));

                if (result.Decision == IdentityAuthorizationDecision.Allowed)
                {
                    AdministrationAuditActivityContext.Apply(context);
                    return (AdministrationAccessResult.Allow(), route, context);
                }

                return Refused(result.Decision == IdentityAuthorizationDecision.Denied
                    ? AdministrationAccessResult.Deny()
                    : AdministrationAccessResult.Unavailable(AdministrationAccessFailureCode.AuthorizationTechnicalFailure));
            }
            catch (OperationCanceledException) { throw; }
            catch
            {
                return Refused(AdministrationAccessResult.Unavailable(AdministrationAccessFailureCode.AuthorizationTechnicalFailure));
            }
        }
    }
}
