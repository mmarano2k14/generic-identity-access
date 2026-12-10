using System.Net;
using IdentityAccess.Infrastructure.Authentication;

namespace IdentityAccess.Api.Security
{
    /// <summary>
    /// Separate confidential-service token transport. No human OIDC grant, session,
    /// refresh-token or discovery change. The returned identity is not an authorization grant.
    /// </summary>
    internal static class ServiceTokenHttpEndpoints
    {
        internal const string TokenPath = "/connect/service-token";
        internal const string SessionPath = "/api/v1/service-identity/session";
        internal const string AssertionType = "urn:ietf:params:oauth:client-assertion-type:jwt-bearer";

        internal static void Map(WebApplication app, ServiceIdentityHostRuntime runtime, TimeProvider clock)
        {
            app.MapPost(TokenPath, (HttpContext http, CancellationToken token) =>
                IssueAsync(http, runtime.Authentication, clock, token));
            app.MapGet(SessionPath, (HttpContext http, CancellationToken token) =>
                ValidateAsync(http, runtime.Authentication, token));
        }

        internal static async Task<IResult> IssueAsync(HttpContext http, ServiceAccessTokenService authentication,
            TimeProvider clock, CancellationToken token)
        {
            ServiceIdentityHttpRequest.Protect(http);
            if (!http.Request.IsHttps || HasBrowserOrMixedCredentials(http.Request) ||
                http.Request.Headers.ContainsKey("Authorization") ||
                !ServiceIdentityHttpRequest.HasMediaType(http.Request, "application/x-www-form-urlencoded"))
                return Error(400, "invalid_request");

            Dictionary<string, string> parameters;
            try
            {
                parameters = ParseForm(await ServiceIdentityHttpRequest.ReadBodyAsync(http.Request, token)
                    .ConfigureAwait(false));
            }
            catch (ArgumentException)
            {
                return Error(400, "invalid_request");
            }
            catch (IOException)
            {
                return Error(400, "invalid_request");
            }

            if (parameters["grant_type"] != "client_credentials" ||
                parameters["client_assertion_type"] != AssertionType ||
                parameters["client_id"].Length != 36 ||
                parameters["client_assertion"].Length > RsaServiceClientAssertionVerifier.MaximumAssertionLength)
                return Error(400, "invalid_request");

            try
            {
                var issued = await authentication.TryIssueAsync(parameters["client_id"],
                    parameters["client_assertion"], token).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                if (issued is null)
                    return Error(401, "invalid_client");
                var seconds = (int)Math.Floor((issued.ExpiresAt - clock.GetUtcNow()).TotalSeconds);
                if (seconds is < 1 or > 300)
                    return Error(401, "invalid_client");
                return Results.Json(new
                {
                    access_token = issued.RevealBearer(),
                    token_type = "Bearer",
                    expires_in = seconds,
                    token_id = issued.TokenId,
                    expires_at = issued.ExpiresAt
                });
            }
            catch (OperationCanceledException) { throw; }
            catch
            {
                // No provider exception, assertion, bearer or database details reach the response.
                // Never retry an uncertain issuance outcome automatically.
                return Error(503, "temporarily_unavailable");
            }
        }

        internal static async Task<IResult> ValidateAsync(HttpContext http, ServiceAccessTokenService authentication,
            CancellationToken token)
        {
            ServiceIdentityHttpRequest.Protect(http);
            var headers = http.Request.Headers["Authorization"];
            if (!http.Request.IsHttps || HasBrowserOrMixedCredentials(http.Request) ||
                http.Request.ContentLength is > 0 || http.Request.Headers.ContainsKey("Transfer-Encoding"))
                return Error(400, "invalid_request");
            if (headers.Count != 1 || headers[0] is not { } authorization ||
                !authorization.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
                return Error(401, "invalid_token");
            var bearer = authorization["Bearer ".Length..];
            if (bearer.Length != CryptographicServiceAccessTokenService.WireLength || bearer.Any(char.IsWhiteSpace))
                return Error(401, "invalid_token");

            try
            {
                var actor = await authentication.TryAuthenticateAsync(bearer, token).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                if (actor is null)
                    return Error(401, "invalid_token");
                return Results.Json(new
                {
                    tokenId = actor.TokenId,
                    identityScopeId = actor.Principal.IdentityScopeId,
                    servicePrincipalId = actor.Principal.ServicePrincipalId,
                    applicationKey = actor.Application.Value,
                    clientId = actor.Registration.Placement.ClientId,
                    expiresAt = actor.Registration.ExpiresAt,
                    validatedAt = actor.ValidatedAt
                });
            }
            catch (OperationCanceledException) { throw; }
            catch { return Error(503, "temporarily_unavailable"); }
        }

        private static bool HasBrowserOrMixedCredentials(HttpRequest request) =>
            request.QueryString.HasValue || request.Headers.ContainsKey("Cookie") ||
            request.Headers.ContainsKey("Origin") || request.Headers.ContainsKey("Sec-Fetch-Site") ||
            request.Headers.ContainsKey("X-Identity-Access-Client") ||
            request.Headers.ContainsKey("X-Identity-Access-Session");

        internal static Dictionary<string, string> ParseForm(string body)
        {
            var result = new Dictionary<string, string>(StringComparer.Ordinal);
            var allowed = new[] { "grant_type", "client_id", "client_assertion_type", "client_assertion" };
            foreach (var pair in body.Split('&'))
            {
                var separator = pair.IndexOf('=');
                if (separator <= 0)
                    throw new ArgumentException("Invalid service token form.");
                var name = WebUtility.UrlDecode(pair[..separator]) ?? string.Empty;
                var value = WebUtility.UrlDecode(pair[(separator + 1)..]) ?? string.Empty;
                if (!allowed.Contains(name, StringComparer.Ordinal) || string.IsNullOrEmpty(value) ||
                    value.Any(char.IsWhiteSpace) || value.Any(char.IsControl) || !result.TryAdd(name, value))
                    throw new ArgumentException("Invalid service token form.");
            }
            if (result.Count != allowed.Length)
                throw new ArgumentException("Invalid service token form.");
            return result;
        }

        private static IResult Error(int status, string code) =>
            Results.Json(new { error = code }, statusCode: status);
    }
}
