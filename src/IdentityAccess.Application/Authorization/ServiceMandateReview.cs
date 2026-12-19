using System.Security.Cryptography;
using System.Text.Json;
using IdentityAccess.Application.Storage;

namespace IdentityAccess.Application.Authorization
{
    // Server-prepared coverage. Each row is an affected operation on a concrete resource.
    public sealed record ServiceMandateChange(Guid PlanId, string Stream, string Action,
        Guid? ParentId = null, DateTimeOffset? Start = null, DateTimeOffset? End = null);

    public sealed record ServiceMandateImpact(Guid Resource, string Operation, long ExpectedRevision,
        string Before, string After, string Reason, string? ServiceException, string? OperationException,
        long ResourceVersion, Guid? ParentId, int? ParentVersion, DateTimeOffset? Starts, DateTimeOffset? Expires);

    public sealed record ServiceMandateReview(Guid PlanId, string Stream, string Action, string Digest,
        int Resources, int Added, int Removed, ServiceMandateImpact[] Impacts, Guid Tenant, Guid Principal, Guid Client)
    {
        public static ServiceMandateReview Evaluate(ServiceMandateChange change, ServiceMandateSnapshot[] rows,
            DateTimeOffset now, string? expectedDigest = null)
        {
            if (change.PlanId == Guid.Empty || rows.Length == 0 ||
                rows.Select(r => (r.Coordinate.Resource, r.Coordinate.Operation)).Distinct().Count() != rows.Length)
                throw new ArgumentException("A unique prepared impact set is required.");
            var first = rows[0].Coordinate;
            var impacts = new List<ServiceMandateImpact>();
            foreach (var row in rows)
            {
                var c = row.Coordinate;
                if (c.Scope != first.Scope || c.Application != first.Application || c.Tenant != first.Tenant ||
                    c.Client != first.Client || c.Principal != first.Principal || c.Model != first.Model ||
                    c.Manifest != first.Manifest || c.Type != first.Type ||
                    (change.Stream is "parent" or "operation" && c.Operation != first.Operation))
                    throw new ArgumentException("Mixed governance scope.");
                var prior = Head(row, change.Stream);
                var next = Project(change, row, now);
                var before = ServiceMandateResolver.Resolve(c, row).Selection;
                var after = ServiceMandateResolver.Resolve(c, next).Selection;
                impacts.Add(new(c.Resource, c.Operation, prior?.Revision ?? 0, before.Path.ToString(),
                    after.Path.ToString(), after.Reason.ToString(), next.Service?.Action, next.Operation?.Action,
                    row.ResourceVersion, next.Parent?.Mandate, next.Parent?.Version, next.Parent?.NotBefore, next.Parent?.ExpiresAt));
            }
            var digest = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new { change, rows, impacts })));
            if (expectedDigest is not null && digest != expectedDigest) throw new IdentityConcurrencyException();
            return new(change.PlanId, change.Stream, change.Action, digest,
                rows.Select(r => r.Coordinate.Resource).Distinct().Count(),
                impacts.Count(i => i.Before == "None" && i.After != "None"),
                impacts.Count(i => i.Before != "None" && i.After == "None"), impacts.ToArray(), first.Tenant, first.Principal, first.Client);
        }

        public static ServiceMandateObservation? Head(ServiceMandateSnapshot row, string stream) => stream switch
        {
            "membership" => row.Membership, "service" => row.Service,
            "operation" => row.Operation, "parent" => row.Parent,
            _ => throw new ArgumentException("Unknown governance stream.")
        };

        public static ServiceMandateSnapshot Project(ServiceMandateChange change, ServiceMandateSnapshot row,
            DateTimeOffset now)
        {
            var previous = Head(row, change.Stream);
            var revision = checked((previous?.Revision ?? 0) + 1);
            var next = new ServiceMandateObservation(change.Action, revision, true, null, null, false);
            if (change.Stream != "parent" && (change.ParentId.HasValue || change.Start.HasValue || change.End.HasValue))
                throw new ArgumentException("Unexpected parent coordinates.");
            switch (change.Stream, change.Action)
            {
                case ("membership", "enroll") when previous is not { Action: "enroll", Pinned: true }:
                case ("membership", "remove") when previous?.Action == "enroll":
                    return row with { Membership = next };
                case ("service", "exclude") when previous?.Action != "exclude":
                case ("service", "clear") when previous?.Action == "exclude":
                    return row with { Service = next };
                case ("operation", "exclude" or "direct" or "inherit") when previous?.Action != change.Action:
                    return row with { Operation = next };
                case ("parent", "revoke") when previous is { Action: "issue" or "renew" } &&
                    previous.Mandate == change.ParentId && change.Start is null && change.End is null:
                    return row with { Parent = previous with { Revision = revision, Action = "revoke" } };
                case ("parent", "issue") when previous is null || (previous.Action == "revoke" && previous.Mandate != change.ParentId):
                case ("parent", "renew") when previous is { Action: "issue" or "renew", Pinned: true, ExpiresAt: { } expiry } &&
                    previous.Mandate == change.ParentId && expiry <= change.Start && change.End.HasValue &&
                    change.Start >= now.AddSeconds(-60):
                    if (change.ParentId is not Guid id || id == Guid.Empty || change.Start is not { } start ||
                        start > now || start.Ticks % 10 != 0 || (change.End is { } end &&
                        (end.Ticks % 10 != 0 || end <= now || end - start > TimeSpan.FromHours(24))))
                        throw new IdentityConcurrencyException();
                    return row with { Parent = next with { Mandate = id, Current = true, NotBefore = start,
                        ExpiresAt = change.End, Version = change.Action == "issue" ? 1 : checked(previous!.Version!.Value + 1) } };
                default:
                    throw new IdentityConcurrencyException();
            }
        }
    }
}
