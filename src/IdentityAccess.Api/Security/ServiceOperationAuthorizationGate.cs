using IdentityAccess.Authorization;
using IdentityAccess.Application.Security;
using IdentityAccess.Application.Storage;
using IdentityAccess.Domain;
using IdentityAccess.Infrastructure.Authentication;

namespace IdentityAccess.Api.Security
{
    /// <summary>
    /// Isolated host composition. The host supplies explicitly configured operations and
    /// resolves the actual business target before calling this gate. No public endpoint,
    /// DI activation, operation executor or caller-controlled grant context is introduced.
    /// </summary>
    internal sealed class ServiceOperationAuthorizationGate
    {
        private readonly ServiceAccessTokenService authentication;
        private readonly ServiceCapabilityAuthorizationEvaluator authorization;
        private readonly IServiceAuthorizationAuditWriter audit;
        private readonly Dictionary<(string Operation, Guid Scope, ApplicationKey Application), ServiceOperationDefinition>
            operations = new();

        internal ServiceOperationAuthorizationGate(ServiceAccessTokenService authentication,
            ServiceCapabilityAuthorizationEvaluator authorization, IEnumerable<ServiceOperationDefinition> definitions,
            IServiceAuthorizationAuditWriter audit)
        {
            ArgumentNullException.ThrowIfNull(authentication);
            ArgumentNullException.ThrowIfNull(authorization);
            ArgumentNullException.ThrowIfNull(definitions);
            this.authentication = authentication;
            this.authorization = authorization;
            this.audit = audit ?? throw new ArgumentNullException(nameof(audit));

            foreach (var definition in definitions)
            {
                ArgumentNullException.ThrowIfNull(definition);
                if (!operations.TryAdd((definition.OperationKey, definition.Model.IdentityScopeId,
                    definition.Model.Application), definition))
                    throw new InvalidOperationException("Duplicate service operation definition.");
            }
        }

        /// <summary>
        /// The operation key is selected by the trusted host handler; tenant and resource
        /// references must be the resolved actual target, not an unverified payload.
        /// Only the bearer identifies the actor. The returned admission is not continuing
        /// authorization for a subsequent effect.
        /// </summary>
        internal Task<ServiceOperationAuthorizationResult> AuthorizeAsync(string? bearer, string operationKey,
            TenantReference tenant, ResourceScopeReference? targetScope, CancellationToken cancellationToken) =>
            AuthorizeCoreAsync(bearer, operationKey, tenant, targetScope, null, cancellationToken);

        internal Task<ServiceOperationAuthorizationResult> AuthorizeMandateAsync(string? bearer,
            ServiceOperationMandate mandate, IResourceScopeStore store, TimeProvider clock,
            CancellationToken cancellationToken,
            Func<AuthenticatedServiceTokenContext, CancellationToken, Task<bool>>? registryCheck = null)
        {
            ArgumentNullException.ThrowIfNull(mandate);
            ArgumentNullException.ThrowIfNull(store);
            ArgumentNullException.ThrowIfNull(clock);
            return AuthorizeCoreAsync(bearer, mandate.Operation.OperationKey, mandate.Target.Tenant,
                mandate.Target, new MandateFence(clock, mandate.IsCurrent,
                    (actor, operation, ct) => mandate.ReadScopeVersionAsync(actor, operation, store, clock, ct),
                    registryCheck), cancellationToken);
        }

        internal async Task<EffectiveMandateResult> AuthorizeEffectiveMandateAsync(string? bearer,
            ServiceMandatePolicy policy, ResourceScopeReference target, ResourceScopeTypeKey type,
            string externalId, CancellationToken token)
        {
            var check = new ServiceMandateAdmissionCheck(policy, target, type, externalId);
            var fence = new MandateFence(policy.Clock, check.IsCurrent, check.ReadScopeAsync,
                check.ConfirmAsync, check);
            var result = await AuthorizeCoreAsync(bearer, policy.Operation.OperationKey, target.Tenant,
                target, fence, token).ConfigureAwait(false);
            return new(result, result.Admission is null ? null : check.Proof);
        }

        private sealed record MandateFence(TimeProvider Clock, Func<DateTimeOffset, bool> IsCurrent,
            Func<AuthenticatedServiceTokenContext, ServiceOperationDefinition, CancellationToken, Task<long?>> ReadScope,
            Func<AuthenticatedServiceTokenContext, CancellationToken, Task<bool>>? RegistryCheck,
            ServiceMandateAdmissionCheck? Effective = null)
        {
            internal async Task<long?> ReadAsync(AuthenticatedServiceTokenContext actor,
                ServiceOperationDefinition operation, CancellationToken token)
            {
                if (RegistryCheck is not null && !await RegistryCheck(actor, token).ConfigureAwait(false))
                    return null;
                return await ReadScope(actor, operation, token).ConfigureAwait(false);
            }
        }

        private async Task<ServiceOperationAuthorizationResult?> ConfirmRegistryAsync(MandateFence? fence,
            AuthenticatedServiceTokenContext actor, ServiceOperationDefinition operation, TenantReference tenant,
            ResourceScopeReference? target, CancellationToken token)
        {
            if (fence?.RegistryCheck is not { } confirm) return null;
            try
            {
                if (await confirm(actor, token).ConfigureAwait(false))
                    return null;
                return await RecordAsync(fence, actor, operation, tenant, target,
                    ServiceOperationAuthorizationResult.Denied(), token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { throw; }
            catch
            {
                return await RecordAsync(fence, actor, operation, tenant, target,
                    ServiceOperationAuthorizationResult.Unavailable(ServiceOperationAuthorizationFailure.AuthorizationUnavailable),
                    token).ConfigureAwait(false);
            }
        }

        private async Task<ServiceOperationAuthorizationResult> AuthorizeCoreAsync(string? bearer, string operationKey,
            TenantReference tenant, ResourceScopeReference? targetScope, MandateFence? fence,
            CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(tenant);
            cancellationToken.ThrowIfCancellationRequested();

            AuthenticatedServiceTokenContext? actor;
            try
            {
                actor = await authentication.TryAuthenticateAsync(bearer, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { throw; }
            catch
            {
                return ServiceOperationAuthorizationResult.Unavailable(
                    ServiceOperationAuthorizationFailure.AuthenticationUnavailable);
            }

            cancellationToken.ThrowIfCancellationRequested();
            if (actor is null)
                return ServiceOperationAuthorizationResult.Unauthenticated();

            ServiceOperationDefinition? operation = null;
            if (string.IsNullOrEmpty(operationKey) ||
                !operations.TryGetValue((operationKey, actor.Principal.IdentityScopeId, actor.Application),
                    out operation) ||
                tenant.IdentityScopeId != actor.Principal.IdentityScopeId ||
                operation.RequiresResource != (targetScope is not null) ||
                (targetScope is not null &&
                    (targetScope.Tenant != tenant || targetScope.Application != actor.Application)))
                return await RecordAsync(fence, actor, operation, tenant, targetScope,
                    ServiceOperationAuthorizationResult.Denied(), cancellationToken).ConfigureAwait(false);

            long? scopeVersion = null;
            if (fence is not null)
            {
                try
                {
                    scopeVersion = await fence.ReadAsync(actor, operation, cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException) { throw; }
                catch
                {
                    return await RecordAsync(fence, actor, operation, tenant, targetScope,
                        ServiceOperationAuthorizationResult.Unavailable(ServiceOperationAuthorizationFailure.AuthorizationUnavailable),
                        cancellationToken).ConfigureAwait(false);
                }
                if (scopeVersion is null)
                    return await RecordAsync(fence, actor, operation, tenant, targetScope,
                        ServiceOperationAuthorizationResult.Denied(), cancellationToken).ConfigureAwait(false);
            }

            var request = new ServiceAuthorizationRequest(actor.Principal, tenant, operation.Model,
                operation.ManifestSha256, operation.RbacProject, operation.RbacNamespace,
                operation.Capability, targetScope);

            IdentityAuthorizationResult evaluated;
            try
            {
                evaluated = await authorization.EvaluateConfirmedOnRouteAsync(request, actor.Route, cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (OperationCanceledException) { throw; }
            catch
            {
                return await RecordAsync(fence, actor, operation, tenant, targetScope,
                    ServiceOperationAuthorizationResult.Unavailable(ServiceOperationAuthorizationFailure.AuthorizationUnavailable),
                    cancellationToken).ConfigureAwait(false);
            }

            cancellationToken.ThrowIfCancellationRequested();
            if (evaluated.Decision == IdentityAuthorizationDecision.Denied)
                return await RecordAsync(fence, actor, operation, tenant, targetScope,
                    ServiceOperationAuthorizationResult.Denied(), cancellationToken).ConfigureAwait(false);
            if (evaluated.Decision != IdentityAuthorizationDecision.Allowed)
                return await RecordAsync(fence, actor, operation, tenant, targetScope,
                    ServiceOperationAuthorizationResult.Unavailable(ServiceOperationAuthorizationFailure.AuthorizationUnavailable, evaluated),
                    cancellationToken).ConfigureAwait(false);

            // A slow RBAC evaluation cannot carry an expired/revoked bearer forward.
            // Recheck the exact token on the original trusted route, not a new resolution.
            AuthenticatedServiceTokenContext? current;
            try
            {
                current = await authentication.RevalidateOnRouteAsync(bearer, actor, cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (OperationCanceledException) { throw; }
            catch
            {
                return await RecordAsync(fence, actor, operation, tenant, targetScope,
                    ServiceOperationAuthorizationResult.Unavailable(ServiceOperationAuthorizationFailure.AuthenticationUnavailable),
                    cancellationToken).ConfigureAwait(false);
            }

            cancellationToken.ThrowIfCancellationRequested();
            if (current is null)
                return await RecordAsync(fence, actor, operation, tenant, targetScope,
                    ServiceOperationAuthorizationResult.Unauthenticated(), cancellationToken).ConfigureAwait(false);

            var registryBeforeAudit = await ConfirmRegistryAsync(fence, current, operation, tenant, targetScope, cancellationToken)
                .ConfigureAwait(false);
            if (registryBeforeAudit is not null) return registryBeforeAudit;

            var recorded = await RecordAsync(fence, current, operation, tenant, targetScope,
                ServiceOperationAuthorizationResult.Allowed(
                    new ServiceOperationAdmission(operation.OperationKey, current, request, Guid.NewGuid())),
                cancellationToken).ConfigureAwait(false);
            if (recorded.Decision != ServiceOperationAuthorizationDecision.Allowed)
                return recorded;

            // The mandate's exact registered resource must still match on the same route.
            // The earlier allowed audit records the RBAC evaluation, not an execution lease.
            if (fence is not null)
            {
                long? confirmedVersion;
                try
                {
                    confirmedVersion = await fence.ReadAsync(current, operation, cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException) { throw; }
                catch
                {
                    return await RecordAsync(fence, current, operation, tenant, targetScope,
                        ServiceOperationAuthorizationResult.Unavailable(ServiceOperationAuthorizationFailure.AuthorizationUnavailable),
                        cancellationToken).ConfigureAwait(false);
                }
                if (confirmedVersion != scopeVersion || confirmedVersion is null)
                    return await RecordAsync(fence, current, operation, tenant, targetScope,
                        ServiceOperationAuthorizationResult.Denied(), cancellationToken).ConfigureAwait(false);
            }

            // The audit write may take time. Do not deliver an admission if the same
            // credential is no longer current after its evaluation was recorded.
            try
            {
                var final = await authentication.RevalidateOnRouteAsync(bearer, current, cancellationToken)
                    .ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();
                if (final is null)
                    return ServiceOperationAuthorizationResult.Unauthenticated();
                if (fence is not null && !fence.IsCurrent(fence.Clock.GetUtcNow()))
                    return await RecordAsync(fence, final, operation, tenant, targetScope,
                        ServiceOperationAuthorizationResult.Denied(), cancellationToken).ConfigureAwait(false);
                var registryFinal = await ConfirmRegistryAsync(fence, final, operation, tenant, targetScope, cancellationToken)
                    .ConfigureAwait(false);
                if (registryFinal is not null) return registryFinal;
                cancellationToken.ThrowIfCancellationRequested();
                if (fence?.RegistryCheck is not null)
                {
                    if (final.Registration.ExpiresAt <= fence.Clock.GetUtcNow())
                        return ServiceOperationAuthorizationResult.Unauthenticated();
                    if (!fence.IsCurrent(fence.Clock.GetUtcNow()))
                        return await RecordAsync(fence, final, operation, tenant, targetScope,
                            ServiceOperationAuthorizationResult.Denied(), cancellationToken).ConfigureAwait(false);
                }
                return ServiceOperationAuthorizationResult.Allowed(new ServiceOperationAdmission(operation.OperationKey, final, request,
                    recorded.Admission!.AuditEventId));
            }
            catch (OperationCanceledException) { throw; }
            catch
            {
                return ServiceOperationAuthorizationResult.Unavailable(ServiceOperationAuthorizationFailure.AuthenticationUnavailable);
            }
        }

        private async Task<ServiceOperationAuthorizationResult> RecordAsync(MandateFence? fence, AuthenticatedServiceTokenContext actor,
            ServiceOperationDefinition? operation, TenantReference tenant, ResourceScopeReference? target,
            ServiceOperationAuthorizationResult result, CancellationToken cancellationToken)
        {
            var safeTenant = tenant.IdentityScopeId == actor.Principal.IdentityScopeId ? tenant : null;
            var safeTarget = target is not null && safeTenant is not null && target.Tenant == safeTenant &&
                target.Application == actor.Application ? target : null;

            var decision = result.Decision switch
            {
                ServiceOperationAuthorizationDecision.Allowed => ServiceAuthorizationAuditDecision.Allowed,
                ServiceOperationAuthorizationDecision.Denied => ServiceAuthorizationAuditDecision.Denied,
                ServiceOperationAuthorizationDecision.Unauthenticated => ServiceAuthorizationAuditDecision.Unauthenticated,
                _ => ServiceAuthorizationAuditDecision.TechnicalFailure
            };
            ServiceAuthorizationAuditFailure? failure = result.Failure switch
            {
                ServiceOperationAuthorizationFailure.AuthenticationUnavailable => ServiceAuthorizationAuditFailure.AuthenticationUnavailable,
                ServiceOperationAuthorizationFailure.AuthorizationUnavailable => ServiceAuthorizationAuditFailure.AuthorizationUnavailable,
                _ => null
            };

            try
            {
                var eventId = result.Admission?.AuditEventId ?? Guid.NewGuid();
                var auditEvent = new ServiceAuthorizationAuditEvent(eventId, actor.Registration.Placement,
                    actor.TokenId, operation is null ? null : new ApplicationKey(operation.OperationKey),
                    operation?.Model, operation?.Capability, safeTenant, safeTarget, decision, failure);
                if (!await audit.TryWriteAsync(actor.Route, auditEvent, cancellationToken).ConfigureAwait(false))
                    return ServiceOperationAuthorizationResult.Unavailable(ServiceOperationAuthorizationFailure.AuditUnavailable);
                if (fence?.Effective is { } effective &&
                    !await effective.RecordAsync(actor, eventId, result.Decision, cancellationToken).ConfigureAwait(false))
                    return ServiceOperationAuthorizationResult.Unavailable(ServiceOperationAuthorizationFailure.AuditUnavailable);
                cancellationToken.ThrowIfCancellationRequested();
                return result;
            }
            catch (OperationCanceledException) { throw; }
            catch
            {
                return ServiceOperationAuthorizationResult.Unavailable(ServiceOperationAuthorizationFailure.AuditUnavailable);
            }
        }
    }
}
