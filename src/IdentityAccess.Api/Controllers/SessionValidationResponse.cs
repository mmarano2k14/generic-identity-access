
namespace IdentityAccess.Api.Controllers
{
    /// <summary>
    /// Represents non-secret server-validated session context.
    /// Identity scope and application are resolved by the authentication server,
    /// never supplied by the consumer after login.
    /// </summary>
    public sealed record SessionValidationResponse(
        Guid UserId,
        Guid SessionId,
        DateTimeOffset ExpiresAt,
        AuthenticationAssuranceResponse Assurance,
        Guid IdentityScopeId,
        string ApplicationKey);
}
