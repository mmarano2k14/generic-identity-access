# SI-03b2b2 — Pinned client inventory and staged migration 0030

**Date:** 2026-12-10  
**Status:** SI-03b2b1 ALL GREEN reported by operator. SI-03b2b2 inventory and migration qualification source delivered; build/native/regression execution pending.  
**Scope:** release-pinned logical reservations and isolated schema promotion; no live authentication or operational rollout.

## Issuer-wide inventory publication contract

ServiceClientInventorySnapshot captures a bounded immutable inventory (maximum 100,000 reservations) for the exact configured canonical issuer. Revision 1 has no predecessor; every successor must advance exactly one revision from the previously accepted snapshot of the same issuer. Duplicate client identifiers fail even if coordinates are identical. All previous reservations must be retained with their exact original logical scope, principal and application. An unused or retired reservation is never removed, moved or reused. Current client lifecycle remains authoritative in its own persistent directory.

The SHA-256 fingerprint uses a versioned UTF-8 JSON format with fixed property order, sorted client IDs, exact issuer, revision, predecessor fingerprint and logical registration coordinates. It does not include physical database placement, credentials, status or connection references. A registry is constructed only after matching the independently supplied trusted issuer, revision and fingerprint. The existing human-client collision check is still required at that point. Independent constructions of the same inventory must agree regardless of enumeration order.

This is an immutable publication contract, not a distributed consensus or configuration distribution service. The previously accepted snapshot and expected activation pin must come from the deployment authority, not the candidate being evaluated. The existing unpinned registry constructor remains available for legacy candidate tests; no production composition is added. A future enabled host must use the pinned path and must not fall back to an unpinned inventory.

A single trusted deployment authority must serialize inventory publication, retain the accepted revision history and distribute the same approved pin to all instances of the issuer. Before enabling service authentication, verify all participating hosts have the same current inventory and compatible logical routing, remove stale instances from service traffic, and qualify the actual publication/activation mechanism. The pin rejects a stale or conflicting candidate only relative to an independently current pin; it cannot stop a host that is still running an old accepted configuration. No automatic cluster-wide freshness or global database uniqueness claim is made. Do not route based on caller-controlled scope claims. No new mandatory central database is introduced.

## Staged migration 0030

The exact previously qualified candidate SQL is preserved as review evidence and copied without modification to:

```text
src/IdentityAccess.Infrastructure.PostgreSql/StagedMigrations/0030_service_client_directory.sql
```

Migration 0030 is a distinct embedded resource, outside ordinary discovery. The ordinary migration path remains 0001–0028. The prior explicit service-identity path still applies only through 0029. The new internal MigrateWithStagedServiceClientsAsync path applies through 0030 using the same transactional migrator, lock, name/checksum verification and metadata ledger. No historical migration file or existing migration scripts are changed.

The native scenario first qualifies the existing 0029 path and its service directory, then verifies the 29-to-30 upgrade, prior migration metadata and principal record preservation, empty new client/key tables, repeat application with unchanged metadata, and rejection of the newer schema by both earlier migration sets. This exercises the same migrator with earlier version sets, not separately built older executables. All prior native directory, lifecycle, rotation, governed administration and audit scenarios are preserved.

## Qualification

Eighteen additional ordinary inventory cases cover deterministic fingerprints across independent instances, input immutability, append-only reservation retention, removal/reassignment refusal, revision continuity, issuer mismatch, duplicate reservations, stale/conflicting content pins, human-client collision and empty inventory. The schema contract now checks exact candidate-to-resource SQL equality, checksum and append-only version 0030.

The governed native fixture uses an explicitly synthetic publication pin, advances the inventory after client retirement and reconstructs the successor independently in a different enumeration order. The prior revision fails against the new pin; the accepted successor preserves the retired client and routes it to the same logical destination. The native directory still reports terminal retirement and the eligibility helper remains false. An unused reservation does not synthesize a client record. This is one local scratch database with independently constructed registry objects, not a deployment of separate server processes. The prior human authentication and external RBAC test doubles remain explicit.

Run the guarded combined qualification from the isolated worktree:

```powershell
.\scripts\service-identity\qualify-persistence.ps1
```

Expected final label: `SI-03b2b2 - ALL GREEN`. The native TRX and ordinary regression suite must both pass. Each run creates and retains a new scratch database. No new local execution is claimed at publication.

## Operational boundary and next gates

An ordinary or 0029-only migrator intentionally rejects a database with 0030. Do not apply either staged migration to a shared operational database or weaken integrity checks. Coordinated schema, host and trusted inventory rollout is still a separate explicit gate. A future publication authority must protect its accepted pin/history and coordinate runtime activation. No service JWT verification, replay prevention, token issuance, SDK release, production DI or new live permission is enabled.

After the isolated foundation is qualified, SI-03c can develop cryptographic client authentication and replay prevention, followed by SI-03d typed service access tokens. All live authentication and service RBAC admission remain gated on coordinated production composition and real protocol/authorization qualifications.
