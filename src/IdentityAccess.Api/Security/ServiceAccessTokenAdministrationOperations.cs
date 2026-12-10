using System.Diagnostics;
using IdentityAccess.Application.Administration;
using IdentityAccess.Application.Authentication;
using IdentityAccess.Application.Routing;
using IdentityAccess.Application.Security;

namespace IdentityAccess.Api.Security
{
    /// <summary>
    /// Human identity-scope administration of retained service token metadata and exact
    /// token-specific revocation. Not an endpoint, token issuer or bearer validation service.
    /// The logical client must resolve through the trusted pinned inventory.
    /// </summary>
    internal sealed class ServiceAccessTokenAdministrationOperations(
        ServicePrincipalAdministrationGuard guard,
        IServiceClientPlacementRegistry placements,
        IServiceAccessTokenAdministrationStore tokens)
    {
        internal ValueTask<(AdministrationAccessResult Access, ServiceAccessTokenAdministrationRecord? Value)>
            GetAsync(HttpContext httpContext, string clientId, Guid tokenId, CancellationToken cancellationToken) =>
            guard.ExecuteTokenReadAsync<ServiceAccessTokenAdministrationRecord>(httpContext,
                async (route, token) =>
                {
                    ValidateTokenId(tokenId);
                    var placement = FindPlacement(route, clientId);
                    if (placement is null)
                        return null;
                    var record = await tokens.GetAsync(route, placement, tokenId, token).ConfigureAwait(false);
                    ValidateReadback(record, placement, tokenId);
                    return record;
                }, cancellationToken);

        internal ValueTask<(AdministrationAccessResult Access, IReadOnlyList<ServiceAccessTokenAdministrationRecord>? Value)>
            ListAsync(HttpContext httpContext, string clientId, int offset, int limit, CancellationToken cancellationToken) =>
            guard.ExecuteTokenReadAsync<IReadOnlyList<ServiceAccessTokenAdministrationRecord>>(httpContext,
                async (route, token) =>
                {
                    AdministrationPaging.EnsureValid(offset, limit);
                    var placement = FindPlacement(route, clientId);
                    if (placement is null)
                        return null;

                    var records = await tokens.ListAsync(route, placement, offset, limit, token).ConfigureAwait(false);
                    if (records.Count > limit || records.Any(record => record.Placement != placement) ||
                        records.Select(record => record.TokenId).Distinct().Count() != records.Count)
                        throw new InvalidOperationException("Service token administration listing provenance mismatch.");

                    return records.ToArray();
                }, cancellationToken);

        internal ValueTask<(AdministrationAccessResult Access, ServiceAccessTokenAdministrationRecord? Value)>
            RevokeAsync(HttpContext httpContext, string clientId, Guid tokenId, CancellationToken cancellationToken) =>
            RequireMutationTargetAsync(guard.ExecuteTokenWriteAsync<ServiceAccessTokenAdministrationRecord>(
                httpContext, async (route, context, token) =>
                {
                    ValidateTokenId(tokenId);
                    var placement = FindPlacement(route, clientId);
                    if (placement is null)
                        return null;

                    var activity = Activity.Current
                        ?? throw new InvalidOperationException("A trusted administration audit activity is required.");
                    var correlation = activity.GetTagItem(SecurityAuditActivityTagNames.CorrelationId)?.ToString();
                    if (string.IsNullOrWhiteSpace(correlation))
                        correlation = activity.TraceId.ToString();

                    // The actor comes from the guard's admitted human context, not request payload
                    // or service identity. The store verifies exact co-committed ledger evidence.
                    var actor = new ServiceTokenRevocationActor(context.Subject, context.SessionId,
                        context.Application, context.ClientId, context.AuthenticationContextKey, correlation);
                    var record = await tokens.TryRevokeGovernedAsync(route, placement, tokenId, actor, token)
                        .ConfigureAwait(false);
                    ValidateReadback(record, placement, tokenId);
                    if (record is not null && record.RevokedAt is null)
                        throw new InvalidOperationException("Service token revocation readback is not terminal.");

                    return record;
                }, cancellationToken));

        private ServiceClientPlacement? FindPlacement(ResolvedDatabaseRoute route, string clientId)
        {
            if (string.IsNullOrWhiteSpace(clientId) || !placements.TryGet(clientId, out var placement))
                return null;
            if (!string.Equals(clientId, placement.ClientId, StringComparison.Ordinal))
                throw new InvalidOperationException("Service client inventory provenance mismatch.");
            return placement.Principal.IdentityScopeId == route.Request.IdentityScopeId &&
                placement.Application == route.Request.Application ? placement : null;
        }

        private static void ValidateTokenId(Guid tokenId)
        {
            if (tokenId == Guid.Empty)
                throw new ArgumentException("A token registration identifier is required.", nameof(tokenId));
        }

        private static void ValidateReadback(ServiceAccessTokenAdministrationRecord? record,
            ServiceClientPlacement placement, Guid tokenId)
        {
            if (record is not null && (record.Placement != placement || record.TokenId != tokenId))
                throw new InvalidOperationException("Service token administration readback provenance mismatch.");
        }

        private static async ValueTask<(AdministrationAccessResult Access, ServiceAccessTokenAdministrationRecord? Value)>
            RequireMutationTargetAsync(ValueTask<(AdministrationAccessResult Access, ServiceAccessTokenAdministrationRecord? Value)> pending)
        {
            var result = await pending.ConfigureAwait(false);
            return result.Access.Decision == AdministrationAccessDecision.Allowed && result.Value is null
                ? (AdministrationAccessResult.Deny(AdministrationAccessFailureCode.AuthorizationTargetUnavailable), null)
                : result;
        }
    }
}
