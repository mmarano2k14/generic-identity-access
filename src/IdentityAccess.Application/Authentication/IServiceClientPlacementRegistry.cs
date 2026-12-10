namespace IdentityAccess.Application.Authentication
{
    /// <summary>One trusted, issuer-wide logical client placement inventory. Never populated from JWT claims.</summary>
    public interface IServiceClientPlacementRegistry
    {
        bool TryGet(string clientId, out ServiceClientPlacement placement);
    }
}
