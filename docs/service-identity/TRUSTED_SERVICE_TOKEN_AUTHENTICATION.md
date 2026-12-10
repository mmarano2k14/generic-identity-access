# SI-03d2b — Trusted service token issuance and online authentication

**Date:** 2026-12-10  
**Status:** SI-03d2b ALL GREEN reported by operator after focused-filter correction. SI-04a authorization foundation candidate delivered; new qualification pending.

## Boundary

This isolated internal service composes the previously qualified signed-assertion admission, candidate preparation and persistent token store. It establishes neither a public HTTP endpoint nor an RBAC permission. The existing human OIDC, user sessions, SDK, production dependency registration and migration SQL remain unchanged.

The server owns the issuer, separate service audience, bounded token lifetime, and independently accepted inventory pin. A request supplies only a client identifier and signed assertion for issuance, or a bearer for validation. It cannot select a database, identity scope, application, key material, permissions or token profile.

## Issuance

The service authenticates a fresh signed assertion using the pinned inventory and existing atomic replay authority. It retains the exact immutable route and rereads the principal, client and key. Candidate preparation verifies the admission lifetime, current state, observed versions and key interval. The token store independently enforces the exact consumed-receipt binding, lifecycle checks and one issuance per assertion under its transaction.

The candidate bearer remains in memory and only its SHA-256 digest is passed to persistent storage. A confirmed commit is followed by cancellation and time checks and a fresh online lookup of the exact committed registration. A missing registration withholds the bearer; inconsistent readback is a technical failure. Cancellation, unavailable storage and uncertain commits propagate without revealing a bearer. A registration may remain committed but undisclosed; a repeated assertion cannot recover it or issue another token.

The internal issued result has an explicit credential accessor and redacted string/serialization surface. Future HTTP integration must deliberately expose the credential only in a protected token response. No bearer or digest is included in an authenticated service context.

## Online validation

The service parses the bounded opaque credential, derives the full-bearer digest, treats the client hint as untrusted, and resolves placement through the independently pinned registry. Every use performs a new current-state lookup on the resolved route. The store verifies the digest, exact placement, issuer/audience, time, token-specific revocation, active directory states, versions and key pin. The composition verifies returned metadata shape and current local lifetime; inconsistent metadata is a technical failure.

Stored inventory publication provenance is historical. The current trusted registry must still resolve the same logical placement. A token from a newer revision or a conflicting pin at the current revision is refused. An older registration may remain valid under a retained placement; the composition does not independently prove the entire historical publication chain. Coordinated inventory and route activation remains an operational prerequisite.

A successful lookup creates AuthenticatedServiceTokenContext, containing typed non-human identity, token registration, trusted route, current inventory provenance and validation time. It is point-in-time authentication, not a reusable authorization grant. Human credentials are outside this profile and cannot enter its lookup path. No human protocol or resource endpoint is changed.

## Qualification

43 new focused cases cover issuance, fresh lookup, strict route and inventory boundaries, malformed or wrong-profile inputs, stale admissions, unavailable storage, cancellation, clock boundaries, inconsistent readback and typed identity. The existing native scratch scenario is extended with actual signed assertions and persistent bearer issuance, twelve concurrent requests across two service objects, recreated service validation, client/audience isolation, retained placement, individual revocation and lifecycle invalidation. Controlled simulations occur after a real committed token registration: lost response, revocation before readback and cancellation. These are not induced network failures or independently deployed processes.

The runner checks the single complete native qualification, previous focused gates, exactly 43 new composition cases and the ordinary solution regression. New execution is pending local qualification.

## Remaining gates

SI-04: explicit service RBAC / TRN assignments, trusted service context propagation and resource authorization, separated from consumer-owned mandates. Subsequent governed revocation administration, protocol endpoint activation, service audit, rate limits, bounded retention, deployment pin coordination, multi-physical-database recovery and native consumer integration remain open. No new migration, production DI, SDK release or merge is performed in this increment.

## SI-04a follow-up

See [Service authorization foundation](SERVICE_AUTHORIZATION_FOUNDATION.md) for the explicit service assignment model and shared RBAC evaluation boundary. The preceding native qualification section records the previous gate. Live service-token-to-authorization composition remains separate from the foundation.
