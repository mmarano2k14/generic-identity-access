# SI-03b2a — Persistent service client and public-key directory

**Date:** 2026-12-10  
**Status:** SI-03b2a and SI-03b2b1 ALL GREEN reported by operator. SQL staged as 0030 outside ordinary discovery; new qualification pending.
**Scope:** structural persistence and native lifecycle qualification only, not governed provisioning or service authentication.

## Placement and persistence ownership

Use the existing server-owned ServiceClientPlacement and immutable ResolvedDatabaseRoute. The application store contract is IServiceClientDirectoryStore. The PostgreSQL implementation requires a trusted IServiceClientPublicKeyValidator; RsaServiceClientPublicKeyValidator delegates to the existing ServiceClientPublicKey profile. There is no second cryptography implementation.

The review SQL at `docs/service-identity/service_client_directory.candidate.sql` requires staged 0029. It is not an embedded migration, not recorded as version 0030, and not discovered by any production migration path. An additive unique constraint on service_principals provides the exact scope/application/principal foreign-key target. No historical SQL file or human identity table changes.

| Table | Responsibility |
| --- | --- |
| service_client_registrations | Stable registration ID, exact principal/application/scope, status, optimistic row version, timestamps |
| service_client_keys | Exact client binding, key ID, canonical public DER, SHA-256 fingerprint, finite validity interval, status, row version, timestamps |

A registration ID is unique within one physical destination. Foreign keys pin the full identity-scope/application/principal/client boundary. Key fingerprint uniqueness within a destination intentionally prevents reusing the same key material under another retained registration or key ID; rotation requires fresh public material. Retired client IDs and revoked keys remain retained. Database uniqueness across independently placed databases and coordinated issuer-wide inventory publication remain unresolved; do not interpret local uniqueness as a global guarantee.

## Store behavior

- Exact client and key reads use every placement coordinate and no fallback query. A missing record returns null.
- Registration creates Pending metadata only. Key creation accepts only Pending, exact registration coordinates and finite, ordered microsecond-precision validity times.
- Public key input is copied before asynchronous storage, validated by the established platform RSA profile and checked against the supplied SHA-256 pin. Readback validates public material again and returns a defensive copy. A database check independently verifies the SHA-256 of stored public bytes; it does not validate ASN.1 or cryptographic policy.
- Lifecycle mutations match both expected status and expected row version. A missing/stale row raises the existing IdentityConcurrencyException. Transitions use the pure ServiceClientLifecycle rules. SQL triggers enforce Pending/version-one insert, immutable coordinates/material/validity, a single version increment, terminal retirement/revocation and retention (no ordinary delete/truncate).
- Metadata states are deliberately independent; an Active client/key is never sufficient when its principal is inactive. No automatic cascade, credential issuance or atomic cross-record authentication decision is introduced. Future governed provisioning must enforce parent lifecycle, inventory consistency and registration authorization; the future authentication gate must read/revalidate current principal/client/key state and prevent replay.
- Existing transactional mutation capture logs exact identifier-only record keys. Public DER, fingerprints, assertions, private keys, credentials and access tokens are excluded from this new record-key projection. The store is internal and not wired into production DI.

## Qualification

Ten new ordinary test cases cover cross-scope/application rejection, exact key binding, pending-only creation, invalid public encoding and fingerprint, timestamp precision, terminal transitions, invalid versions and the non-embedded schema/audit contract.

The existing opt-in native scenario now applies the candidate SQL only in the newly generated local scratch database after all prior SI-02 gates. It exercises actual PostgreSQL client/key repositories, real RSA public-key validation, pending creation, exact foreign keys, same-destination client-ID/public-key uniqueness, cross-scope reads, versioned activation with two competing writers, two independent active keys, terminal revocation, client suspension/reactivation/retirement, stale-version failure, SQL terminal-state and retention checks, readback, and rollback of a client registration and its audit row. It requires exactly 11 committed client/key audit events with exact identifier-only keys (5 + 1 client events and 3 + 2 key events). The candidate normalized SHA-256 is recorded in the native test output. The prior SI-02 migration, directory and governed-administration checks are retained.

Run from the isolated worktree:

```powershell
.\scripts\service-identity\qualify-persistence.ps1
```

The same wrapper requires exactly one passed combined native TRX, restores the ordinary build and runs the full regression suite; final label SI-03b2a - ALL GREEN. Each run creates and retains a new scratch database. The candidate is not inserted into migration metadata; those databases are qualification artifacts, not operational schemas. No new test execution is claimed at publication.

## Remaining gates

SI-03b2b: governed provisioning, explicit client/key management capabilities, trusted inventory publication/retirement and consistency between instances, parent lifecycle enforcement, and native human actor audit through the real operation composition. Review explicit staged promotion as migration 0030 with existing 0029 compatibility rules only after qualification. No live provisioning, production composition or shared database application is authorized.

SI-03c and SI-03d: cryptographic client authentication, atomic replay protection, typed service token issuance/validation and revocation. SI-04: scoped service RBAC. This increment does not implement any of those protocol functions.

## SI-03b2a acceptance / SI-03b2b1 governed provisioning

Operator reported `SI-03b2a - ALL GREEN` after the combined native and ordinary qualification script; detailed TRX and counts were not separately supplied. SI-03b2a is accepted on operator evidence. SI-03b2b1 adds reserved-placement administration, independent client/key capabilities, fresh route-bound authorization and human audit projection. Activation now checks active parent state under row locks inside the same PostgreSQL transaction. Pending creation prechecks are not an atomic parent fence. Eighteen new ordinary cases and a native governed scenario with eight expected audit events are delivered, retaining previous native checks. See [governed client provisioning](GOVERNED_CLIENT_PROVISIONING.md). The SQL candidate is unchanged. New build/native/regression execution remains pending. Coordinated inventory publication and staged migration 0030 promotion are separate remaining gates; no production activation.

## SI-03b2b2 staged promotion

The native-qualified candidate SQL remains unchanged and is now also embedded as staged 0030. The isolated runner applies it through the real explicit migrator after 0029 and verifies historical metadata, existing principal state, repeat application and earlier-version-set refusal. The previous manual candidate installation is superseded only in the new native scenario. No ordinary migration discovery or operational schema change. See [client inventory and migration](CLIENT_INVENTORY_AND_MIGRATION.md).
