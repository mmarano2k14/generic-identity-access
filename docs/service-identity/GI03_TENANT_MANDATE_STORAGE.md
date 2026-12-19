# GI-03 — Isolated tenant mandate storage

GI-02 was reported green by the operator. This pack keeps the candidate outside the embedded migration directory. The application, SDK and migration catalogue remain unchanged. Candidate 0040 follows the 39 embedded migrations. No application has authority to use this candidate.

Run from the repository root using Node 24 and Docker with Linux containers.

```powershell
node .\scripts\service-identity\qualify-gi03.mjs --docker
```

The harness starts a disposable postgres:17-alpine container with no network, published ports or host filesystem mounts. The image may need downloading. All SQL travels via docker exec and the private Unix socket. The harness never accepts a database connection string. The container has a ten-minute lifetime and is removed with its anonymous volumes in cleanup.

## Invariants

A stream belongs to one Identity scope, application, principal, registration and tenant. The parent stream adds the operation key. Membership and service exclusion add a concrete resource. Per-operation selection adds both. The four latest events must be read in a coherent snapshot before deciding. Always resolve the latest revision before inspecting state. The expected revision is encoded as the proposed next revision. The trigger rejects gaps and the unique index arbitrates races. A failed concurrent writer must refresh and obtain a new review.

Membership binds exact type, external identifier, model, manifest and resource version. A missing or stale membership cannot imply inheritance. Active parents require live service, tenant and model checks at admission. Service exclusions survive membership removal and parent replacement. Clearing a service exclusion is separate from enrollment. A direct selection, inherited selection or operation exclusion is a recorded policy choice, never a permission. An expired direct head cannot be bypassed by selecting inheritance. GI-04 must check direct history and reject unresolved transitions. GI-06 must require authorized, audited review before changes including readmission.

A parent begins at version one. Standing lifetimes have null expiry and cannot renew. Temporary lifetimes are bounded to 24 hours with explicit non-overlapping successors. Revocation is terminal for that parent ID and preserves its validity interval. Replacement requires a different ID. Never interpret a retained head as a live grant.

## Evidence and remaining work

The shared SQL exercise ran locally against a new PostgreSQL 19 cluster via a Node PostgreSQL transport. All 37 existing migration files ran before an exact standing V1 fixture. The candidate was rolled back, checked absent and reapplied. The test compares the V1 head, checks 16 negative cases, verifies 11 durable events and 11 transactional mutation rows, and requires one winner across two competing sessions. The transport accepts either a stale-revision rejection or a uniqueness conflict. This race does not establish a production commit fence.

The Docker 17 transport requires separate confirmation. These checks cover schema and event integrity with synthetic parents, not authenticated administrative writes, live service RBAC or deployment rollback. The shared mutation ledger is not a substitute for human audit. GI-04 should add the scoped reader and resolver, GI-05 the admission and revision checks. Do not promote the candidate into the live migration directory during the demo freeze.
