namespace IdentityAccess.Application.Security
{
    /// <summary>Recorded evaluation outcome, not proof that a business effect occurred.</summary>
    public enum ServiceAuthorizationAuditDecision
    {
        Unauthenticated = 1,
        Denied = 2,
        TechnicalFailure = 3,
        Allowed = 4
    }
}
