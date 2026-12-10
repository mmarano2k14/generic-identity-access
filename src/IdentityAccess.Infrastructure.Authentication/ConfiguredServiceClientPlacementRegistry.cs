using IdentityAccess.Application.Authentication;

namespace IdentityAccess.Infrastructure.Authentication
{
    /// <summary>
    /// Candidate immutable issuer-wide placement index built from server-owned inventory.
    /// No automatic registration, configuration reload or persistent lifecycle state.
    /// </summary>
    internal sealed class ConfiguredServiceClientPlacementRegistry : IServiceClientPlacementRegistry
    {
        private readonly IReadOnlyDictionary<string, ServiceClientPlacement> placements;

        public ConfiguredServiceClientPlacementRegistry(IEnumerable<ServiceClientPlacement> inventory,
            IAuthenticationClientRegistry humanClients)
        {
            ArgumentNullException.ThrowIfNull(inventory);
            ArgumentNullException.ThrowIfNull(humanClients);
            var entries = new Dictionary<string, ServiceClientPlacement>(StringComparer.Ordinal);
            foreach (var placement in inventory)
            {
                ArgumentNullException.ThrowIfNull(placement);
                if (humanClients.TryGet(placement.ClientId, out _))
                    throw new InvalidOperationException("Service client collides with a registered human client.");
                if (!entries.TryAdd(placement.ClientId, placement))
                    throw new InvalidOperationException("Duplicate service client placement.");
            }
            placements = entries;
        }

        public bool TryGet(string clientId, out ServiceClientPlacement placement)
        {
            if (clientId is null || clientId.Length != 36 ||
                !clientId.StartsWith("svc-", StringComparison.Ordinal) ||
                !Guid.TryParseExact(clientId.AsSpan(4), "N", out var registrationId) ||
                registrationId == Guid.Empty ||
                !string.Equals(clientId, "svc-" + registrationId.ToString("N"), StringComparison.Ordinal))
            {
                placement = null!;
                return false;
            }

            return placements.TryGetValue(clientId, out placement!);
        }
    }
}
