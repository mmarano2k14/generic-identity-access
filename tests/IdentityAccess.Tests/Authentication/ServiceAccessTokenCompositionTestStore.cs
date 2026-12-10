using IdentityAccess.Application.Authentication;
using IdentityAccess.Application.Routing;

namespace IdentityAccess.Tests.Authentication
{
    /// <summary>Controlled storage double for composition and failure-boundary tests.</summary>
    internal sealed class ServiceAccessTokenCompositionTestStore : IServiceAccessTokenStore
    {
        public ServiceAccessTokenRegistration? Registration { get; private set; }
        public string? Digest { get; private set; }
        public bool IssueResult { get; set; } = true;
        public bool SuppressLookup { get; set; }
        public bool Revoked { get; private set; }
        public Exception? IssueFailure { get; set; }
        public Exception? LookupFailure { get; set; }
        public Action? AfterIssue { get; set; }
        public Action? AfterLookup { get; set; }
        public Func<ServiceAccessTokenRegistration, ServiceAccessTokenRegistration>? OverrideLookup { get; set; }
        public int IssueCalls { get; private set; }
        public int LookupCalls { get; private set; }
        public List<ResolvedDatabaseRoute> Routes { get; } = [];

        public Task<bool> TryIssueAsync(ResolvedDatabaseRoute route, ServiceAccessTokenProfile profile,
            ServiceAccessTokenRegistration registration, string tokenSha256, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Routes.Add(route);
            IssueCalls++;
            if (IssueFailure is { } failure)
                throw failure;
            if (!IssueResult)
                return Task.FromResult(false);
            Registration = registration;
            Digest = tokenSha256;
            AfterIssue?.Invoke();
            return Task.FromResult(true);
        }

        public Task<ServiceAccessTokenRegistration?> FindCurrentAsync(ResolvedDatabaseRoute route,
            ServiceAccessTokenProfile profile, ServiceClientPlacement placement, string tokenSha256,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Routes.Add(route);
            LookupCalls++;
            if (LookupFailure is { } failure)
                throw failure;
            var current = Registration;
            if (SuppressLookup || Revoked || current is null || current.Placement != placement ||
                current.Issuer != profile.Issuer || current.Audience != profile.Audience || Digest != tokenSha256)
                return Task.FromResult<ServiceAccessTokenRegistration?>(null);
            var result = OverrideLookup?.Invoke(current) ?? current;
            AfterLookup?.Invoke();
            return Task.FromResult<ServiceAccessTokenRegistration?>(result);
        }

        public Task<bool> TryRevokeAsync(ResolvedDatabaseRoute route, ServiceClientPlacement placement,
            Guid tokenId, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (Revoked || Registration is not { } current ||
                current.Placement != placement || current.TokenId != tokenId)
                return Task.FromResult(false);
            Revoked = true;
            return Task.FromResult(true);
        }
    }
}
