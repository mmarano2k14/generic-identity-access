# SI-05a2 — Governed service access token administration and revocation

**Date:** 2026-12-11  
**Status:** SI-05a2 ALL GREEN reported by operator after HF1. SI-05b1 trusted host preparation candidate delivered; new qualification pending.

## Authority and safe metadata

The existing human identity-scope administration guard now exposes dedicated internal token operations:

- identity-access:service-access-token:read — exact token metadata and bounded client-specific listing.
- identity-access:service-access-token:write — terminal revocation of one exact token registration.

The host requires the current trusted human administration context, pinned manifest, explicit scope/application route, dedicated RBAC capability, and trusted pinned service client inventory. The guard supplies its admitted human context directly to the revocation callback. Unrelated principal, client, key and assignment permissions do not grant token administration. Tenant-local delegation and service self-administration remain excluded.

ServiceAccessTokenAdministrationRecord contains only the token registration ID, logical placement, key ID, issuance, expiration and revocation timestamps. No bearer, digest, assertion, key fingerprint or connection material is selected or returned. Retained metadata is not evidence of current authentication eligibility. Listings are ordered by issued_at descending and token ID with the existing 1–200 page limit. Revoked and expired registrations remain visible to an authorized administrator.

## Atomic revocation evidence

The isolated administration store retains the existing exact token/placement terminal update semantics. It does not require currently active parents or an unexpired token. Unknown, foreign or already revoked targets do not report successful revocation. It does not issue tokens or change the runtime token authority.

Staged migration 0035 adds an AFTER UPDATE trigger for the first revoked_at transition and a placement/time listing index. The trigger reuses security_mutation_events and records identifiers only. It does not backfill earlier revocations, log issuance, or modify the previous migrations. Any later terminal revocation produces a mutation event, even if invoked by a non-administrative internal path; those internal events are not automatically human-attributed.

The governed store opens an explicit transaction. After the update, it verifies exactly one matching ledger entry in the same transaction, including the exact scope, application, principal, client, token, human user/session/client, authentication context and correlation. The expected attribution is derived from the admitted human context, and actual attribution from existing pooled connection activity propagation. Missing or inconsistent evidence aborts the transaction and therefore the revocation. Only confirmed commit returns terminal metadata. Uncertain commit failures propagate and are not automatically retried.

This is atomic mutation-plus-audit, not a distributed transaction covering revocation of the administrator's own RBAC authority. The guard's authority check remains point-in-time. Existing token online validation rejects revoked tokens without a positive cache; already admitted consumer effects are not retroactively cancelled.

## Qualification

29 focused administration cases and 23 storage/metadata contract cases are added. The native scratch fixture uses the real pinned Multiplexed RBAC adapter, signed assertions and persisted opaque tokens, current human scope grants, the existing pooled PostgreSQL factory and a clearly identified human authentication context test double.

The scenario verifies read-only and unrelated authority denial, bounded retained listing, rollback before migration 0035, unchanged prior migration metadata, rollback with mismatched actor evidence, foreign client/application exclusion, twelve competing governed revocations with exactly one winner, online refusal of the revoked token while other tokens remain valid, revocation after principal suspension, denial after human write authority removal, and exactly two correctly attributed ledger mutations. New execution remains pending.

The existing qualify-persistence.ps1 runner requires all preceding gates, the real 17-case RBAC suite, the extended native scenario, exactly 29 and 23 focused results, and ordinary regression before emitting SI-05a2 - ALL GREEN.

## Next gates

SI-05b: reviewed host composition and explicit protected API/transport activation, with dedicated administration manifest capabilities and service protocol boundaries. Follow with SDK, reusable administration UI, release/package qualification and actual consumer integration. Persisted managed-policy wildcard support remains a separate reviewed extension. No production DI, endpoint, SDK, human OIDC, operational migration or main merge is introduced here.

## SI-05b1 follow-up

See [Trusted host preparation](TRUSTED_SERVICE_IDENTITY_HOST_PREPARATION.md). The previous SI-05a2 qualification is accepted from the operator's final GREEN. HF1 changed only the xUnit single-result predicate overload. The staged schema and governed revocation semantics are unchanged.
