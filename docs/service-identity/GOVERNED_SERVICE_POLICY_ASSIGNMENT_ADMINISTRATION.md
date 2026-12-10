# SI-05a1 — Governed service policy assignment administration

**Date:** 2026-12-10  
**Status:** SI-05a1 ALL GREEN reported by operator. SI-05a2 governed service token revocation candidate delivered; new qualification pending.

## Authority boundary

The internal host composition reuses ServicePrincipalAdministrationGuard and the existing identity-scope grant reader, TRN compiler, and external RBAC adapter. Every operation requires the dedicated capability declared by the trusted pinned administration manifest:

- identity-access:service-policy-assignment:read for exact reads and bounded listings.
- identity-access:service-policy-assignment:write for registration, activation and terminal revocation.

The operation requires an authenticated human administration context and explicit identity-scope/application route. The authority is intentionally identity-scope-wide within that application. Tenant-local delegation and service self-administration are not introduced. An unrelated service-principal/client/key permission is not sufficient. A tenant-route request cannot inherit scope administration implicitly. This increment does not modify any shipped manifest or enable production DI/endpoints; the native fixture registers its own manifest.

## Operations

ServicePolicyAssignmentAdministrationOperations derives the assignment ID, identity scope and application from the trusted host operation; the principal, tenant, explicit policy version, explicit model version and optional exact resource target identify the requested assignment. Registration creates a Pending record only, at version one. Existing database constraints and lifecycle triggers remain authoritative for parent existence, current eligibility, published version and resource ownership. No default-policy selection, implicit activation, wildcard persistence extension or tenant/resource inheritance is introduced.

Transitions use the complete immutable assignment coordinates, explicit expected lifecycle state and positive expected row version. Pending may become Active or Revoked; Active may become Revoked. Revocation remains possible when a principal or other parent is inactive. The compare-and-set store rejects stale mutations; database and concurrency failures are not translated into success or silently retried.

Exact reads check returned coordinates and version. A foreign assignment cannot reach storage; a read may return an allowed operation with no matching value, whereas a foreign mutation is denied. Listing is bounded using existing AdministrationPaging (1–200 records; nonnegative offset), ordered by assignment ID and filtered by exact scope/application/principal/tenant. It includes retained revoked records and does not assert that a listed assignment is currently usable. Rows are materialized from the observed database coordinates and verified. No new migration or historical SQL edit is needed.

## Audit

Every write uses the admitted human context and the exact route through the existing guard. The existing activity prerequisite and PostgreSQL session-context propagation supply user/session/client/application/correlation identifiers to the existing transactionally committed security_mutation_events trigger on service_policy_assignments. Service principals are never passed as human UserId values. This is administration mutation audit, distinct from the service's own authorization evaluation audit. As with existing guards, admission is point-in-time; this is not an atomic human authority-revocation/assignment-write transaction.

## Qualification

33 new focused administration cases cover dedicated capability, authentication and exact route, read/write separation, audit actor, pending creation, lifecycle and version checks, foreign coordinates, bounded listing, invalid store readback, cancellation and concurrency failure propagation. Seven additional assignment-store contract cases cover listing boundaries, pagination and cancellation before connection (29 cases total in that class).

The native scratch scenario uses the real pinned Multiplexed RBAC adapter, persistent human scope grants and the existing pooled PostgreSQL connection factory. A clearly identified trusted human-context test double is used, not a live OIDC session. The scenario verifies no-grant and read-only denial, unrelated write capability exclusion, explicit assignment authority, Pending then Active projection, stale-version rejection, exact tenant listings, tenant-route denial, terminal revocation after principal suspension, denial following removal of write authority, retained records and exactly four mutation events with the human actor/session/client/correlation and target provenance.

The runner requires the 17 existing external engine cases, the complete staged PostgreSQL scenario, all previous focused gates (assignment store now 29), exactly 33 new administration cases, and the ordinary solution regression. New execution remains pending.

## Next gates

SI-05a2: governed service token revocation administration and its atomic mutation evidence, separate from service-operation audit. Subsequent gates cover explicit administration manifest/endpoint activation, protected service token transport, SDK and reusable administration surfaces, package compatibility, and consumer integration. Persisted managed-policy wildcards remain a separate reviewed extension. No production endpoint, SDK publication, operational migration, human OIDC change, or merge to main.

## SI-05a2 follow-up

See [Governed service token revocation](GOVERNED_SERVICE_TOKEN_REVOCATION.md) for dedicated token metadata, terminal revocation and exact transactional human mutation evidence. The assignment administration gate remains unchanged in semantics.
