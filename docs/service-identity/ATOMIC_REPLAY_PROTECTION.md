# SI-03c2 — Atomic durable assertion replay consumption (unreleased candidate)

**Date:** 2026-12-10  
**Status:** SI-03c2 ALL GREEN reported by operator. SI-03c3 extends the contract with signed not-before and trusted composition; new execution pending.

## Boundary and source of authority

The isolated SI-03c1 signed proof is not a service identity or an authorization decision. This increment adds the PostgreSQL storage-side replay consumption primitive and staged migration 0031. It is not connected to HTTP, the signed proof verifier, a public protocol contract, production DI or token issuance.

The internal reservation is a storage input, not a proof. Only future trusted composition may build it from a verified assertion, the exact placement and the three directory versions used in verification. SI-03c3 must establish that provenance. The existing multi-database resolver supplies one immutable route; the store rejects scope or application disagreement. It does not discover or re-resolve a destination.

## Atomicity and freshness

A consumption transaction locks the exact principal, client and key in that order. Principal and key shared row locks conflict with lifecycle updates; an exclusive client row lock serializes admissions for the same client. The store requires Active metadata, exact observed versions, registered key fingerprint and a validity interval within the key interval. No reuse of an old positive result after suspension/reactivation is permitted: a changed observed version rejects admission.

The database wall clock is sampled after all locks are acquired, not at transaction start or from caller data. Both assertion interval boundaries are checked again before commit. One receipt per (client registration ID, assertion ID) is enforced by the database independent of key ID. Duplicate, ineligible or expired reservations return false. Exceptions and uncertain commit outcomes are not converted into successful admission. A true result is only a committed storage receipt; it is not a token, actor, or continuing authorization. Issuance and subsequent resource use still require the corresponding fresh checks.

The trusted issuer inventory guarantees one logical client registration per issuer. The database uniqueness key is intentionally registration-wide, even across a configured issuer change, rather than permitting the same assertion ID under a new key or issuer. A single logical registration must not be admitted from different physical authorities. Coordinated common-pin/route activation and safe movement of replay receipts are prerequisites for real multi-instance rollout.

## Migration and retention

0031 is embedded only as a staged resource and reachable through an explicit internal migration path. Ordinary migration discovery remains 0001–0028; 0029 and 0030 source and checksums are unchanged. Earlier migration sets refuse upgraded schemas. No operational migration is applied.

Receipts contain identifiers, observed directory versions and timestamps, never raw assertions, access tokens, private keys or public key material. Update, delete and truncate are refused. This candidate deliberately retains receipts indefinitely rather than introducing unsafe expiry deletion or a cache fallback. This has a storage cost and is not a qualified bounded retention policy. Capacity, cleanup/retention, backup/restore and clock behavior across deployment and recovery require explicit operational review. Receipt storage is not yet the complete secret-safe authentication audit.

## Qualification

15 ordinary cases cover malformed reservation shapes, foreign scope/application, invalid observed versions, cancellation before storage access, and staged schema constraints. The existing opt-in PostgreSQL scenario is extended with 0030->0031 upgrade, historical metadata preservation, old-version-set refusal, twelve competing reservations through two independently constructed store instances and separate native connections, repeat/new store exclusion, key rotation, expiration/future time, inactive or stale versions, mismatched pin and receipt immutability. These are real PostgreSQL storage operations when run locally, not independently hosted service processes or a live authentication endpoint.

The runner verifies one fresh passing native scenario and exactly 15 passing focused contract cases before full ordinary regression. All new execution is pending. Native inputs are synthetic trusted storage metadata: the actual signed proof-to-reservation composition, concurrent lifecycle/commit-failure fault injection, cross-physical-database route handover, performance and operational retention remain unqualified.

## Next

SI-03c3: compose trusted client/key lookup, cryptographic verification, observed directory versions, route-bound atomic replay consumption, typed non-human admission and secret-safe failures. Do not expose an authentication endpoint or issue a token on a storage receipt alone. SI-03d: typed service access-token issuance and current-state validation. SI-04: service-scoped RBAC with separate consumer mandates.

## SI-03c3 follow-up

The replay reservation now resides in the Application authentication boundary and is consumed through a server-only interface. Signed not-before is preserved and checked using the database clock; migration 0031 is unchanged. The composition and its new qualification requirements are documented in [Trusted service authentication](TRUSTED_SERVICE_AUTHENTICATION.md). The preceding SI-03c2 qualification description records the previous gate, not the updated runner counts.
