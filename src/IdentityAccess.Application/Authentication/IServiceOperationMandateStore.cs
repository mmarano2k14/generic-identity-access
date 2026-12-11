using IdentityAccess.Application.Routing;

namespace IdentityAccess.Application.Authentication
{
    /// <summary>
    /// Server-only read boundary. Resolve the latest event within the exact trusted
    /// identity scope and application on the supplied route. Never select an older
    /// version on failure, expiry or revocation. Null means no matching head;
    /// storage failures propagate. This interface does not administer or authorize.
    /// </summary>
    public interface IServiceOperationMandateStore
    {
        Task<ServiceOperationMandateHead?> GetHeadAsync(ResolvedDatabaseRoute route,
            Guid mandateId, CancellationToken cancellationToken);
    }
}
