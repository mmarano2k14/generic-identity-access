#if SERVICE_IDENTITY_NATIVE_QUALIFICATION
using IdentityAccess.Rbac;

namespace IdentityAccess.Tests.PostgreSql
{
    /// <summary>Controlled mutation between grant evaluation and confirmation, only in scratch qualification.</summary>
    internal sealed class ServiceOperationNativeRbacGate(Func<CancellationToken, Task> afterAllow)
        : IRbacAuthorizationAdapter
    {
        private readonly ServicePrincipalQualificationExactRbacAdapter inner = new();

        public async ValueTask<RbacAuthorizationResult> AuthorizeAsync(RbacAuthorizationRequest request,
            CancellationToken cancellationToken)
        {
            var result = await inner.AuthorizeAsync(request, cancellationToken).ConfigureAwait(false);
            if (result.Decision == RbacAuthorizationDecision.Allowed)
                await afterAllow(cancellationToken).ConfigureAwait(false);
            return result;
        }
    }
}
#endif
