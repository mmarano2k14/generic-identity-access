using IdentityAccess.Application.Authentication;
using IdentityAccess.Application.Routing;

namespace IdentityAccess.Infrastructure.Authentication
{
    /// <summary>
    /// Internal, operation-bound evidence of successful service authentication admission.
    /// Not an access token, a human session, a grant or a reusable authorization decision.
    /// Future token issuance must revalidate its lifetime, placement and directory state.
    /// </summary>
    internal sealed record ServiceAuthenticationAdmission(
        string Issuer,
        long InventoryRevision,
        string InventorySha256,
        ResolvedDatabaseRoute Route,
        ServiceClientPlacement Placement,
        Guid KeyId,
        string PublicKeySha256,
        Guid AssertionId,
        DateTimeOffset IssuedAt,
        DateTimeOffset NotBefore,
        DateTimeOffset ExpiresAt,
        long PrincipalVersion,
        long ClientVersion,
        long KeyVersion,
        DateTimeOffset AdmittedAt)
    {
        public override string ToString() => "ServiceAuthenticationAdmission [server-only evidence]";
    }
}
