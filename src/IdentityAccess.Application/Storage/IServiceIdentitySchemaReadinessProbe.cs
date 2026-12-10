using IdentityAccess.Application.Routing;

namespace IdentityAccess.Application.Storage
{
    /// <summary>
    /// Read-only verification of the complete staged service-identity migration metadata
    /// on a trusted route. Never applies migrations or repairs missing checksums.
    /// </summary>
    public interface IServiceIdentitySchemaReadinessProbe
    {
        Task VerifyAsync(ResolvedDatabaseRoute route, CancellationToken cancellationToken);
    }
}
