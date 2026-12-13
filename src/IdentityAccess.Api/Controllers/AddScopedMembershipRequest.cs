namespace IdentityAccess.Api.Controllers
{
    /// <summary>Reviewed group and scope version pins.</summary>
    public sealed record AddScopedMembershipRequest(long ExpectedGroupVersion, long ExpectedScopeVersion, int ExpectedScopeModelVersion);
}
