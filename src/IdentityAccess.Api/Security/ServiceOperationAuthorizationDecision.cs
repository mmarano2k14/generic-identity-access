namespace IdentityAccess.Api.Security
{
    /// <summary>Service-operation admission outcomes, distinct from human administration.</summary>
    internal enum ServiceOperationAuthorizationDecision
    {
        Unauthenticated = 1,
        Denied = 2,
        TechnicalFailure = 3,
        Allowed = 4
    }
}
