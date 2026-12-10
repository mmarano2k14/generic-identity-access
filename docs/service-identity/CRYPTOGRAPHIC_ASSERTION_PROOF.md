# SI-03c1 — Cryptographic assertion proof (unreleased candidate)

**Date:** 2026-12-10  
**Status:** SI-03b2b2 ALL GREEN reported by operator. SI-03c1 source delivered; build and qualification NOT_RUN.

## Boundary

The previous staged native persistence gate is accepted on operator evidence; the detailed TRX and counts were not separately provided. No operational migration, inventory rollout or production authentication is implied.

The existing private_key_jwt direction is preserved. This increment implements isolated verification against supplied trusted registration metadata, not authentication admission. It deliberately does not introduce an endpoint, a token issuer, service authorization, new DI registration or public SDK contract. The human OIDC validator is unchanged.

## Local candidate profile

- Use existing OidcOptions.CanonicalIssuer as the sole accepted audience; exact string or one-element array. A token endpoint URL is not an alternate audience.
- Both issuer and subject are the exact registered service client ID. The key identifier and assertion identifier are nonempty lowercase GUID N strings. This is a local interoperability profile, not an OAuth-wide requirement.
- RS256 only, using the platform RSA provider and previously validated canonical DER SubjectPublicKeyInfo. Verify the SHA-256 pin against the registration. No key discovery from a signed document or caller-provided key URL.
- JWT compact form is bounded to 8192 characters; canonical unpadded base64url, strict UTF-8 and JSON, no duplicate names or unsupported fields. Header requires alg and kid; optional typ must equal JWT.
- Required claims: iss, sub, aud, iat, exp, jti. Optional nbf. Numeric dates are integral UTC seconds. Maximum assertion lifetime 120 seconds, no clock tolerance; validity must be inside the registered key interval. These are conservative candidate policies requiring interoperability and operational clock review before production enablement.
- Require exact trusted placement and active principal/client/key with matching scope/application and key identity.
- Internal proof contains only the bound placement, key ID, fingerprint, assertion ID and timestamps. Malformed/invalid inputs yield no proof. Registered public-key integrity failures remain technical failures.

The verifier does not fetch current state itself; all supplied metadata, issuer configuration and evaluation time must be obtained by trusted server composition. It is not safe to treat metadata obtained previously as current. A verified proof is not an authenticated actor. It does not authorize a request, create a human session, issue a token or establish possession beyond this assertion. Repeat verification of the same valid assertion intentionally returns the same proof: replay has not been consumed.

## Qualification

35 ordinary test cases, using generated local RSA keys and a fixed evaluation clock, cover the signed profile, malformed inputs, exact bindings, incorrect signatures, duplicate properties, inactive registrations, expiry, key interval, stored-pin mismatch and explicit absence of replay admission. No private test key is published or persisted. Use the separate qualification runner; it checks a fresh TRX for exactly 35 passing cases and runs the ordinary solution regression. The existing native PostgreSQL scenario is unchanged and is not rerun by this source-only increment.

## Next gates

SI-03c2 must implement a durable atomic replay reservation on the trusted route and recheck principal/client/key state and validity under the appropriate transactional boundary. Assertion identifiers must be unique per issuer/client across all active keys, not per process or per key. No admission may survive an ambiguous commit, an unavailable replay authority or a revoked registration. Cleanup must preserve the replay exclusion window. Cross-instance routing and coordinated inventory rollout are prerequisites for an operational claim.

SI-03c3 (if a separate composition gate is needed) must connect trusted lookup, verification, current-state/replay admission and secret-safe failure handling, including native concurrency and failure qualification. SI-03d remains responsible for service-token issuance and use-time validation. SI-04 remains service RBAC and consumer mandate separation.

No operational schema is touched by SI-03c1; any proposed new replay migration must be staged and qualified separately.
