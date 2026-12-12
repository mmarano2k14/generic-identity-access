using IdentityAccess.Application.Storage;
using IdentityAccess.Infrastructure.Authentication;

namespace IdentityAccess.Api.Security
{
    /// <summary>Opt-in local qualification endpoint for an exact deployment-owned mandate.
    /// The response is point-in-time evidence, never a reusable execution lease.</summary>
    internal static class ServiceOperationMandateHttpEndpoints
    {
        internal const string Route = "/api/v1/service-identity/mandates/{mandateId:guid}/{version:int}/check";

        internal static void Map(WebApplication app, ServiceIdentityHostRuntime runtime)
        {
            if (runtime.Mandates.Count == 0) return;
            var store = app.Services.GetRequiredService<IResourceScopeStore>();
            var clock = app.Services.GetRequiredService<TimeProvider>();
            app.MapPost(Route, (HttpContext http, Guid mandateId, int version, CancellationToken token) =>
                CheckAsync(http, mandateId, version, runtime, store, clock, token)).ExcludeFromDescription();
        }

        internal static bool IsHeadlessHttps(HttpRequest request) =>
            request.IsHttps && !request.QueryString.HasValue &&
            request.ContentLength is not > 0 &&
            !new[] { "Transfer-Encoding", "Content-Encoding", "Cookie", "Origin", "Referer",
                "Sec-Fetch-Site", "Sec-Fetch-Mode", "Sec-Fetch-Dest",
                "X-Identity-Access-Client", "X-Identity-Access-Session" }
                .Any(request.Headers.ContainsKey);

        private static async Task<IResult> CheckAsync(HttpContext http, Guid mandateId, int version,
            ServiceIdentityHostRuntime runtime, IResourceScopeStore store, TimeProvider clock,
            CancellationToken token)
        {
            ServiceIdentityHttpRequest.Protect(http);
            try
            {
                if (!IsHeadlessHttps(http.Request) ||
                    await http.Request.Body.ReadAsync(new byte[1].AsMemory(), token).ConfigureAwait(false) != 0)
                    return Error(400, "invalid_request");

                var headers = http.Request.Headers["Authorization"];
                if (headers.Count != 1 || headers[0] is not { } value ||
                    !value.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
                    return Error(401, "invalid_token");
                var bearer = value["Bearer ".Length..];
                if (bearer.Length != CryptographicServiceAccessTokenService.WireLength || bearer.Any(char.IsWhiteSpace))
                    return Error(401, "invalid_token");

                if (!runtime.Mandates.TryGetValue(mandateId, out var template))
                    return Error(403, "mandate_denied");
                var mandate = template;
                Func<AuthenticatedServiceTokenContext, CancellationToken, Task<bool>>? confirm = null;
                if (runtime.Registry is { } registry)
                {
                    // Only the real authenticated actor supplies the resolved route. A URL ID never selects a database.
                    var authenticated = await runtime.Authentication.TryAuthenticateAsync(bearer, token).ConfigureAwait(false);
                    if (authenticated is null) return Error(401, "invalid_token");
                    if (!template.MatchesActor(authenticated, template.Operation))
                        return Error(403, "mandate_denied");
                    var resolved = await registry.ResolveAsync(authenticated.Route, template, version, token).ConfigureAwait(false);
                    if (resolved is null) return Error(403, "mandate_denied");
                    mandate = resolved.Mandate;
                    confirm = (actor, ct) =>
                        actor.TokenId == authenticated.TokenId && ReferenceEquals(actor.Route, authenticated.Route) &&
                        resolved.Mandate.MatchesActor(actor, template.Operation)
                            ? registry.ConfirmAsync(actor.Route, template, resolved, ct)
                            : Task.FromResult(false);
                }
                else if (version != mandate.Version)
                    return Error(403, "mandate_denied");

                var result = await runtime.Authorization.AuthorizeMandateAsync(bearer, mandate, store, clock, token, confirm)
                    .ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                if (result.Decision == ServiceOperationAuthorizationDecision.Unauthenticated)
                    return Error(401, "invalid_token");
                if (result.Decision == ServiceOperationAuthorizationDecision.Denied)
                    return Error(403, "mandate_denied");
                if (result.Decision != ServiceOperationAuthorizationDecision.Allowed || result.Admission is not { } admission)
                    return Error(503, "temporarily_unavailable");

                var actor = admission.Actor;
                var checkedAt = clock.GetUtcNow();
                if (checkedAt >= actor.Registration.ExpiresAt)
                    return Error(401, "invalid_token");
                if (!mandate.IsCurrent(checkedAt))
                    return Error(403, "mandate_denied");

                // Explicit metadata projection. Do not serialize internal admission, route or bearer.
                return Results.Json(new
                {
                    kind = "SERVICE_OPERATION_CHECK_V1",
                    decision = "allowed",
                    mandateId = mandate.MandateId,
                    mandateVersion = mandate.Version,
                    operationKey = admission.OperationKey,
                    auditEventId = admission.AuditEventId,
                    identityScopeId = actor.Principal.IdentityScopeId,
                    servicePrincipalId = actor.Principal.ServicePrincipalId,
                    applicationKey = actor.Application.Value,
                    clientId = actor.Registration.Placement.ClientId,
                    tokenId = actor.TokenId,
                    tenantId = mandate.Target.Tenant.TenantId,
                    resourceScopeId = mandate.Target.ResourceScopeId,
                    scopeType = mandate.ScopeType.Value,
                    externalResourceId = mandate.ExternalResourceId,
                    modelVersion = mandate.Operation.Model.Version,
                    checkedAt,
                    tokenExpiresAt = actor.Registration.ExpiresAt,
                    mandateExpiresAt = mandate.ExpiresAt
                });
            }
            catch (OperationCanceledException) { throw; }
            catch { return Error(503, "temporarily_unavailable"); }
        }

        private static IResult Error(int status, string code) => Results.Json(new { error = code }, statusCode: status);
    }
}
