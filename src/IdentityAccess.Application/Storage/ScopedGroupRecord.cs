namespace IdentityAccess.Application.Storage
{
    /// <summary>Native group available for resource-scoped assignment.</summary>
    public sealed record ScopedGroupRecord(Guid GroupId, string DisplayName, long Version);
}
