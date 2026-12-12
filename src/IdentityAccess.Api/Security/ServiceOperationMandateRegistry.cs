using IdentityAccess.Application.Authentication;
using IdentityAccess.Application.Routing;

namespace IdentityAccess.Api.Security
{
    /// <summary>In explicit registry mode the deployment template is only an immutable
    /// coordinate whitelist and import baseline. The durable head is the lifecycle authority.</summary>
    internal sealed class ServiceOperationMandateRegistry(IServiceOperationMandateStore store, TimeProvider clock)
    {
        internal sealed record Resolution(ServiceOperationMandate Mandate, ServiceOperationMandateHead Head);

        internal static bool MatchesTemplate(ServiceOperationMandate template, ServiceOperationMandateHead head)
        {
            var increment = (long)head.Version - template.Version;
            return template.Active && template.MandateId == head.MandateId &&
                template.Placement == head.Placement && template.Operation.OperationKey == head.OperationKey &&
                template.Operation.Model == head.Model && template.Operation.ManifestSha256 == head.ManifestSha256 &&
                template.Target == head.Target && template.ScopeType == head.ScopeType &&
                string.Equals(template.ExternalResourceId, head.ExternalResourceId, StringComparison.Ordinal) &&
                template.IsStanding == head.IsStanding &&
                (!template.IsStanding || increment == 0) &&
                increment >= 0 &&
                head.Revision == increment + 1 + (head.EventKind == ServiceOperationMandateEventKind.Revoked ? 1 : 0) &&
                (increment == 0
                    ? head.NotBefore == template.NotBefore && head.ExpiresAt == template.ExpiresAt
                    : template.ExpiresAt is { } expiry && head.NotBefore >= expiry);
        }

        internal async Task<ServiceOperationMandateHead?> ReadAsync(ResolvedDatabaseRoute route,
            ServiceOperationMandate template, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (route.Request != new DatabaseRouteRequest(template.Placement.Application,
                template.Placement.Principal.IdentityScopeId))
                throw new InvalidOperationException("Mandate registry route does not match the prepared template.");
            var head = await store.GetHeadAsync(route, template.MandateId, token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            if (head is not null && !MatchesTemplate(template, head))
                throw new InvalidOperationException("Retained mandate does not match the prepared immutable coordinates.");
            return head;
        }

        internal async Task<Resolution?> ResolveAsync(ResolvedDatabaseRoute route, ServiceOperationMandate template,
            int requestedVersion, CancellationToken token)
        {
            if (!template.Active || requestedVersion <= 0)
                return null;
            var head = await ReadAsync(route, template, token).ConfigureAwait(false);
            if (head is null || head.Version != requestedVersion || !head.IsWithinValidityWindow(clock.GetUtcNow()))
                return null;
            return new Resolution(template with { Version = head.Version, Active = true,
                NotBefore = head.NotBefore, ExpiresAt = head.ExpiresAt }, head);
        }

        internal async Task<bool> ConfirmAsync(ResolvedDatabaseRoute route, ServiceOperationMandate template,
            Resolution expected, CancellationToken token)
        {
            var head = await ReadAsync(route, template, token).ConfigureAwait(false);
            return head is not null && head == expected.Head && head.IsWithinValidityWindow(clock.GetUtcNow());
        }
    }
}
