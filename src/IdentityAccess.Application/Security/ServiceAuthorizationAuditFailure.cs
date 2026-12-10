namespace IdentityAccess.Application.Security
{
    /// <summary>Bounded categories; no arbitrary diagnostics or credential material.</summary>
    public enum ServiceAuthorizationAuditFailure
    {
        AuthenticationUnavailable = 1,
        AuthorizationUnavailable = 2
    }
}
