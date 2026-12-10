# SI-03a — Non-interactive service authentication foundation

**Date:** 2026-12-10  
**Status:** SI-03c3 ALL GREEN reported by operator. SI-03d1 opaque service access-token profile candidate delivered; qualification pending. No production service authentication or token issuance enabled.

## Protocol decision

Use OAuth 2.0 client credentials for confidential workloads, with asymmetric client authentication (`private_key_jwt`), rather than a synthetic human user/session or a second password system. See [RFC 6749 section 4.4](https://www.rfc-editor.org/rfc/rfc6749.html#section-4.4), [RFC 9700 section 2.5](https://www.rfc-editor.org/rfc/rfc9700.html#section-2.5), [RFC 7523](https://www.rfc-editor.org/info/rfc7523/) and its November 2026 update [RFC 10070](https://www.rfc-editor.org/info/rfc10070/). In particular, the client-authentication assertion audience must identify only the configured authorization server issuer, not its token endpoint URL. Protocol validation and cryptographic provider selection remain implementation/review gates; this increment does not parse or sign JWTs.

The existing human OIDC flow remains exactly as implemented: public clients, authorization code + PKCE, local-session validation, refresh rotation and existing signing-key lifecycle. The human endpoint/discovery contract is unchanged. No client-credentials support is advertised or accepted by this increment. No shared secrets, browser-held workload credentials, synthetic users, ID tokens or refresh tokens for service clients are proposed.

## SI-03a implemented source

- ServiceClientRegistration: an immutable binding between a distinct registration GUID, ServicePrincipalReference and ApplicationKey, with Pending default. The proposed canonical OAuth client ID is derived from the registration GUID, using a service namespace. Global uniqueness and public-client collision prevention must be enforced by a future trusted registration/lookup contract; metadata alone does not guarantee it.
- ServiceClientStatus: Pending, Active, Suspended, Retired. Administrative metadata, not implemented transitions.
- ServiceClientKeyRegistration: immutable binding of a key identifier, exact client registration, principal and application, lowercase SHA-256 public-key fingerprint and UTC validity interval. The planned fingerprint is over canonical DER SubjectPublicKeyInfo bytes; this increment validates only the digest representation, not key bytes or cryptographic suitability. Private keys remain with the workload. The fingerprint is not a public key, a secret or proof of possession.
- ServiceClientKeyStatus: Pending, Active, Revoked. Revocation is intended to be terminal; enforcement belongs to the future lifecycle store.
- ServiceClientCredentialEligibility: necessary metadata precondition only. Requires exact bindings, all three states Active and a current instant within [NotBefore, ExpiresAt). No positive result establishes verified authentication, permits token issuance, or grants a capability. Consumers must not use the helper as an authorization decision.

Twenty-eight cases cover metadata shape, invalid IDs/digests, time ordering, each inactive state, boundary timing, mismatched scope/principal/application/client, and overlapping eligible keys. Overlap represents a rotation candidate, not an implemented rotation workflow.

## Sequential SI-03 gates

| Increment | Responsibility | Qualification |
| --- | --- | --- |
| SI-03a | Typed confidential-client and public-key registration metadata | Domain and existing regression tests |
| SI-03b | Governed registration/key lifecycle and trusted client routing | Global unambiguous client lookup, pinned placement, public-key format/algorithm validation, guarded lifecycle and safe audit, isolated persistent qualification |
| SI-03c | Non-interactive authentication implementation | Reviewed standard cryptographic library/provider, strict issuer/audience/client/key binding, short assertion lifetime, atomic replay prevention across instances, failure handling and current-state checks |
| SI-03d | Service access-token issuance and current-state validation | Separate typed non-human subject/audience and token validation path, bounded expiry, revocation, no human administration acceptance, native negative and concurrency tests |

These are proposed design choices, not activated protocol features. Exact registration placement, accepted key algorithms, assertion/token lifetime policy and access-token representation require review and explicit acceptance in subsequent gates. Reuse the existing trusted routing and security infrastructure rather than hand-writing cryptography. No client assertion, raw credential, private key or access token may be persisted in audit. A trusted client lookup must not route based solely on caller-controlled identity scope claims. Key/registration/principal revocation and expiry need revalidation at token issuance and resource use; metadata checks alone do not supply atomic revocation.

SI-04 remains responsible for scoped service grant projection, existing RBAC/TRN evaluation and typed audit actor attribution. Consumer business mandates remain independent. The staged 0029 schema was qualified only in scratch databases; ordinary migration discovery stays at 0001–0028, and operational rollout is a separate coordinated gate.

## Local verification

```powershell
dotnet build IdentityAccess.sln -c Release --no-restore
dotnet test tests/IdentityAccess.Tests/IdentityAccess.Tests.csproj -c Release --no-build --no-restore --filter "FullyQualifiedName~ServiceClientRegistrationTests"
dotnet test IdentityAccess.sln -c Release --no-build --no-restore
```

No existing authentication code, database migration, RBAC evaluator, endpoint, production DI registration, SDK version or main branch is changed by SI-03a. No native credential storage or cryptographic verification is implemented or claimed qualified.

## SI-03a acceptance / SI-03b1 foundation

Operator reported `SI-03a - ALL GREEN` after the focused and full solution regression sequence. Final individual counts were not supplied. SI-03a is accepted on operator evidence. SI-03b1 adds a trusted issuer-wide immutable placement inventory candidate, collision checks with human clients, exact logical route resolution, canonical RSA public-key validation using platform cryptography, and explicit client/key lifecycle rules. Forty-six new cases; new compilation/tests pending. No persistent registry, credentials, governed key mutation, endpoint, production DI or database migration is enabled. [Placement and key contract](CONFIDENTIAL_CLIENT_PLACEMENT_AND_KEYS.md). SI-03b2 must complete persistence/provisioning and governed lifecycle, with isolated native qualification. The human OIDC implementation remains unchanged.

## SI-03b1 acceptance / SI-03b2a persistent directory candidate

Operator reported `SI-03b1 - ALL GREEN`. SI-03b2a introduces exact scoped client/key persistence with canonical public-key validation, local uniqueness, compare-and-set lifecycle changes, transactional audit and retention. The review SQL candidate is outside all migration discovery; the existing isolated native scenario is extended to test actual persistence and rollback. Ten ordinary cases added; new build/native/regression execution NOT_RUN. See [persistent client directory](PERSISTENT_CLIENT_DIRECTORY.md). Issuer-wide coordinated inventory provisioning, governed registration/rotation, parent lifecycle rules and staged migration promotion remain separate gates before cryptographic authentication. No live credentials, JWT verification, endpoint or production activation.

## SI-03b2a acceptance / SI-03b2b1 candidate

Operator reported `SI-03b2a - ALL GREEN`. SI-03b2b1 composes governed client/key management with existing manifest and identity-scope authority, trusted pre-reserved placement, active parent checks and transactional audit. Store activation uses parent locks within its optimistic write transaction. Eighteen ordinary cases and a composed native scenario delivered; not yet executed. [Governed client provisioning](GOVERNED_CLIENT_PROVISIONING.md). Coordinated issuer inventory provisioning and migration promotion remain separate gates before SI-03c. No live service authentication.

## SI-03b2b1 acceptance / SI-03b2b2 foundation gate

Operator reported `SI-03b2b1 - ALL GREEN`. SI-03b2b2 adds append-only, revision/fingerprint-pinned inventory validation and the explicit staged 0030 migration path. Eighteen new ordinary cases plus extended native upgrade and retirement retention checks; not yet executed. [Inventory and migration](CLIENT_INVENTORY_AND_MIGRATION.md). SI-03c may follow isolated foundation qualification; real issuer-wide publication/activation, coordinated rollout and external protocol/RBAC qualification remain required before enabling any workload authentication.

## SI-03c3 follow-up

The internal service now composes pinned client resolution, signed assertion verification and durable replay consumption. See [Trusted service authentication](TRUSTED_SERVICE_AUTHENTICATION.md). Earlier foundation descriptions are retained as historical increment boundaries. The next token issuance gate is SI-03d; neither production endpoint nor public SDK has changed.

## SI-03d1 follow-up

The initial access-token representation is proposed as opaque random material with separate audience and online validation, not a human JWT. See [Service access-token profile](SERVICE_ACCESS_TOKEN_PROFILE.md). This source-only increment prepares candidates; SI-03d2 remains responsible for their durable issuance and current-state validation.
