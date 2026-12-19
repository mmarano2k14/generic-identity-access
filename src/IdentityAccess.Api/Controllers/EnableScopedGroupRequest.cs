namespace IdentityAccess.Api.Controllers
{
    /// <summary>Explicit versioned shared group activation.</summary>
    public sealed record EnableScopedGroupRequest(long ExpectedVersion);
}
