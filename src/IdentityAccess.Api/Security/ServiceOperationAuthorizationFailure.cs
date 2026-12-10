namespace IdentityAccess.Api.Security
{
    /// <summary>Safe categorical technical failure codes for the isolated operation gate.</summary>
    internal enum ServiceOperationAuthorizationFailure
    {
        AuthenticationUnavailable = 1,
        AuthorizationUnavailable = 2,
        AuditUnavailable = 3
    }
}
