using System.Diagnostics;
using IdentityAccess.Application.Authentication;
using IdentityAccess.Application.Authorization;
using IdentityAccess.Application.Routing;
using IdentityAccess.Application.Security;
using IdentityAccess.Application.Storage;

namespace IdentityAccess.Api.Security
{
    /// <summary>Human-only administration of explicitly prepared mandate templates.
    /// The caller selects an ID and reviewed lifecycle version/duration, never
    /// actor, client, operation, model, target or permission coordinates.</summary>
    internal sealed class ServiceOperationMandateAdministrationOperations(
        ServicePrincipalAdministrationGuard guard, ServiceOperationMandateRegistry registry,
        IServiceOperationMandateAdministrationStore mutations, IEnumerable<ServiceOperationMandate> templates)
    {
        private readonly IReadOnlyDictionary<Guid, ServiceOperationMandate> prepared =
            templates.ToDictionary(item => item.MandateId);

        internal sealed record DirectoryEntry(ServiceOperationMandate Template, ServiceOperationMandateHead? Head);

        // The directory is rooted in the deployed, reviewed template inventory, not
        // browser-provided plan paths or IDs. Each retained head is read from the registry.
        internal ValueTask<(AdministrationAccessResult Access, IReadOnlyList<DirectoryEntry>? Value)> ListAsync(
            HttpContext http, Guid? principalId, int offset, int limit, CancellationToken token) =>
            guard.ExecuteMandateReadAsync<IReadOnlyList<DirectoryEntry>>(http, async (route, ct) =>
            {
                if (principalId == Guid.Empty || offset < 0 || limit is < 1 or > 50)
                    throw new ArgumentException("Invalid mandate directory selection.");
                var page = prepared.Values.Where(template => template.Active &&
                    route.Request == new DatabaseRouteRequest(template.Placement.Application,
                        template.Placement.Principal.IdentityScopeId) &&
                    (principalId is null || template.Placement.Principal.ServicePrincipalId == principalId))
                    .OrderBy(template => template.MandateId).Skip(offset).Take(limit);
                var result = new List<DirectoryEntry>();
                foreach (var template in page)
                {
                    ct.ThrowIfCancellationRequested();
                    var head = await registry.ReadAsync(route, template, ct).ConfigureAwait(false);
                    result.Add(new DirectoryEntry(template, head));
                }
                return result;
            }, token);

        internal ValueTask<(AdministrationAccessResult Access, ServiceOperationMandateHead? Value)> GetAsync(
            HttpContext http, Guid mandateId, CancellationToken token) =>
            guard.ExecuteMandateReadAsync<ServiceOperationMandateHead>(http, async (route, ct) =>
            {
                var template = Find(route, mandateId);
                return template is null ? null : await registry.ReadAsync(route, template, ct).ConfigureAwait(false);
            }, token);

        internal ValueTask<(AdministrationAccessResult Access, ServiceOperationMandateHead? Value)> ImportAsync(
            HttpContext http, Guid mandateId, int expectedVersion, CancellationToken token) =>
            MutateAsync(http, mandateId, 0, expectedVersion, ServiceOperationMandateEventKind.Imported, null, token);

        internal ValueTask<(AdministrationAccessResult Access, ServiceOperationMandateHead? Value)> SuccessorAsync(
            HttpContext http, Guid mandateId, long expectedRevision, int expectedVersion, int durationMinutes, CancellationToken token) =>
            MutateAsync(http, mandateId, expectedRevision, expectedVersion, ServiceOperationMandateEventKind.Activated, durationMinutes, token);

        internal ValueTask<(AdministrationAccessResult Access, ServiceOperationMandateHead? Value)> RenewAsync(
            HttpContext http, Guid mandateId, long expectedRevision, int expectedVersion, ReviewedMandateValidity validity, CancellationToken token) =>
            MutateAsync(http, mandateId, expectedRevision, expectedVersion, ServiceOperationMandateEventKind.Activated, null, token, validity);

        internal ValueTask<(AdministrationAccessResult Access, ServiceOperationMandateHead? Value)> RevokeAsync(
            HttpContext http, Guid mandateId, long expectedRevision, int expectedVersion, CancellationToken token) =>
            MutateAsync(http, mandateId, expectedRevision, expectedVersion, ServiceOperationMandateEventKind.Revoked, null, token);

        private async ValueTask<(AdministrationAccessResult Access, ServiceOperationMandateHead? Value)> MutateAsync(
            HttpContext http, Guid mandateId, long expectedRevision, int expectedVersion,
            ServiceOperationMandateEventKind transition, int? durationMinutes, CancellationToken token, ReviewedMandateValidity? review = null)
        {
            var result = await guard.ExecuteMandateWriteAsync<ServiceOperationMandateHead>(http, async (route, context, ct) =>
            {
                var template = Find(route, mandateId);
                if (template is null) return null;
                if (expectedVersion <= 0 ||
                    (transition != ServiceOperationMandateEventKind.Imported && (expectedRevision <= 0 || expectedRevision == long.MaxValue)) ||
                    (transition == ServiceOperationMandateEventKind.Activated && review is null && (durationMinutes is null or < 1 or > 1440)))
                    throw new ArgumentException("Invalid reviewed mandate mutation coordinates.");

                ServiceOperationMandateHead expected;
                if (transition == ServiceOperationMandateEventKind.Imported)
                {
                    if (expectedVersion != template.Version) throw new IdentityConcurrencyException();
                    expected = new ServiceOperationMandateHead(template.MandateId, 1, template.Version,
                        ServiceOperationMandateEventKind.Imported, template.Placement, template.Operation.OperationKey,
                        template.Operation.Model, template.Operation.ManifestSha256, template.Target, template.ScopeType,
                        template.ExternalResourceId, template.NotBefore, template.ExpiresAt, template.NotBefore);
                }
                else
                {
                    expected = await registry.ReadAsync(route, template, ct).ConfigureAwait(false)
                        ?? throw new IdentityConcurrencyException();
                    if (expected.Revision != expectedRevision || expected.Version != expectedVersion ||
                        expected.EventKind == ServiceOperationMandateEventKind.Revoked ||
                        (transition == ServiceOperationMandateEventKind.Activated && ((review is null && expected.IsStanding) || expectedVersion == int.MaxValue)))
                        throw new IdentityConcurrencyException();
                }

                var actor = MutationActor(context);
                var observed = review is not null
                    ? await mutations.RenewGovernedAsync(route, expected, review, actor, ct).ConfigureAwait(false)
                    : await mutations.AppendGovernedAsync(route, expected, transition, durationMinutes, actor, ct)
                    .ConfigureAwait(false);
                if (!ServiceOperationMandateRegistry.MatchesTemplate(template, observed) ||
                    observed.EventKind != transition ||
                    observed.Revision != (transition == ServiceOperationMandateEventKind.Imported ? 1 : expected.Revision + 1) ||
                    observed.Version != (transition == ServiceOperationMandateEventKind.Activated ? expected.Version + 1 : expected.Version) ||
                    (review is not null
                        ? observed.ExpiresAt != review.ExpiresAt || observed.NotBefore < expected.NotBefore
                        : transition == ServiceOperationMandateEventKind.Activated
                        ? expected.ExpiresAt is not { } expiry || observed.NotBefore < expiry || observed.ExpiresAt - observed.NotBefore != TimeSpan.FromMinutes(durationMinutes!.Value)
                        : observed.NotBefore != expected.NotBefore || observed.ExpiresAt != expected.ExpiresAt))
                    throw new InvalidOperationException("Governed mandate mutation readback mismatch.");
                return observed;
            }, token).ConfigureAwait(false);
            return result.Access.Decision == AdministrationAccessDecision.Allowed && result.Value is null
                ? (AdministrationAccessResult.Deny(AdministrationAccessFailureCode.AuthorizationTargetUnavailable), null)
                : result;
        }

        private static ServiceOperationMandateMutationActor MutationActor(AdministrationRequestContext context)
        {
            var activity = Activity.Current ?? throw new InvalidOperationException("Trusted human audit activity required.");
            var correlation = activity.GetTagItem(SecurityAuditActivityTagNames.CorrelationId)?.ToString();
            if (string.IsNullOrWhiteSpace(correlation)) correlation = activity.TraceId.ToString();
            return new ServiceOperationMandateMutationActor(context.Subject, context.SessionId, context.Application,
                context.ClientId, context.AuthenticationContextKey, correlation, context.ExpiresAt.ToUniversalTime());
        }

        internal ValueTask<(AdministrationAccessResult Access, ServiceMandateReview? Value)> ReviewAsync(
            HttpContext http, ServiceMandatePlan plan, string? digest, CancellationToken token)
        {
            if (digest is null)
                return guard.ExecuteMandateReadAsync<ServiceMandateReview>(http,
                    (route, ct) => plan.RunAsync(route, null, null, ct), token);
            if (digest.Length != 64 || !digest.All(Uri.IsHexDigit)) throw new ArgumentException("Invalid review digest.");
            return guard.ExecuteMandateWriteAsync<ServiceMandateReview>(http,
                (route, context, ct) => plan.RunAsync(route, digest, MutationActor(context), ct), token);
        }

        private ServiceOperationMandate? Find(ResolvedDatabaseRoute route, Guid id)
        {
            if (id == Guid.Empty) throw new ArgumentException("A mandate identifier is required.");
            return prepared.TryGetValue(id, out var template) && template.Active &&
                route.Request == new DatabaseRouteRequest(template.Placement.Application,
                    template.Placement.Principal.IdentityScopeId) ? template : null;
        }
    }
}
