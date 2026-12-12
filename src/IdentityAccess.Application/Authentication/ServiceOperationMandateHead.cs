using IdentityAccess.Domain;

namespace IdentityAccess.Application.Authentication
{
    /// <summary>The last retained event's kind; not an authorization decision.</summary>
    public enum ServiceOperationMandateEventKind
    {
        Imported = 1,
        Activated = 2,
        Revoked = 3
    }

    /// <summary>
    /// Immutable, identifier-only metadata for the latest event on a resolved route.
    /// Expired and revoked heads are intentionally returned. No credential, grant,
    /// operation execution permission or cached authority is represented here.
    /// </summary>
    public sealed record ServiceOperationMandateHead
    {
        public Guid MandateId { get; }
        public long Revision { get; }
        public int Version { get; }
        public ServiceOperationMandateEventKind EventKind { get; }
        public ServiceClientPlacement Placement { get; }
        public string OperationKey { get; }
        public ApplicationSecurityModelReference Model { get; }
        public string ManifestSha256 { get; }
        public ResourceScopeReference Target { get; }
        public ResourceScopeTypeKey ScopeType { get; }
        public string ExternalResourceId { get; }
        public DateTimeOffset NotBefore { get; }
        public DateTimeOffset? ExpiresAt { get; }
        public bool IsStanding => ExpiresAt is null;
        public DateTimeOffset RecordedAt { get; }

        public ServiceOperationMandateHead(Guid mandateId, long revision, int version,
            ServiceOperationMandateEventKind eventKind, ServiceClientPlacement placement,
            string operationKey, ApplicationSecurityModelReference model, string manifestSha256,
            ResourceScopeReference target, ResourceScopeTypeKey scopeType, string externalResourceId,
            DateTimeOffset notBefore, DateTimeOffset? expiresAt, DateTimeOffset recordedAt)
        {
            ArgumentNullException.ThrowIfNull(placement);
            ArgumentNullException.ThrowIfNull(model);
            ArgumentNullException.ThrowIfNull(target);
            ArgumentNullException.ThrowIfNull(scopeType);
            if (mandateId == Guid.Empty || revision <= 0 || version <= 0 ||
                !Enum.IsDefined(eventKind) || (revision == 1) != (eventKind == ServiceOperationMandateEventKind.Imported))
                throw new ArgumentException("Invalid retained mandate lifecycle coordinates.");
            if (placement.Principal.IdentityScopeId != model.IdentityScopeId ||
                placement.Principal.IdentityScopeId != target.Tenant.IdentityScopeId ||
                placement.Application != model.Application || placement.Application != target.Application)
                throw new ArgumentException("Mandate actor, model and target must share one logical route.");
            if (manifestSha256 is not { Length: 64 } ||
                manifestSha256.Any(c => !(c is >= '0' and <= '9' or >= 'a' and <= 'f')))
                throw new ArgumentException("A canonical registered manifest fingerprint is required.");
            if (string.IsNullOrWhiteSpace(externalResourceId) || externalResourceId.Length > 200 ||
                externalResourceId != externalResourceId.Trim() || externalResourceId.Any(char.IsControl))
                throw new ArgumentException("Invalid external resource identifier.");
            if (!IsStorageTime(notBefore) || !IsStorageTime(recordedAt) ||
                (expiresAt is { } expiry && (!IsStorageTime(expiry) || expiry <= notBefore || expiry - notBefore > TimeSpan.FromHours(24))) ||
                (expiresAt is null && (eventKind == ServiceOperationMandateEventKind.Activated ||
                    revision != (eventKind == ServiceOperationMandateEventKind.Imported ? 1 : 2))))
                throw new ArgumentException("Invalid retained mandate timestamps.");

            MandateId = mandateId;
            Revision = revision;
            Version = version;
            EventKind = eventKind;
            Placement = placement;
            OperationKey = new ApplicationKey(operationKey).Value;
            Model = model;
            ManifestSha256 = manifestSha256;
            Target = target;
            ScopeType = scopeType;
            ExternalResourceId = externalResourceId;
            NotBefore = notBefore;
            ExpiresAt = expiresAt;
            RecordedAt = recordedAt;
        }

        /// <summary>Only a local metadata predicate. Never substitutes for live Identity/RBAC checks.</summary>
        public bool IsWithinValidityWindow(DateTimeOffset now) =>
            EventKind != ServiceOperationMandateEventKind.Revoked && now >= NotBefore &&
            (ExpiresAt is not { } expiry || now < expiry);

        private static bool IsStorageTime(DateTimeOffset time) =>
            time.Offset == TimeSpan.Zero && time != DateTimeOffset.MinValue &&
            time != DateTimeOffset.MaxValue && time.Ticks % 10 == 0;

        public override string ToString() => "ServiceOperationMandateHead [retained lifecycle metadata]";
    }
}
