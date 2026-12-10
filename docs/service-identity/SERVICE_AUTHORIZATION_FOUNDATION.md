# SI-04a — Explicit service policy assignment and RBAC projection foundation

**Date:** 2026-12-10  
**Status:** SI-04a ALL GREEN reported by operator. SI-04b persistent service assignment/projection candidate delivered; new qualification pending.

## Separation of authority

Service authentication establishes non-human identity. Authorization checks explicitly assigned capabilities. A consumer-owned processing mandate remains independently required for any business action. Neither a service token nor an assignment coordinate proves that an operation is currently authorized.

This increment introduces server-side assignment and projection contracts and an isolated authorization evaluator. It does not connect the authenticated token context to resource execution, expose a service administration operation, persist assignments, or activate a new endpoint.

## Assignment model

ServicePolicyAssignment binds a distinct assignment ID and ServicePrincipalReference to one tenant, application, immutable managed-policy version, immutable application security-model version, and optional exact resource scope. It is not a human SubjectReference, tenant membership or group membership. A null target scope denotes tenant-level operations only in the initial service profile; a non-null resource must match exactly. No automatic inheritance, descendants expansion, or conversion of tenant-level grants into resource-level grants is allowed.

AssignedServiceCapabilityGrant preserves assignment version, statement identifier, published managed-policy provenance and capability pattern. Its constructor rejects an unpublished policy or mismatched version/model. These typed values validate structure only; the actual current publication, assignment lifecycle and resource ownership must be enforced by a future persistent reader.

IServiceAssignedCapabilityReader is the trusted route-bound projection contract. The future PostgreSQL provider must filter active principal, tenant, service assignment, resource and policy/model state in the exact routed database. Human memberships and user group grants must not participate.

## Reuse of existing RBAC

ServiceAuthorizationRequest is internal server input, not an HTTP-bound contract. Its principal must eventually be derived from fresh service authentication; its requested capability, model fingerprint and RBAC contexts must originate from trusted operation configuration. Target tenant/resource ownership must be established by the consumer or the corresponding trusted resource authority.

ServiceCapabilityAuthorizationEvaluator checks exact logical routing, registered model/version, expected manifest fingerprint (including recomputation), project/namespace and declared concrete capability. It asks the service grant projection reader for exactly one principal, tenant, application, model and resource boundary. If any projected grant has inconsistent coordinates, the entire result fails closed. Empty projections deny without invoking the adapter.

The existing CapabilityGrantAuthorizationEvaluator, RbacTrnCompiler and IRbacAuthorizationAdapter remain the only TRN compilation and wildcard decision path. No new wildcard evaluator is introduced. The existing typed outcomes distinguish Allowed, Denied and TechnicalFailure. Cancellation propagates.

The authorization evaluator is not yet bound to a live authenticated context or a current persistent grant reader. A positive test-double result is not an operational permission. In particular, a manifest-declared capability must not be assumed to be service-eligible; an explicitly trusted service-operation admission gate remains necessary before integration with resource endpoints. Human identity-scope administration is not exposed to services.

## Qualification

- 16 assignment/projection cases: exact coordinates, invalid identifiers and foreign scope/application/resource, published policy and statement provenance.
- 35 evaluator cases: trusted manifest and routing, declaration gate, exact tenant/resource scope, mixed foreign projections, empty grants, compiled TRN delegation, external denial and technical failures, cancellation.
- Total: 51 focused ordinary cases plus full ordinary regression. The adapter tests use the existing test doubles; they verify delegation, not external binary conformance or a live authorization path.
- No new migration or PostgreSQL qualification is required for this source-only increment. Existing migrations 0001–0032 and human behavior remain unchanged.

Run scripts/service-identity/qualify-service-authorization.ps1 from the development/service-identity worktree. The filter uses fully qualified class prefixes and the fresh TRX must contain exactly 51 passing cases.

## Next gates

SI-04b: explicit durable service assignment lifecycle and current-state projection, referencing existing managed policy/model tables and exact tenant/resource authority. Stage migration separately and qualify actual persistence, concurrent revocation, stale versions and cross-scope exclusion.

SI-04c: bind fresh service-token authentication to a trusted service-eligible operation and exact resource target, consume the persistent projection through this evaluator, preserve typed outcomes and service audit attribution, and qualify the actual external adapter integration. A positive authorization check is point-in-time; subsequent business execution must handle revocation and the separate consumer-owned mandate.

SI-05 and SI-06 remain SDK/admin and consumer integration. Operational migration, route coordination, public protocol activation, rate limits, retention and deployment qualification remain open.

## SI-04b follow-up

The [persistent service assignment authority](PERSISTENT_SERVICE_POLICY_ASSIGNMENTS.md) now implements staged assignment persistence and current-state projection using existing managed policies. Earlier foundation-only statements describe the preceding gate. Service-token-bound authorization, governed administration and external adapter qualification remain open.
