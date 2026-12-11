using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using System.Text.RegularExpressions;
using IdentityAccess.Domain;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace IdentityAccess.Api.Security
{

    internal static class ExecutionAdmissionEndpoint
    {
        internal const string Route = "/api/v1/identity-scopes/{identityScopeId:guid}/tenants/{tenantId:guid}/applications/{applicationKey}/resource-scopes/{resourceScopeId:guid}/execution-admission";
        private const string Permission = "action-workbench/assets/execute-register-asset-identity";
        private const int MaxBytes = 8192;
        private static readonly string[] Fields = ["decisionKey", "executionPermission", "operationKey", "policyDigest", "previewHash"];

        // Mapped by the real Identity API. Missing enrollment OR issuer is closed.
        internal static void MapExecutionAdmission(this IEndpointRouteBuilder endpoints)
            => endpoints.MapPost(Route, (Func<HttpContext, Task<IResult>>)HandleAsync).ExcludeFromDescription();

        internal static bool IsHash(string? value) => value is not null && Regex.IsMatch(value, "\\A[a-f0-9]{64}\\z");
        private static bool Uuid(JsonElement e, out Guid id)
        {
            id = Guid.Empty;
            return e.ValueKind == JsonValueKind.String && Guid.TryParseExact(e.GetString(), "D", out id) &&
                id != Guid.Empty && e.GetString() == id.ToString("D");
        }
        private static bool SafeInt(JsonElement e) => e.ValueKind == JsonValueKind.Number &&
            e.TryGetInt64(out var number) && number > 0 && number <= 9007199254740991L &&
            e.GetRawText() == number.ToString(System.Globalization.CultureInfo.InvariantCulture);
        private static string Digest(object value) => Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(value))).ToLowerInvariant();

        internal static bool ValidQuery(JsonElement query, AdministrationRequestContext session, ResourceScopeReference target)
        {
            if (query.ValueKind != JsonValueKind.Object ||
                !query.EnumerateObject().Select(p => p.Name).OrderBy(p => p, StringComparer.Ordinal).SequenceEqual(Fields)) return false;
            var key = query.GetProperty("decisionKey");
            if (key.ValueKind != JsonValueKind.Array || key.GetArrayLength() != 14) return false;
            var parts = key.EnumerateArray().ToArray();
            for (var i = 0; i <= 6; i++) if (!Uuid(parts[i], out _)) return false;
            if (parts[0].GetGuid() != target.Tenant.TenantId || parts[2].GetGuid() != session.Subject.IdentityScopeId ||
                parts[3].GetGuid() != session.Subject.UserId || parts[4].GetGuid() != target.ResourceScopeId ||
                !SafeInt(parts[7]) || !SafeInt(parts[13])) return false;
            foreach (var i in new[] {8,9,10,11,12}) if (parts[i].ValueKind != JsonValueKind.String) return false;
            if (!IsHash(parts[8].GetString()) || !IsHash(parts[11].GetString()) || parts[9].GetString() != "assets" ||
                parts[12].GetString() != "register-asset-identity" ||
                !Regex.IsMatch(parts[10].GetString()!, "\\A[0-9A-Za-z.+-]{1,128}\\z")) return false;
            foreach (var name in new[] {"executionPermission", "operationKey", "policyDigest", "previewHash"})
                if (query.GetProperty(name).ValueKind != JsonValueKind.String) return false;
            return query.GetProperty("executionPermission").GetString() == Permission &&
                IsHash(query.GetProperty("policyDigest").GetString()) && IsHash(query.GetProperty("previewHash").GetString()) &&
                IsHash(query.GetProperty("operationKey").GetString()) &&
                query.GetProperty("operationKey").GetString() == Digest(new object[] {"canonical-command-operation-v1", key});
        }

        private static async Task<IResult> HandleAsync(HttpContext http)
        {
            http.Response.Headers.CacheControl = "no-store";
            http.Response.Headers["X-Content-Type-Options"] = "nosniff";
            try
            {
                var policy = http.RequestServices.GetService<ExecutionAdmissionIngressPolicy>();
                if (policy is null || !policy.AcceptsConnection(http)) return Results.StatusCode(404);
                var issuer = http.RequestServices.GetService<IExecutionAdmissionIssuer>();
                if (issuer is null) return Results.StatusCode(404);
                var resolver = http.RequestServices.GetService<IAdministrationRequestContextResolver>();
                if (resolver is null) return Results.StatusCode(503);
                var auth = await resolver.ResolveAsync(http, http.RequestAborted);
                var session = auth.Context;
                if (auth.Decision == AdministrationAuthenticationDecision.Unavailable) return Results.StatusCode(503);
                if (auth.Decision != AdministrationAuthenticationDecision.Authenticated || session is null) return Results.StatusCode(401);
                if (session.Application != policy.Application || session.Subject.IdentityScopeId != policy.IdentityScopeId ||
                    session.ClientId != policy.ClientId || session.AuthenticationContextKey != policy.AuthenticationContextKey ||
                    !AdministrationRequestBoundary.Matches(http, session) ||
                    !Guid.TryParse(Convert.ToString(http.Request.RouteValues["tenantId"], System.Globalization.CultureInfo.InvariantCulture), out var tenant) || tenant == Guid.Empty ||
                    !Guid.TryParse(Convert.ToString(http.Request.RouteValues["resourceScopeId"], System.Globalization.CultureInfo.InvariantCulture), out var resource) || resource == Guid.Empty)
                    return Results.StatusCode(403);
                var target = new ResourceScopeReference(new TenantReference(session.Subject.IdentityScopeId, tenant), session.Application, resource);
                var length = http.Request.ContentLength;
                if (http.Request.QueryString.HasValue || length is not > 0 or > MaxBytes ||
                    http.Request.Headers.ContainsKey("Transfer-Encoding") || http.Request.Headers.ContainsKey("Content-Encoding") ||
                    !string.Equals(http.Request.ContentType?.Split(';')[0].Trim(), "application/json", StringComparison.OrdinalIgnoreCase))
                    return Results.StatusCode(400);
                var bytes = new byte[(int)length.GetValueOrDefault()];
                await http.Request.Body.ReadExactlyAsync(bytes.AsMemory(), http.RequestAborted);
                using var doc = JsonDocument.Parse(bytes, new JsonDocumentOptions { MaxDepth = 6 });
                if (!ValidQuery(doc.RootElement, session, target)) return Results.StatusCode(403);
                async Task<bool> Reauthenticate(CancellationToken ct)
                {
                    if (!policy.AcceptsConnection(http)) return false;
                    var current = await resolver.ResolveAsync(http, ct);
                    return current.Decision == AdministrationAuthenticationDecision.Authenticated && current.Context == session;
                }
                var reply = await issuer.AdmitAsync(new(session, target, doc.RootElement.Clone(), Reauthenticate), http.RequestAborted);
                if (reply.Status == 200 && reply.Receipt is { } receipt && System.Text.Encoding.UTF8.GetByteCount(receipt) <= MaxBytes)
                {
                    using var body = JsonDocument.Parse(receipt, new JsonDocumentOptions { MaxDepth = 6 });
                    if (body.RootElement.ValueKind != JsonValueKind.Object || !body.RootElement.TryGetProperty("kind", out var kind) || kind.GetString() != "COMMITTED_EXECUTION_ADMISSION_V1") return Results.StatusCode(503);
                    return Results.Text(receipt, "application/json");
                }
                return Results.StatusCode(reply.Status is 400 or 401 or 403 or 404 or 409 or 410 or 503 ? reply.Status : 503);
            }
            catch (JsonException) { return Results.StatusCode(400); }
            catch (EndOfStreamException) { return Results.StatusCode(400); }
            catch (Exception) { return Results.StatusCode(503); }
        }
    }
}
