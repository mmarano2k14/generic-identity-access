# SI-03d2a — Persistent service token authority

**Date:** 2026-12-10  
**Status:** SI-03d2a ALL GREEN reported by operator. SI-03d2b trusted token composition candidate delivered; new qualification pending.

## Storage boundary

The server-only IServiceAccessTokenStore accepts a prepared registration and the SHA-256 digest of locally generated bearer material. It does not accept or return a raw bearer. Its issue, lookup and revoke methods are storage primitives, not publicly callable authentication or administrative authorization decisions. The next composition gate must derive all inputs from trusted authentication, configuration and routing.

## Staged migration 0032

The additive migration introduces service_access_tokens, with unique token ID, unique full-bearer digest, one retained registration per client/assertion pair, and an exact foreign key to the existing committed replay receipt, including the logical identity, key and observed principal/client/key versions. It adds the required unique receipt constraint without changing prior migration source or historical receipt rows.

Token registration metadata is immutable. Revocation is a one-way transition from null to a timestamp. Deletion, truncation and reversal are refused. The initial retention policy is intentionally unbounded until safe cleanup, capacity and recovery behavior have been qualified.

Migration 0032 remains an explicitly staged resource, outside ordinary migration discovery. Earlier migration sets reject upgraded schemas. No operational database migration is performed.

## Atomic issuance

The store verifies shape, profile and exact resolved scope/application before opening storage. It takes the existing principal, client and key locks in the established order, verifies active states, versions, key fingerprint and validity interval, and checks for an exact consumed assertion receipt. The database clock must be within the receipt validity interval and proposed token lifetime. The token's candidate issue instant must not precede receipt consumption. A single insertion is committed, with uniqueness enforced by PostgreSQL; conflicts return false. Receipt and token expiry are checked again before commit.

A true result confirms storage registration only. Cancellation, database errors and ambiguous commit outcomes must not result in a bearer being disclosed. The next composition gate must recheck the remaining admission/token validity after commit. Neither a consumed assertion nor a prepared candidate alone permits issuance.

## Online lookup and revocation

Lookup requires the exact trusted resolved route, placement, token profile and full bearer digest. One PostgreSQL statement checks issuer, audience, lifetime, token-specific revocation, current active principal/client/key versions and the bound verification-key fingerprint and validity interval. No positive result is cached. A changed lifecycle version invalidates earlier tokens even after reactivation.

This is a point-in-time database lookup, not continuing authorization for a subsequent operation. The next composition gate must resolve the untrusted client hint through the pinned registry, parse and hash the bearer, check returned metadata and produce a typed service-only authenticated context. SI-04 remains responsible for business permissions and RBAC/TRN checks.

Revocation is scoped to the exact trusted placement and token identifier. It is terminal, independent of other tokens, and works without requiring the principal to be active. The internal transition is not an authorized administrative API; a future wrapper must enforce appropriate caller authority.

## Qualification

21 new focused contract cases cover route boundaries, malformed registration/digest/profile/versions, cancellation and staged schema shape. The existing isolated PostgreSQL scenario is extended to check migration 0032, preservation of previous checksums and receipts, twelve competing token registrations for one genuinely signed admission, exact receipt binding, digest-only persistence, restart of the store, audience/profile isolation, token-specific concurrent revocation, actual expiry of a short-lived token and assertion receipt, lifecycle invalidation and terminal retention.

The updated qualification runner checks the native scenario, previous focused replay/authentication gates, exactly 21 token storage cases and full ordinary regression. New execution is pending. The native test uses generated test-only keys, local isolated PostgreSQL and direct trusted storage calls. It does not exercise a live token endpoint or public bearer validation path.

## Remaining gates

SI-03d2b must compose issuance and online bearer validation, including cancellation/commit ambiguity, typed service-only context and explicit separation from human authentication. A governed administrative revocation path, operational rate limits, logging/audit, retention, coordinated deployment pins, multi-physical-database recovery/handover and production endpoint activation remain open. No human OIDC, SDK, operational migration or production DI change is introduced here.

## SI-03d2b follow-up

The [trusted token composition](TRUSTED_SERVICE_TOKEN_AUTHENTICATION.md) now connects the signed admission and persistent store in an isolated internal service. The preceding storage-only qualification section records the previous gate. Public protocol activation, governed revocation administration and service RBAC remain separate.
