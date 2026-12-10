# SI-04c1 — Authenticated service authorization composition

**Date:** 2026-12-10  
**Status:** SI-04c1 ALL GREEN reported by operator. SI-04c2a typed authorization audit candidate delivered; new qualification pending.

## Trust and operation boundary

The internal API-host gate accepts a service bearer, a server-selected operation key and the already resolved actual tenant/resource target. It derives the principal, application and immutable database route from fresh service-token authentication. It does not accept a caller-provided principal, database route, grant list, manifest version, fingerprint, or RBAC context.

ServiceOperationDefinition explicitly admits a concrete capability for one logical application and identity scope, one pinned manifest and RBAC context, and either tenant-level or exact-resource operations. Duplicate definitions fail initialization. The Identity Access administration resource is excluded. A manifest-declared capability is not automatically service-eligible. Operation definitions must be supplied by trusted host composition, never an HTTP-bound configuration payload. Consumer resource ownership and the mapping from actual business operations to these resolved targets remain independent requirements; this gate cannot establish the correctness of an arbitrary consumer-supplied target.

The host is the trusted composition root. Authentication infrastructure remains internal; the API assembly is added as a friend assembly to permit this isolated composition without exporting concrete infrastructure types. This is an assembly-level trust decision, not a protection against arbitrary code running in the trusted host.

## Evaluation and confirmation

1. Authenticate the service bearer using the existing pinned inventory, trusted route and current persistent token store.
2. Match an explicit server-owned operation and its exact tenant/resource boundary.
3. Invoke the existing service projection evaluator, manifest verification, TRN compiler and RBAC adapter on the actor's original route.
4. Following an Allowed result, reread the manifest and current service grant projection. The set of grants must match the originally evaluated set, including assignment versions and statement provenance. A changed set denies instead of reusing a stale positive result.
5. Revalidate the same bearer and exact token registration on the original route, with fresh current-state and time checks. No new route resolution, token substitution or positive cache.
6. Only an Allowed result contains an internal operation-bound admission with typed non-human actor and exact request metadata. No bearer or digest is included.

Unauthenticated, Denied and TechnicalFailure are distinct outcomes. Technical authentication and authorization failures are categorized without exposing exception text; cancellation propagates. The existing external RBAC evaluator is not modified. The additional confirmation method is used by this gate only; previous one-read evaluation semantics remain available for existing qualification.

These are sequential point-in-time checks, not a distributed atomic authorization/execution transaction. A grant, token or route may change after its last check. A positive admission must not be cached, serialized, reused as authority, or interpreted as permission for a different operation or a long-running business effect. Operational route fencing, resource ownership, effect-time reauthorization and consumer mandates remain explicit integration obligations.

## Qualification

36 focused ordinary cases cover explicit operation configuration, human-administration exclusion, exact actor and scope binding, unrecognized operations, invalid service credentials, denial vs technical failure, cancellation, no route re-resolution, changed grant sets and token invalidation during confirmation.

The existing scratch PostgreSQL scenario is extended after SI-04b checks. A genuinely signed test assertion is exchanged for a persisted service bearer; the gate consumes real persisted managed policies and assignments. Native checks cover tenant/resource read, write denial, foreign target denial, grant revocation and token revocation between RBAC evaluation and confirmation, and principal suspension. The native scenario still uses the existing exact test adapter; it is not qualification of external RBAC binaries.

The runner checks the single complete native scenario, preceding focused gates, exactly 36 new operation gate cases and full ordinary regression. New execution remains pending.

## Next gates

SI-04c2: typed non-human authorization audit attribution and external Multiplexed RBAC qualification, including wildcard behavior and actual adapter compatibility. Service-operation eligibility remains explicitly server-owned. Governed assignment/token administration, protected protocol endpoints, production dependency registration, SDK and consumer integration remain subsequent work. No new migration, human OIDC change, operational deployment or merge to main.

## SI-04c2a follow-up

[Typed service authorization audit](SERVICE_AUTHORIZATION_AUDIT.md) adds mandatory durable evaluation evidence and post-audit token revalidation. The preceding qualification description records SI-04c1. The real external RBAC binary gate remains SI-04c2b.
