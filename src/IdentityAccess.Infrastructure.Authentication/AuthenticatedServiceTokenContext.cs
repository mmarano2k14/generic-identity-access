using IdentityAccess.Application.Authentication;
using IdentityAccess.Application.Routing;
using IdentityAccess.Domain;

namespace IdentityAccess.Infrastructure.Authentication
{
    /// <summary>
    /// Server-only non-human identity established by one online token validation.
    /// Never convert this into a human session or treat it as a reusable permission.
    /// No bearer or digest is retained in the context.
    /// </summary>
    internal sealed record AuthenticatedServiceTokenContext(
        ServiceAccessTokenRegistration Registration,
        ResolvedDatabaseRoute Route,
        long CurrentInventoryRevision,
        string CurrentInventorySha256,
        DateTimeOffset ValidatedAt)
    {
        internal ServicePrincipalReference Principal => Registration.Placement.Principal;
        internal ApplicationKey Application => Registration.Placement.Application;
        internal Guid TokenId => Registration.TokenId;

        public override string ToString() => "AuthenticatedServiceTokenContext [server-only identity]";
    }
}
