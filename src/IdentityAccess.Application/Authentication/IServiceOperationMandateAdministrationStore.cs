using IdentityAccess.Application.Routing;
using IdentityAccess.Application.Security;

namespace IdentityAccess.Application.Authentication
{
    // A missing review never means permanent. Only an explicit review may change the lifetime.
    public sealed record ReviewedMandateValidity(DateTimeOffset? ExpiresAt);

    /// <summary>Server-only, explicitly admitted human mutation boundary.
    /// For import, expected is the reviewed configured baseline and no row may exist.
    /// For activation/revocation, expected is the exact retained head. All mutations
    /// require transactional actor evidence. Conflicts and uncertain outcomes
    /// propagate; no retry or fallback. No authority is established by this port.</summary>
    public interface IServiceOperationMandateAdministrationStore
    {
        Task<ServiceOperationMandateHead> RenewGovernedAsync(ResolvedDatabaseRoute route,
            ServiceOperationMandateHead expected, ReviewedMandateValidity validity,
            ServiceOperationMandateMutationActor actor, CancellationToken cancellationToken) =>
            throw new NotSupportedException("Explicit renewal is unavailable in this store.");

        Task<ServiceOperationMandateHead> AppendGovernedAsync(ResolvedDatabaseRoute route,
            ServiceOperationMandateHead expected, ServiceOperationMandateEventKind transition,
            int? durationMinutes, ServiceOperationMandateMutationActor actor, CancellationToken cancellationToken);
    }
}
