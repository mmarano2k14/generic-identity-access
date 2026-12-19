using IdentityAccess.Domain;
using IdentityAccess.Infrastructure.Authentication;

namespace IdentityAccess.Api.Security
{
    // One prepared policy may serve many concrete targets. Target metadata is never supplied by the request.
    internal sealed record ServiceMandateBinding(Guid PolicyId, ServiceMandatePolicy Policy,
        ResourceScopeReference Target, string ExternalId);

    internal sealed class EffectiveServiceMandateEndpoint
    {
        private const string Route = "/api/v2/service-identity/policies/{policyId:guid}/resources/{resourceId:guid}/check";
        private readonly Dictionary<(Guid, Guid), ServiceMandateBinding> bindings = new();
        private readonly ServiceOperationAuthorizationGate gate;

        internal EffectiveServiceMandateEndpoint(ServiceOperationAuthorizationGate gate,
            IEnumerable<ServiceMandateBinding> prepared)
        {
            this.gate = gate;
            var policies = new Dictionary<Guid, ServiceMandatePolicy>();
            foreach (var item in prepared)
            {
                if (item.PolicyId == Guid.Empty || item.Target.Tenant != item.Policy.Tenant ||
                    item.Target.Application != item.Policy.Placement.Application || string.IsNullOrWhiteSpace(item.ExternalId) ||
                    (policies.TryGetValue(item.PolicyId, out var policy) && !ReferenceEquals(policy, item.Policy)) ||
                    !bindings.TryAdd((item.PolicyId, item.Target.ResourceScopeId), item))
                    throw new InvalidOperationException("Invalid or ambiguous service mandate binding.");
                policies[item.PolicyId] = item.Policy;
            }
        }

        // Only an explicitly composed isolated host may map this endpoint.
        internal void Map(WebApplication app) =>
            app.MapPost(Route, (HttpContext http, Guid policyId, Guid resourceId, CancellationToken token) =>
                CheckAsync(http, policyId, resourceId, token)).ExcludeFromDescription();

        internal async Task<IResult> CheckAsync(HttpContext http, Guid policyId, Guid resourceId, CancellationToken token)
        {
            ServiceIdentityHttpRequest.Protect(http);
            try
            {
                var request = http.Request;
                if (!ServiceOperationMandateHttpEndpoints.IsHeadlessHttps(request) ||
                    await request.Body.ReadAsync(new byte[1].AsMemory(), token).ConfigureAwait(false) != 0)
                    return Error(400, "invalid_request");
                var headers = request.Headers["Authorization"];
                if (headers.Count != 1 || headers[0] is not { } header ||
                    !header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
                    return Error(401, "invalid_token");
                var bearer = header["Bearer ".Length..];
                if (bearer.Length != CryptographicServiceAccessTokenService.WireLength || bearer.Any(char.IsWhiteSpace))
                    return Error(401, "invalid_token");
                if (!bindings.TryGetValue((policyId, resourceId), out var binding))
                    return Error(403, "mandate_denied");
                var policy = binding.Policy;
                var result = await gate.AuthorizeEffectiveMandateAsync(bearer, policy, binding.Target,
                    policy.ResourceType, binding.ExternalId, token).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                var authorization = result.Authorization;
                if (authorization.Decision == ServiceOperationAuthorizationDecision.Unauthenticated)
                    return Error(401, "invalid_token");
                if (authorization.Decision == ServiceOperationAuthorizationDecision.Denied)
                    return Error(403, "mandate_denied");
                if (authorization.Decision != ServiceOperationAuthorizationDecision.Allowed ||
                    authorization.Admission is not { } admission || result.Proof is not { } proof ||
                    proof.AuditEventId != admission.AuditEventId)
                    return Error(503, "temporarily_unavailable");
                var now = policy.Clock.GetUtcNow();
                if (now >= admission.Actor.Registration.ExpiresAt) return Error(401, "invalid_token");
                if (proof.ExpiresAt is { } expiry && now >= expiry) return Error(403, "mandate_denied");
                var coordinate = proof.Coordinate;
                return Results.Json(new
                {
                    kind = "SERVICE_OPERATION_CHECK_V2", decision = "allowed", policyId,
                    source = proof.Source.ToString(), mandateId = proof.MandateId, mandateVersion = proof.Version,
                    auditEventId = proof.AuditEventId, operationKey = coordinate.Operation,
                    identityScopeId = coordinate.Scope, servicePrincipalId = coordinate.Principal,
                    applicationKey = coordinate.Application, clientId = policy.Placement.ClientId,
                    tokenId = admission.Actor.TokenId, tenantId = coordinate.Tenant, resourceScopeId = coordinate.Resource,
                    scopeType = coordinate.Type, externalResourceId = coordinate.External, modelVersion = coordinate.Model,
                    manifestSha256 = coordinate.Manifest, resourceVersion = proof.ResourceVersion,
                    parentRevision = proof.ParentRevision, membershipRevision = proof.MembershipRevision,
                    serviceRevision = proof.ServiceRevision, operationRevision = proof.OperationRevision,
                    directRevision = proof.DirectRevision, checkedAt = now,
                    tokenExpiresAt = admission.Actor.Registration.ExpiresAt, mandateExpiresAt = proof.ExpiresAt
                }, statusCode: 200);
            }
            catch (OperationCanceledException) { throw; }
            catch { return Error(503, "temporarily_unavailable"); }
        }

        private static IResult Error(int status, string code) => Results.Json(new { error = code }, statusCode: status);
    }
}
