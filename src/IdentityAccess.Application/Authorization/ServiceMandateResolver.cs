using System.Text.Json;
using System.Text.Json.Serialization;

namespace IdentityAccess.Application.Authorization
{
    // Input is trusted server state from one routed query. Never deserialize a caller's policy.
    public sealed record ServiceMandateCoordinate(Guid Scope, string Application, Guid Principal, Guid Client,
        Guid Tenant, Guid Resource, string Type, string External, string Operation, int Model, string Manifest);

    public sealed record ServiceMandateObservation(string Action, long Revision, bool Pinned,
        Guid? Mandate, int? Version, bool Current)
    {
        public DateTimeOffset? NotBefore { get; init; }
        public DateTimeOffset? ExpiresAt { get; init; }
    }

    public sealed record ServiceMandateSnapshot(ServiceMandateCoordinate Coordinate, long ResourceVersion,
        ServiceMandateObservation? Parent, ServiceMandateObservation? Membership, ServiceMandateObservation? Service,
        ServiceMandateObservation? Operation, ServiceMandateObservation[] Direct);

    public sealed record ServiceMandateResolution(ServiceMandateSelection Selection, Guid? MandateId,
        int? MandateVersion, ServiceMandateSnapshot? Snapshot);

    public static class ServiceMandateResolver
    {
        private static readonly JsonSerializerOptions Strict = new()
        {
            RespectRequiredConstructorParameters = true,
            RespectNullableAnnotations = true,
            UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
        };

        public static ServiceMandateSnapshot ReadSnapshot(string json) =>
            JsonSerializer.Deserialize<ServiceMandateSnapshot>(json, Strict)
            ?? throw new InvalidOperationException("Missing service governance snapshot.");

        private static ServiceMandateHeadState State(ServiceMandateObservation? head, bool parent)
        {
            if (head is null) return ServiceMandateHeadState.Missing;
            if (!head.Pinned || head.Revision <= 0 || head.Mandate is not Guid id || id == Guid.Empty ||
                head.Version is not > 0) return ServiceMandateHeadState.Unavailable;
            if (head.Action == (parent ? "revoke" : "revoked")) return ServiceMandateHeadState.Revoked;
            if (parent ? head.Action is not ("issue" or "renew") : head.Action is not ("imported" or "activated"))
                return ServiceMandateHeadState.Unavailable;
            return head.Current ? ServiceMandateHeadState.Current : ServiceMandateHeadState.Expired;
        }

        // Resolves a candidate path only. GI-05 must recheck the full snapshot, template and RBAC.
        public static ServiceMandateResolution Resolve(ServiceMandateCoordinate expected, ServiceMandateSnapshot? snapshot)
        {
            ArgumentNullException.ThrowIfNull(expected);
            if (snapshot is null || snapshot.Coordinate != expected || snapshot.ResourceVersion < 1 ||
                snapshot.Direct is null || snapshot.Direct.Any(h => h is null))
                return new(new(ServiceMandatePath.None, ServiceMandateReason.TargetMismatch), null, null, null);

            var direct = snapshot.Direct.Length == 1 ? snapshot.Direct[0] : null;
            var directState = snapshot.Direct.Length > 1 ? ServiceMandateHeadState.Ambiguous : State(direct, false);
            var membership = snapshot.Membership?.Action switch
            {
                null => ServiceResourceMembership.NotEnrolled,
                "enroll" => ServiceResourceMembership.Enrolled,
                "remove" => ServiceResourceMembership.Removed,
                _ => ServiceResourceMembership.Conflict
            };
            var mode = snapshot.Operation?.Action switch
            {
                "exclude" => ServiceMandateMode.Excluded,
                "direct" => ServiceMandateMode.DirectOnly,
                "inherit" => ServiceMandateMode.Inherit,
                null when snapshot.Direct.Length > 0 => ServiceMandateMode.LegacyExact,
                null when snapshot.Parent is not null => ServiceMandateMode.Inherit,
                null => ServiceMandateMode.LegacyExact,
                _ => ServiceMandateMode.Conflict
            };
            var valid = snapshot.Service?.Action is null or "exclude" or "clear" &&
                new[] { snapshot.Operation, snapshot.Membership, snapshot.Service }
                    .All(h => h is null || (h.Pinned && h.Revision > 0));
            var selection = ServiceMandateSelection.Select(new(mode, valid, true,
                snapshot.Service?.Action == "exclude", membership, directState, State(snapshot.Parent, true)));
            var chosen = selection.Path switch
            {
                ServiceMandatePath.Exact => direct,
                ServiceMandatePath.Tenant => snapshot.Parent,
                _ => null
            };
            return new(selection, chosen?.Mandate, chosen?.Version, snapshot);
        }
    }
}
