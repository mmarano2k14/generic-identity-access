# SI-03d1 — Opaque service access-token profile and candidate foundation

**Date:** 2026-12-10  
**Status:** SI-03d2a ALL GREEN reported by operator. SI-03d2b internal token composition candidate delivered; new qualification pending. No production issuance enabled.

## Decision and trust boundary

The initial service bearer profile uses opaque 256-bit random material rather than a self-contained JWT. This is a local design decision, not an OAuth requirement. The existing architecture already requires online directory checks, and the selected profile avoids introducing a second signing-key ring or interpreting client-supplied identity and authorization claims. The existing human OIDC issuer, JWT validator, session and refresh flows are unchanged.

The server-side profile reuses the configured canonical issuer, but requires an audience distinct from the human access-token audience. Its proposed initial default is identity-access-service-api. The configured maximum lifetime is 300 seconds, with a permitted configuration range of 30–300 seconds. Actual candidate expiry may be earlier to avoid exceeding the current verification key expiry. These are candidate policies subject to acceptance before activation.

## Credential material and lookup

Candidate material is generated with the platform cryptographic RNG. The distinct sat1 namespace and two-segment wire format separate it from the three-segment human JWT form and the unprefixed opaque human credential form. The client registration identifier is an untrusted routing hint, not authenticated identity. Parsing is bounded, canonical and rejects malformed inputs. The SHA-256 digest covers the entire bearer, including the routing hint. Future persistence must store only that digest, never the bearer. Candidate string representations are redacted; the raw value is not a public serialization property.

No valid access token exists merely because candidate material has been generated. Parsing does not authenticate. The public bearer must only be released after confirmed durable issuance.

## Typed metadata and eligibility

ServiceAccessTokenRegistration binds the token identifier, issuer, audience, logical service placement, assertion identifier, verification key identifier/fingerprint, observed principal/client/key versions, inventory publication provenance and UTC lifetime. It carries no human user, session or permission.

The candidate factory accepts a typed authentication admission and current directory observations. It checks the original assertion and admission interval, issuer, route coordinates, key validity and exact current identity versions before preparing material. Expiry is bounded by the configured token lifetime and current key expiry. The access-token expiry can extend beyond the original assertion expiry, but candidate preparation cannot happen after the assertion expiry. Time is reduced to PostgreSQL microsecond precision without extending the lifetime.

ServiceAccessTokenEligibility is a necessary metadata predicate, not authentication or authorization. It checks the trusted current placement, issuer/audience, lifetime, active status, key binding/fingerprint and exact versions. A changed lifecycle version requires fresh authentication rather than resuming a prior token. The helper cannot establish that a token was durably issued, its digest matches, a token-specific revocation state is current, or that a request has permission. The stored inventory publication pin is historical provenance; current placement must be established independently from the trusted registry.

## Next sequential gates

SI-03d2 must add a route-bound persistent token authority and staged migration, atomic issuance tied to the consumed assertion receipt, one issuance per assertion receipt, fresh lifecycle/version checks under locks, token-specific revocation and full online validation. It must bind the routing hint to the trusted current registry, verify the stored digest and exact token metadata, and fail closed for unknown tokens, expired/revoked records, missing schema, inconsistent routes, unavailable storage or uncertain commits. No raw bearer may be released before confirmed commit. Native concurrency, restart, rotation/revocation and simulated uncertain response tests are required.

Public protocol integration, operational migration/activation, coordinated multi-instance inventory and route handover, audit and retention policies, rate limits and transport protection remain explicit gates. Service RBAC, TRN grants and consumer mandates remain separate SI-04 concerns; an authenticated service token grants no business permission.

## Local qualification

The runner qualify-service-access-token.ps1 builds the ordinary solution, checks a fresh TRX with exactly 51 passing focused cases (17 credential-format and 34 candidate/profile cases), and runs the complete ordinary regression suite. No new native migration or endpoint is introduced in this increment. The previous native gate is accepted from the operator's SI-03c3 report; its detailed TRX/counts were not separately supplied.

No new tests have been executed in the authoring environment.

## SI-03d2a follow-up

The isolated [persistent service token authority](PERSISTENT_SERVICE_ACCESS_TOKENS.md) introduces staged migration 0032 and the digest-only storage primitives. The preceding SI-03d2 requirements are split into the storage qualification gate SI-03d2a and trusted issuance/online validation composition gate SI-03d2b. No usable production token is exposed.

## SI-03d2b follow-up

See [Trusted service token issuance and online authentication](TRUSTED_SERVICE_TOKEN_AUTHENTICATION.md) for the internal composition and qualification boundary. SI-04 remains responsible for permissions; public endpoint activation is not performed.
