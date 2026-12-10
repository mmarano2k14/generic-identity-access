# SI-03b1 — Confidential client placement and public-key foundation

**Date:** 2026-12-10
**Status:** SI-03b1 through SI-03b2b1 ALL GREEN reported by operator. SI-03b2b2 pinned inventory publication validation and staged migration candidate delivered; qualification pending.
**Scope:** server-side placement and public verification-key validation. No client authentication, persistent credential registration, token issuance or production activation.

## Trusted placement without a mandatory global database

The existing Identity Directory remains the logical data set for a service principal and its future client/key registration records. The physical placement continues to be selected by IDatabaseRouteResolver.

A confidential OAuth client ID must identify one logical registration within the authorization server's issuer boundary. A caller must not choose the identity scope or database through assertion claims. The new ServiceClientPlacement contains the stable registration identifier, service principal reference and application key; no status, credential, physical connection information or authority. Client ID follows the existing canonical svc- plus lowercase GUID grammar.

IServiceClientPlacementRegistry defines the server-owned issuer-wide inventory. ConfiguredServiceClientPlacementRegistry is an immutable candidate implementation constructed from trusted placements, not HTTP or JWT input. Duplicate client IDs, even identical duplicates or duplicates across identity scopes/applications, and collisions with the existing human authentication-client registry are rejected at construction. Unknown and noncanonical client IDs cannot resolve placement. The registry captures the inventory without retaining the mutable input collection. It is not wired into existing configuration or DI.

ServiceClientRouteLocator looks up the exact client ID, checks placement provenance, resolves the established logical scope/application through the existing resolver, and requires the returned request coordinates to match. The returned route is not authentication. No fallback lookup, broad database enumeration or claim-derived route is introduced. Technical failures propagate rather than appearing as a positive result. Cancellation is honored.

Global uniqueness here is checked within a complete trusted inventory snapshot, not proved across independently configured issuers, processes or database writers. SI-03b2 must establish the authoritative inventory provisioning and coordinated multi-instance activation, persistent uniqueness and retirement/tombstone policy. A stale snapshot must never make a revoked persistent registration eligible. Do not infer current registration state from placement.

## Public verification-key profile

ServiceClientPublicKey uses the platform .NET RSA provider to import canonical DER SubjectPublicKeyInfo and compute SHA-256 over the canonical bytes. Initial candidate profile: RS256, RSA modulus size exactly 2048, 3072 or 4096 bits, exponent 65537, maximum encoded length 1024 bytes. The profile deliberately does not accept private-key encodings, arbitrary ASN.1 formats, alternate algorithms or trailing bytes. Input must round-trip to the same DER representation. The internal object retains only canonical public bytes and returns defensive copies. A fingerprint comparison checks metadata pin compatibility, never proof of private-key possession.

This is a local project policy choice for the initial provider and not a general OAuth requirement. Key algorithm/profile changes require an explicit review. No signing, JWT parsing, assertion verification, replay store, token handling or secret storage is implemented. Actual cryptographic authentication and current-state enforcement remain later gates. No private-key material is stored or exposed by these components.

## Administrative lifecycle

ServiceClientLifecycle defines explicit client transitions Pending -> Active/Retired; Active -> Suspended/Retired; Suspended -> Active/Retired. Retired is terminal. Key transitions Pending -> Active/Revoked and Active -> Revoked; Revoked is terminal. Same-state or undefined transitions are refused. These functions are pure rules, not persistence or authorization. Future guarded mutation contracts must apply current state and version predicates, preserve audit and prevent key/client identity reuse.

## Qualification

46 new test cases: 26 lifecycle cases, 14 placement cases, 6 key validation cases. Tests use the existing human client registry and route test double; RSA/EC key material is generated locally inside tests. Test keys are not production credentials. Negative coverage includes duplicate and human-client collision, missing/noncanonical placement, route mismatch/cancellation, unsupported encoding/algorithm/key size, trailing data and fingerprint mismatch. The key tests check canonical SPKI and defensive copies but do not verify JWT signatures.

Run from the isolated worktree:

```powershell
dotnet build IdentityAccess.sln -c Release --no-restore
dotnet test tests/IdentityAccess.Tests/IdentityAccess.Tests.csproj -c Release --no-build --no-restore --filter "FullyQualifiedName~ServiceClient"
dotnet test IdentityAccess.sln -c Release --no-build --no-restore
```

## Next gates

SI-03b2: persistent client/key directory on the existing resolved route, staged additive schema and native qualification. Review globally unambiguous inventory provisioning and immutable client identity, exact principal/client/key foreign keys, terminal retirement and key revocation, optimistic versions, authorized management and transactional secret-safe audit before production composition. Public key bytes must be validated before persistence and checked against the stored fingerprint when used. No shared database migration is authorized.

SI-03c: reviewed cryptographic authentication with current-state checks and atomic replay prevention; SI-03d: typed non-human access-token issuance and validation. SI-04 remains service RBAC and scoped authorization. The existing human OIDC endpoint, client registry, migrations 0001-0028, staged 0029, RBAC and SDK 1.5.0 remain unchanged by this increment.

## SI-03b1 acceptance / SI-03b2a persistence

Operator reported `SI-03b1 - ALL GREEN` after the focused and full regression sequence; final counts were not separately supplied. The placement/key/lifecycle source gate is accepted. SI-03b2a adds an internal PostgreSQL client/key directory, exact relational boundaries, local uniqueness and a non-embedded SQL review candidate requiring staged 0029. The store reuses platform public-key validation on insertion and readback. Ten new ordinary cases and a combined native scenario are delivered; execution pending. [Persistent client directory](PERSISTENT_CLIENT_DIRECTORY.md). Global inventory provisioning, governed lifecycle/parent enforcement, native actor qualification and explicit staged migration promotion remain open. No authentication, production DI, operational migration, token issuance or SDK release.

## SI-03b2a acceptance / SI-03b2b1 candidate

The native persistent-directory qualification was reported ALL GREEN. The new [governed provisioning](GOVERNED_CLIENT_PROVISIONING.md) operates only on pre-reserved immutable placements in the existing registry. The physical database remains resolved by the admitted route. A coordinated authoritative inventory publication, retirement/tombstone and multi-instance consistency contract remains to be qualified. No production configuration or credential issuance changes.

## SI-03b2b2 inventory pin

The immutable registry now has a candidate release-pinned publication path through ServiceClientInventorySnapshot: exact issuer, sequential revision, predecessor fingerprint, canonical inventory digest and retention of all previous reservations. Independent constructions can be checked against a shared trusted pin; this does not distribute the pin or establish real-time freshness across deployed instances. The operator's deployment authority must coordinate the accepted history, pin and route configuration. See [inventory and migration](CLIENT_INVENTORY_AND_MIGRATION.md).
