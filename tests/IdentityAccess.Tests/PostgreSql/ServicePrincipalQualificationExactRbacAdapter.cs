#if SERVICE_IDENTITY_NATIVE_QUALIFICATION
using IdentityAccess.Rbac;

namespace IdentityAccess.Tests.PostgreSql
{
    /// <summary>Explicit test double for exact fixture grants only; not a production RBAC implementation.</summary>
    internal sealed class ServicePrincipalQualificationExactRbacAdapter : IRbacAuthorizationAdapter
    {
        public ValueTask<RbacAuthorizationResult> AuthorizeAsync(RbacAuthorizationRequest request,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var capability = request.Capability;
            var exact = $"trn:{request.Project}:{request.Namespace}:{capability.Resource}:{capability.Feature}:{capability.Action}";
            return ValueTask.FromResult(request.GrantedTrns.Contains(exact, StringComparer.Ordinal)
                ? RbacAuthorizationResult.Allow()
                : RbacAuthorizationResult.Deny());
        }
    }
}
#endif
