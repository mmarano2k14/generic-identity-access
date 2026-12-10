using IdentityAccess.Authorization;

namespace IdentityAccess.Api.Security
{
    internal sealed class ServiceOperationAuthorizationResult
    {
        internal ServiceOperationAuthorizationDecision Decision { get; }
        internal ServiceOperationAdmission? Admission { get; }
        internal ServiceOperationAuthorizationFailure? Failure { get; }
        internal IdentityAuthorizationResult? RbacResult { get; }

        private ServiceOperationAuthorizationResult(ServiceOperationAuthorizationDecision decision,
            ServiceOperationAdmission? admission = null, ServiceOperationAuthorizationFailure? failure = null,
            IdentityAuthorizationResult? rbacResult = null)
        {
            Decision = decision;
            Admission = admission;
            Failure = failure;
            RbacResult = rbacResult;
        }

        internal static ServiceOperationAuthorizationResult Unauthenticated() =>
            new(ServiceOperationAuthorizationDecision.Unauthenticated);

        internal static ServiceOperationAuthorizationResult Denied() =>
            new(ServiceOperationAuthorizationDecision.Denied);

        internal static ServiceOperationAuthorizationResult Unavailable(ServiceOperationAuthorizationFailure failure,
            IdentityAuthorizationResult? rbacResult = null) =>
            new(ServiceOperationAuthorizationDecision.TechnicalFailure, failure: failure, rbacResult: rbacResult);

        internal static ServiceOperationAuthorizationResult Allowed(ServiceOperationAdmission admission) =>
            new(ServiceOperationAuthorizationDecision.Allowed, admission);
    }
}
