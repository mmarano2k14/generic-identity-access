using IdentityAccess.Application.Routing;
using IdentityAccess.Application.Security;

namespace IdentityAccess.Application.Authentication
{
    /// <summary>Server-only, explicitly admitted human mutation boundary.
    /// For import, expected is the reviewed configured baseline and no row may exist.
    /// For activation/revocation, expected is the exact retained head. All mutations
    /// require transactional actor evidence. Conflicts and uncertain outcomes
    /// propagate; no retry or fallback. No authority is established by this port.</summary>
    public interface IServiceOperationMandateAdministrationStore
    {
        Task<ServiceOperationMandateHead> AppendGovernedAsync(ResolvedDatabaseRoute route,
            ServiceOperationMandateHead expected, ServiceOperationMandateEventKind transition,
            int? durationMinutes, ServiceOperationMandateMutationActor actor, CancellationToken cancellationToken);
    }
}
