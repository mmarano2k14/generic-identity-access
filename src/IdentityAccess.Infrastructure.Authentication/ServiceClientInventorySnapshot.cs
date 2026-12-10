using System.Security.Cryptography;
using System.Text.Json;
using IdentityAccess.Application.Authentication;

namespace IdentityAccess.Infrastructure.Authentication
{
    /// <summary>
    /// Immutable, append-only logical reservation inventory for one issuer.
    /// The deployment authority must supply the previously accepted snapshot and independently
    /// distribute the expected activation pin. This class is not a distributed publication service.
    /// </summary>
    internal sealed class ServiceClientInventorySnapshot
    {
        private const int MaximumPlacements = 100_000;

        private ServiceClientInventorySnapshot(string issuer, long revision, string? predecessorSha256,
            IReadOnlyList<ServiceClientPlacement> placements, string fingerprint)
        {
            Issuer = issuer;
            Revision = revision;
            PredecessorSha256 = predecessorSha256;
            Placements = placements;
            Sha256 = fingerprint;
        }

        public string Issuer { get; }
        public long Revision { get; }
        public string? PredecessorSha256 { get; }
        public IReadOnlyList<ServiceClientPlacement> Placements { get; }
        public string Sha256 { get; }

        public static ServiceClientInventorySnapshot Create(string issuer, long revision,
            IEnumerable<ServiceClientPlacement> inventory, ServiceClientInventorySnapshot? previous = null)
        {
            ArgumentNullException.ThrowIfNull(inventory);
            var canonicalIssuer = new OidcOptions { Issuer = issuer }.Validate().CanonicalIssuer;
            if (!string.Equals(issuer, canonicalIssuer, StringComparison.Ordinal))
                throw new ArgumentException("A canonical issuer without a trailing slash is required.", nameof(issuer));
            if (revision <= 0)
                throw new ArgumentOutOfRangeException(nameof(revision));

            if (previous is null)
            {
                if (revision != 1)
                    throw new InvalidOperationException("An initial inventory must start at revision one.");
            }
            else if (previous.Revision == long.MaxValue || revision != previous.Revision + 1 ||
                !string.Equals(canonicalIssuer, previous.Issuer, StringComparison.Ordinal))
            {
                throw new InvalidOperationException("The inventory must advance the same issuer by one revision.");
            }

            var entries = new Dictionary<string, ServiceClientPlacement>(StringComparer.Ordinal);
            foreach (var placement in inventory)
            {
                ArgumentNullException.ThrowIfNull(placement);
                if (entries.Count >= MaximumPlacements)
                    throw new InvalidOperationException("Service client inventory exceeds the supported size.");
                if (!entries.TryAdd(placement.ClientId, placement))
                    throw new InvalidOperationException("Duplicate service client reservation.");
            }

            // Even unused or retired reservations must remain at their original logical coordinates.
            // Current lifecycle state belongs to the persistent directory, not this inventory.
            if (previous is not null)
            {
                foreach (var old in previous.Placements)
                {
                    if (!entries.TryGetValue(old.ClientId, out var current) || current != old)
                        throw new InvalidOperationException("A published service client reservation cannot be removed or reassigned.");
                }
            }

            var sorted = Array.AsReadOnly(entries.Values.OrderBy(p => p.ClientId, StringComparer.Ordinal).ToArray());
            var parentHash = previous?.Sha256;
            var fingerprint = ComputeFingerprint(canonicalIssuer, revision, parentHash, sorted);
            return new ServiceClientInventorySnapshot(canonicalIssuer, revision, parentHash, sorted, fingerprint);
        }

        /// <summary>
        /// Create a registry only for the independently trusted issuer/revision/content pin.
        /// A pin read from the candidate itself is not a trusted publication decision.
        /// </summary>
        public ConfiguredServiceClientPlacementRegistry CreatePinnedRegistry(string expectedIssuer,
            long expectedRevision, string expectedSha256, IAuthenticationClientRegistry humanClients)
        {
            if (!string.Equals(Issuer, expectedIssuer, StringComparison.Ordinal) ||
                Revision != expectedRevision ||
                !string.Equals(Sha256, expectedSha256, StringComparison.Ordinal))
                throw new InvalidOperationException("Service client inventory does not match the trusted publication pin.");

            return new ConfiguredServiceClientPlacementRegistry(Placements, humanClients);
        }

        private static string ComputeFingerprint(string issuer, long revision, string? predecessor,
            IReadOnlyList<ServiceClientPlacement> placements)
        {
            using var stream = new MemoryStream();
            using (var writer = new Utf8JsonWriter(stream))
            {
                // Versioned canonical format: fixed property order, sorted client IDs, UTF-8 JSON,
                // no status, physical destination, connection reference or secret.
                writer.WriteStartObject();
                writer.WriteString("format", "identity-service-client-inventory-v1");
                writer.WriteString("issuer", issuer);
                writer.WriteNumber("revision", revision);
                writer.WriteString("predecessorSha256", predecessor);
                writer.WriteStartArray("placements");
                foreach (var placement in placements)
                {
                    writer.WriteStartObject();
                    writer.WriteString("registrationId", placement.RegistrationId.ToString("D"));
                    writer.WriteString("identityScopeId", placement.Principal.IdentityScopeId.ToString("D"));
                    writer.WriteString("servicePrincipalId", placement.Principal.ServicePrincipalId.ToString("D"));
                    writer.WriteString("applicationKey", placement.Application.Value);
                    writer.WriteEndObject();
                }
                writer.WriteEndArray();
                writer.WriteEndObject();
            }

            return Convert.ToHexString(SHA256.HashData(stream.ToArray())).ToLowerInvariant();
        }
    }
}
