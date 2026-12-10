# SI-04c2a — Typed service authorization audit

**Date:** 2026-12-10  
**Status:** SI-04c2a ALL GREEN reported by operator. SI-04c2b real external RBAC qualification source delivered; actual external/native/regression execution pending.

## Evidence contract

ServiceAuthorizationAuditEvent records an identifier-only evaluation attributable to a previously authenticated service. Its actor is a typed service principal/client placement and token registration ID, never a synthetic UserId or human session. Its operation, model version, capability, tenant/resource coordinates and categorical decision/failure are bounded server-owned metadata. Unknown operation keys and foreign target coordinates are not persisted as trusted metadata. No bearer, digest, assertion, key material, arbitrary diagnostic text or connection information is recorded.

An initially unauthenticated request or an authentication failure before actor establishment has no trusted service actor or route, so it does not produce an actor-attributed event. A service whose token becomes invalid during an evaluation can produce an Unauthenticated event attributed to the established actor. Unattributed ingress telemetry is a separate operational concern.

## Durable evidence and admission

Staged migration 0034 adds service_authorization_events with an exact composite foreign key to the existing service token registration, bounded decision and operation metadata, uniqueness by event ID, an actor/time index, and update/delete/truncate refusal. Existing human security_events and security mutation ledger contracts remain unchanged. Previous migration SQL is unchanged; ordinary discovery remains 0001–0028.

The isolated host gate requires a durable audit writer. Evaluated results with an established actor are recorded on the original resolved route. An unavailable writer, unconfirmed write, or uncertain commit cannot produce an allowed admission. Cancellation propagates. The returned successful admission carries AuditEventId for exact correlation with the persisted event.

After recording an Allowed evaluation, the gate revalidates the same token on the original route before returning admission. Audit rows describe an evaluation at that point, not delivery of an admission or completion of a business effect. An Allowed row may remain when subsequent revalidation, cancellation or response delivery prevents admission. The separate point-in-time grant/token checks do not establish an atomic business transaction, and permission can change after its last check. No positive cache or automatic retry is introduced.

## Qualification

- 19 focused audit contract cases: exact typed metadata, invalid metadata, route guards, cancellation, staged SQL constraints.
- 13 additional operation gate cases: audited allowed/denied/technical/revoked outcomes, omission of untrusted operation and target coordinates, initial unauthenticated exclusion, audit failure, cancellation and post-audit token revalidation. The complete operation gate suite now contains 49 cases.
- Extended native scratch scenario: migration 0034 reentry and historical checksums, exact persisted evaluation and actor counts, admission/event correlation, refusal of incorrect actor provenance, duplicate-event exclusion, immutable evidence, and blocked admission when audit is unavailable.
- The existing native RBAC adapter remains a test fixture in this increment. The actual Multiplexed binaries and wildcard matrix are not qualified by SI-04c2a.

The existing qualify-persistence.ps1 runner checks the complete native scenario, preceding focused gates, exactly 49 operation gate cases, exactly 19 service audit contract cases and full ordinary regression. New execution remains pending.

## Next gate

SI-04c2b: mandatory real external Multiplexed RBAC qualification using explicitly supplied compatible binary distribution, pinned compatibility report, actual service projection and authorization decisions, wildcard/isolation cases and failure handling. No production endpoint activation or deployment is implied. Governed assignment/token administration, audit read access, operational retention and consumer integration remain separate work.

## SI-04c2b follow-up

See [Real Multiplexed RBAC qualification](REAL_MULTIPLEXED_RBAC_QUALIFICATION.md). The complete service operation scenario now requires the actual compatible pinned adapter. The preceding SI-04c2a fixture description records the previous gate. Persistent managed-policy wildcard support is not implied by real engine wildcard conformance.
