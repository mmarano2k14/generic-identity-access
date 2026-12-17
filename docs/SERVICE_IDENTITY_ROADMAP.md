# Service Identity — SI-01 domain foundation and integration roadmap

**Date:** 2026-12-10  
**Status:** SI-FINAL - ALL GREEN reported by operator on 2026-12-11. Frozen Service Identity development and combined qualification scope accepted and closed. No additional milestones. Historical milestone sections below retain their original point-in-time descriptions; the final acceptance record supersedes their pending statuses.
**Branch:** development/service-identity  
**Verified base:** main at eafc153e2282e6b863c554a880dbef11478fc743 (2026-10-08). The previous feature/shared-identity-integration branch is an ancestor, two commits behind main. All current SDK 1.5.0 source is retained.

## Motivation and boundaries

Generic Identity needs a consumer-neutral non-human identity for independently hosted services and workers. Existing SubjectReference carries UserId and the trusted human authentication path is session-bound. The existing OIDC protocol explicitly excludes client credentials and client secrets. These exclusions remain true for SI-01; a future reviewed extension must not weaken human authentication.

Service identity establishes who the workload is. RBAC determines which capabilities it may invoke. The consumer owns any business processing mandate, including the authorized operation and its scope, version and revocation. A configured worker, its identifier, or a valid credential alone is not a business mandate.

## SI-01 — implemented source

- ServicePrincipalReference: stable IdentityScopeId and ServicePrincipalId, no physical database coordinate, distinct from SubjectReference.
- ServicePrincipal: immutable registration metadata with one registered ApplicationKey, display name and lifecycle status. No credential or trusted context is represented by this object.
- ServicePrincipalStatus: Pending, Active, Suspended, Retired. New registrations default to Pending. These are metadata states, not implemented lifecycle operations.
- Existing ModelGuard and ApplicationKey validation are reused. No existing human domain contract, project dependency, API, schema or public SDK contract has been modified.
- Six test methods (five facts and four theory cases, nine cases total) validate reference separation, empty identifiers, registration defaults and application metadata, invalid inputs, and lifecycle-state representation. All nine focused cases passed on the operator's worktree.

SI-01 itself did not enforce lifecycle transitions or persist registration state; SI-02a now adds internal lifecycle and persistence source. Constructing Active metadata does not establish actual admission. Scope membership, grant projection and audit attribution remain separate future contracts.

## Sequential acceptance gates

| Increment | Scope | Acceptance |
| --- | --- | --- |
| SI-01 | Distinct domain reference and registration metadata | Build, domain tests, unchanged human contracts, existing backend regressions. |
| SI-02 | Persistent directory and lifecycle | Review additive schema, routing placement, scoped uniqueness, optimistic concurrency, controlled registration/activation/suspension/retirement and audit. No automatic grants. |
| SI-03 | Non-interactive authentication | Review standard confidential-client/workload authentication and credential lifecycle; independently qualify authentication, expiry, revocation and failure handling. Keep human protocol and session behavior unchanged. |
| SI-04 | Service authorization | Design explicit service scope assignments and trusted typed actor propagation; reuse the existing grant provenance checks, TRN compiler and external RBAC evaluator. Distinguish denial from technical failure. Never cast a service into UserId or give it implicit human memberships. |
| SI-05 | SDK and administration | Integrate new typed contracts into the existing categorized SDK and reusable admin surfaces. Qualify permission boundaries, versioning, compatibility, package artifacts and regression behavior before any release. |
| SI-06 | Consumer integration and native qualification | Prove independent worker admission for explicit scopes, current authority checks, revocation, cross-scope isolation, audit and restart behavior using the real Identity service and consumer-owned mandate. |

The precise schema, service grant model, protocol and public SDK category placement are design gates, not frozen implementation choices. Scope routing must retain one logical authority and the existing multi-database routing contract. No new package release, database migration or merge to main is authorized by SI-01.

## Local verification

Run from the Generic Identity repository root on development/service-identity. The existing repository verification uses IdentityAccess.sln and .NET 10. Start with the focused test project and then the complete existing solution checks. Any pre-existing environment-dependent tests or external RBAC gates must be reported separately; a skipped test is not a pass.

```powershell
dotnet restore IdentityAccess.sln
dotnet build IdentityAccess.sln -c Release --no-restore
dotnet test tests/IdentityAccess.Tests/IdentityAccess.Tests.csproj -c Release --no-build --no-restore --filter FullyQualifiedName~ServicePrincipalDomainTests
dotnet test IdentityAccess.sln -c Release --no-build --no-restore
```

Native PostgreSQL, live authentication, service RBAC and consumer qualification remain NOT_RUN / not implemented for this increment. Current human and SDK releases are not superseded.

## SI-01-HF1 — Windows worktree qualification checkpoint

The operator reported a successful Release build and 9/9 focused ServicePrincipalDomainTests, with zero skipped. The complete solution test command reported 663/664 successful and one failure, in Refresh_schema_persists_hash_not_raw_token (expected LF substring, checked-out file contained CRLF). No SI-01 test failed. Both the original test and migration 0013 have identical Git blobs on main and the pre-fix service-identity branch; the exact expected ledger-key sequence exists in the migration. The correction normalizes line endings only in the test's migration read. All assertions, SQL migration bytes, token implementation, SDK and RBAC remain unchanged. Source fix: 3e455b8f9ea1c76bb53dd0d3030b9ac7db232692. Full regression rerun is required before closing SI-01. No native database or service authentication qualification is claimed.

## SI-01-HF1 acceptance / SI-02a candidate

The operator reported `SI-01-HF1 - ALL GREEN` after the prescribed full build/regression rerun. The final test counts were not separately supplied. SI-01 source qualification is accepted. The new [persistent service directory candidate](service-identity/PERSISTENT_SERVICE_DIRECTORY.md) adds scoped PostgreSQL storage, strict lifecycle transitions, optimistic concurrency and a review-only SQL candidate with the existing transactional mutation ledger. At publication, new tests and build were NOT_RUN. The schema is not embedded or applied; the store is not registered in production composition. SI-02b native isolated qualification and migration promotion and SI-02c trusted administration remain OPEN. No existing human authentication, SDK version or permission changes.

## SI-02a acceptance / SI-02b native qualification candidate

The operator reported `SI-02a - ALL GREEN` after the prescribed focused and full regression runs. Final test counts were not separately supplied. SI-02a source qualification is accepted. SI-02b adds a deliberately opt-in native PostgreSQL scenario and a guarded PowerShell runner that creates a new local scratch database, applies existing embedded migrations and the non-embedded service-directory candidate only there, checks native persistence, logical scope/application isolation, concurrent compare-and-set, lifecycle enforcement and transactional audit rollback. The runner checks a fresh TRX and restores the ordinary build before full regression. The native scenario remains NOT_RUN until actual operator evidence is supplied. Migration promotion and SI-02c trusted administration remain OPEN. See [persistent service directory](service-identity/PERSISTENT_SERVICE_DIRECTORY.md).

## SI-02b-HF1 source-layout correction

The operator reached ordinary regression after the native TRX gate; 683/685 ordinary tests passed, both failures from the same one-type-per-file rule. Extracted the qualification connection factory without changing the scenario or production code. Corrected-revision build/native/regression qualification remains open. See [persistent service directory](service-identity/PERSISTENT_SERVICE_DIRECTORY.md).

## SI-02b acceptance / SI-02c1 candidate

Operator reported `SI-02b - ALL GREEN` after the corrected layout qualification. Native scenario and ordinary regression gates are accepted on operator evidence; final TRX/counts were not separately supplied. The SQL remains non-embedded. SI-02c1 adds the internal [governed service administration admission guard](service-identity/GOVERNED_SERVICE_ADMINISTRATION.md) using the existing trusted human context, exact registered manifest pin, identity-scope RBAC and audit activity context. Nineteen test cases added; execution pending. No permissions or production composition added. SI-02c2 must ensure consistent route-bound mutation composition, then qualify actual governed administration and explicitly promote the migration after shared-schema compatibility review. No merge or release.

## SI-02c1 acceptance / SI-02c2a route-bound directory operations

Operator reported `SI-02c1 - ALL GREEN`. SI-02c2a adds operation-bound reuse of the existing scope RBAC evaluator and internal governed directory reads/registration/transitions, with one immutable route shared by manifest lookup, grant projection and storage. Human audit activity is required for mutations. Eight new behavior cases, new tests/build NOT_RUN. No production DI, endpoints, SDK version or new grants; SQL candidate remains outside embedded migrations. SI-02c2b native composed administration and migration promotion/compatibility review remain OPEN. [Governed service administration](service-identity/GOVERNED_SERVICE_ADMINISTRATION.md).

## SI-02c2a acceptance / SI-02c2b native candidate

Operator reported `SI-02c2a - ALL GREEN`. SI-02c2b extends the isolated native PostgreSQL scenario with real catalog, grant projection, directory and transactional human audit readback, including authority removal and no unauthorized mutations. Authentication and external RBAC remain explicit test doubles; no live service authentication is claimed. Native build/execution and ordinary regression pending. Migration candidate remains non-embedded; explicit promotion/compatibility review follows qualification. [Governed service administration](service-identity/GOVERNED_SERVICE_ADMINISTRATION.md).

## SI-02c2b acceptance / SI-02 final staged migration

Operator reported `SI-02c2b - ALL GREEN`. Native governed administration acceptance is limited to the verified test composition; detailed TRX/counts not separately supplied. The [final migration gate](service-identity/MIGRATION_PROMOTION_AND_COMPATIBILITY.md) stages the identical reviewed SQL as version 0029, explicitly invokes the existing checksum-aware migrator on a fresh scratch database, and qualifies old-version-set rejection without weakening integrity. The ordinary migration set stays at 0001–0028. New build/native/regression runs remain open. No operational activation or rollout, no merge or SDK release. After successful final qualification, SI-03 may proceed while production schema compatibility and activation remain separate controlled rollout gates.

## SI-02 FINAL acceptance / SI-03a authentication foundation

The operator reported `SI-02 FINAL - ALL GREEN`. Accept isolated staged 0029 migration, directory and governed administration qualification; final counts/TRX were not separately supplied. SI-03a adds distinct confidential-client/public-key registration metadata, metadata-only eligibility and 28 domain cases. The target is OAuth client credentials with asymmetric client authentication, following RFC 9700, RFC 7523 and the November 2026 RFC 10070 audience update. No service token issuance, verifier, credential persistence, public endpoint, SDK release or operational schema change. [Authentication design and subsequent gates](service-identity/NON_INTERACTIVE_AUTHENTICATION.md).

## SI-03a acceptance / SI-03b1 placement and keys

Operator reported `SI-03a - ALL GREEN`. SI-03b1 adds 46 cases and the trusted issuer-wide placement inventory candidate, exact multi-database route lookup, platform RSA canonical public-key validation and terminal lifecycle rules. Build/regression qualification remains pending. [Confidential client placement and keys](service-identity/CONFIDENTIAL_CLIENT_PLACEMENT_AND_KEYS.md). SI-03b2 persistence and governed provisioning remain open; global uniqueness across deployment instances is not established by a single inventory snapshot. No operational migration, grants, client assertion validation, token issuance or production registration. No SDK release or merge.

## SI-03b1 acceptance / SI-03b2a candidate

Operator reported `SI-03b1 - ALL GREEN`. SI-03b2a implements the internal service client/key store, exact relational coordinates, public-key validation and readback, local uniqueness, lifecycle/version/retention guards and identifier-only transactional audit in a non-embedded SQL review candidate. Ten ordinary cases and an extended native scenario delivered; qualification pending. [Persistent client directory](service-identity/PERSISTENT_CLIENT_DIRECTORY.md). SI-03b2b coordinated issuer inventory, governed provisioning and migration promotion remain open. No global database uniqueness claim, no service authentication or production registration, no operational migration, SDK release or merge.

## SI-03b2a acceptance / SI-03b2b1 candidate

Operator reported `SI-03b2a - ALL GREEN`. SI-03b2b1 adds governed client/key operations on pre-reserved trusted placements, fixed independent capabilities, parent activation locks, and native human actor/audit and grant revocation qualification. Eighteen new ordinary cases. Source delivered, new build/native/regression qualification pending. [Governed provisioning](service-identity/GOVERNED_CLIENT_PROVISIONING.md). SI-03b2b2 coordinated inventory publication/retirement and staged migration 0030 promotion remain open. No token issuance, production DI, SDK release, shared migration or merge.

## SI-03b2b1 acceptance / SI-03b2b2 candidate

Operator reported `SI-03b2b1 - ALL GREEN`. SI-03b2b2 adds immutable sequential inventory snapshots with independently trusted activation pins, retained reservations, staged 0030 and native upgrade/reentry/old-version-set refusal tests. Eighteen new ordinary cases; all new compilation/native/regression checks pending. [Client inventory and migration](service-identity/CLIENT_INVENTORY_AND_MIGRATION.md). This qualifies a release-pinned inventory contract, not a distributed publication authority. Actual common-pin distribution, cross-instance activation, operational migration and service authentication remain separate gates. No SDK release or merge.

## SI-03b2b2 acceptance / SI-03c1 isolated assertion proof

Operator reported `SI-03b2b2 - ALL GREEN`; the isolated persistence and staged migration gate is accepted on operator evidence, with detailed TRX/counts not separately supplied. [SI-03c1](service-identity/CRYPTOGRAPHIC_ASSERTION_PROOF.md) adds the internal signed assertion verifier, 35 ordinary cases and a separate local qualification runner. New execution remains NOT_RUN. A proof is not service admission. The next gate SI-03c2 must qualify atomic durable replay consumption and fresh lifecycle checks on the resolved route. No production DI, endpoint, operational migration, SDK release or merge.

## SI-03c1 acceptance / SI-03c2 durable replay storage

Operator reported `SI-03c1 - ALL GREEN`; detailed TRX/counts not separately supplied. [SI-03c2](service-identity/ATOMIC_REPLAY_PROTECTION.md) adds internal route-bound PostgreSQL replay consumption with exact version and active-state checks, client-wide durable uniqueness, database clock checks, retained receipts and explicitly staged 0031. Fifteen ordinary cases and the extended scratch native scenario remain NOT_RUN. The next gate SI-03c3 must establish trusted proof-to-reservation composition and typed service admission. No operational migration, endpoint, token issuance, production DI, SDK release or merge.

## SI-03c3 — trusted authentication composition

The signed assertion verifier, independently pinned inventory, exact routed directory and durable replay authority are now composed in an isolated internal service. See [Trusted service authentication](service-identity/TRUSTED_SERVICE_AUTHENTICATION.md). No production endpoint or token issuance is activated. Qualification is pending; SI-03d follows after this gate.

## SI-03c3 acceptance / SI-03d1 opaque service-token profile

Operator reported `SI-03c3 - ALL GREEN`; detailed TRX/counts not separately supplied. [SI-03d1](service-identity/SERVICE_ACCESS_TOKEN_PROFILE.md) adds the server-only opaque token profile, typed metadata eligibility, cryptographic candidate material and admission-bound candidate preparation. Fifty-one ordinary focused cases and full regression execution remain NOT_RUN. SI-03d2 must establish the transactional persistent issuance and validation authority before any usable service access token may be exposed. No schema, public endpoint, human OIDC, production DI, SDK or main-branch change.

## SI-03d1 acceptance / SI-03d2a persistent token authority

Operator reported `SI-03d1 - ALL GREEN`; detailed TRX/counts not separately supplied. [SI-03d2a](service-identity/PERSISTENT_SERVICE_ACCESS_TOKENS.md) adds staged migration 0032, exact consumed-receipt binding, one committed registration per assertion, digest-only storage, current-state lookup and terminal token-specific revocation. Twenty-one new ordinary focused cases and the extended native scenario remain NOT_RUN. SI-03d2b must compose the public-credential lifecycle with trusted server-side issuance and typed online authentication. No production activation, endpoint, human OIDC, SDK or main change.

## SI-03d2a acceptance / SI-03d2b trusted token composition

Operator reported `SI-03d2a - ALL GREEN`; detailed TRX/counts not separately supplied. [SI-03d2b](service-identity/TRUSTED_SERVICE_TOKEN_AUTHENTICATION.md) composes fresh signed admission, atomic durable issuance, exact current readback and online bearer authentication with a typed service-only context. Forty-three new focused cases and extended native qualification remain NOT_RUN. SI-04 service RBAC follows after qualification. No migration SQL, human OIDC, production DI, public endpoint, SDK or main change.

## SI-03d2b acceptance / SI-04a service authorization foundation

Operator reported `SI-03d2b - ALL GREEN` after correcting the focused filter in commit 1fbb2ac8. Detailed final TRX/counts not separately supplied. [SI-04a](service-identity/SERVICE_AUTHORIZATION_FOUNDATION.md) adds explicit service-policy assignment, published grant provenance and isolated route-bound evaluation reusing the existing TRN compiler and RBAC adapter. Fifty-one focused cases and ordinary regression remain NOT_RUN. SI-04b adds persistent lifecycle and projection; SI-04c binds fresh typed service identity and trusted service-eligible operations. No schema, human OIDC, endpoint, production DI, SDK or main change.

## SI-04a acceptance / SI-04b persistent service policy assignments

Operator reported `SI-04a - ALL GREEN`; detailed TRX/counts not separately supplied. [SI-04b](service-identity/PERSISTENT_SERVICE_POLICY_ASSIGNMENTS.md) adds staged migration 0033, retained versioned assignment lifecycle, exact published managed-policy/model and tenant/resource binding, current grant projection and the existing mutation ledger. Twenty-two new focused cases and extended native qualification remain NOT_RUN. SI-04c must bind the live non-human authentication context to explicitly eligible operations and the current projection. No production activation, historical migration edits, human OIDC or SDK change.

## SI-04b acceptance / SI-04c1 authenticated operation gate

Operator reported `SI-04b - ALL GREEN`; detailed TRX/counts not separately supplied. [SI-04c1](service-identity/AUTHENTICATED_SERVICE_AUTHORIZATION.md) binds fresh service authentication to explicit server-owned operations and exact persistent service grants, reusing existing TRN/RBAC and confirming grants and token after positive evaluation on the original route. Thirty-six focused cases and extended native scratch qualification remain NOT_RUN. SI-04c2 adds typed service audit and external RBAC qualification. No new migration, public endpoint, production DI, SDK or main change.

## SI-04c1 acceptance / SI-04c2a typed service audit

Operator reported `SI-04c1 - ALL GREEN`; detailed TRX/counts not separately supplied. [SI-04c2a](service-identity/SERVICE_AUTHORIZATION_AUDIT.md) adds staged migration 0034, exact typed non-human actor evidence, mandatory confirmed audit before admission, correlation and post-audit token revalidation. Nineteen audit contract cases and thirteen additional operation gate cases, plus extended native qualification, remain NOT_RUN. SI-04c2b must qualify the actual external Multiplexed RBAC binaries and service integration. No historical migration, human audit/OIDC, production endpoint, SDK or main change.

## SI-04c2a acceptance / SI-04c2b real external RBAC qualification

Operator reported `SI-04c2a - ALL GREEN`; detailed TRX/counts not separately supplied. [SI-04c2b](service-identity/REAL_MULTIPLEXED_RBAC_QUALIFICATION.md) requires explicitly selected compatible RBAC binaries with matching fingerprints, all 17 existing real-engine tests, and the native signed-bearer/real persisted-grant/audit path with the actual adapter. Twelve concurrent concrete decisions and twelve synthetic-projection pattern evaluations extend the scratch qualification. The existing managed-policy concrete capability foreign key is verified; persistent wildcards remain a separate schema/authorization decision, not a claimed feature. New execution NOT_RUN. No production source, migration, SDK, endpoint or main change.

## SI-04c2b acceptance / SI-05a1 governed service assignment administration

Operator reported `SI-04c2b - ALL GREEN` with the real RBAC qualification runner. Detailed final TRX and binary fingerprints were not separately supplied. [SI-05a1](service-identity/GOVERNED_SERVICE_POLICY_ASSIGNMENT_ADMINISTRATION.md) adds dedicated identity-scope human read/write authority, exact assignment operations, bounded native listing and transactionally attributed mutation qualification. Thirty-three new administration cases and seven additional store cases, plus extended native qualification, remain NOT_RUN. SI-05a2 covers governed token revocation; production endpoints, SDK, release qualification and tenant-local delegation remain separate. No schema or historical migration change.

## SI-05a1 acceptance / SI-05a2 governed token revocation

Operator reported `SI-05a1 - ALL GREEN`; detailed final TRX not separately supplied. [SI-05a2](service-identity/GOVERNED_SERVICE_TOKEN_REVOCATION.md) adds dedicated human token administration authority, safe retained metadata and exact terminal revocation with mandatory co-committed actor evidence using staged migration 0035. Twenty-nine administration cases and twenty-three contract cases, plus extended native qualification, remain NOT_RUN. SI-05b covers explicit host/API and protected transport activation. No historical SQL, production endpoint, SDK or main change.

## SI-05a2 acceptance / SI-05b1 trusted host preparation

Operator reported `SI-05a2 - ALL GREEN` after the xUnit2031-only HF1 (`bdfea86`); final TRX not separately supplied. [SI-05b1](service-identity/TRUSTED_SERVICE_IDENTITY_HOST_PREPARATION.md) adds explicit disabled-by-default Development/Testing host composition, independent inventory and RBAC pins, exact route/model preparation and read-only staged migration metadata verification through 0035. Forty-six focused tests and extended native qualification remain NOT_RUN. No HTTP service endpoint, automatic migration, human OIDC change, SDK publication or main merge. SI-05b2 addresses protected token transport, followed by governed administration endpoints.

## Final integrated delivery

Operator reported `SI-FINAL - ALL GREEN` on 2026-12-11 after hotfixes `3d2aba2` and `8833895`. The [accepted final delivery](service-identity/SERVICE_IDENTITY_FINAL_DELIVERY.md) consolidates HTTP service token exchange and validation, governed human administration, TypeScript SDK, reusable React page and local package artifact qualification. Accepted source commit: `8833895805182a98c1663bc4513f0b4334887b1d`. The frozen scope is complete; no additional development milestones remain. The final artifacts were not independently inspected. Main merge, package publication, operational deployment and consumer-specific business integration are separate from this accepted development scope.

## Post-SI-FINAL backlog — deferred (2026-12-17)

- [ ] **Operation mandate Renew: calendar date and time.** In the shared Service Identities → Mandates drawer, provide a local date/time picker for the new expiration, show the selected absolute UTC expiry and next version, and require explicit administrator confirmation. Retain the existing successor CAS, scope/model/actor pins, audit, terminal revocation, natural-expiry rule, and duration-based API compatibility. The current temporary mandate limit is 1–1440 minutes; any change to that policy requires separate review. Validate the chosen expiry against the authoritative database clock, show expiration in the directory, and qualify UI/SDK/HTTP/store readback and invalid/stale/expired cases without modifying live grants. This is a deferred usability feature, not part of the already accepted SI-FINAL scope. No code, migration, deployment, or automatic renewal authorized in this backlog entry.
- [ ] **Consumer follow-up (VERIDYRA Native):** after the temporary SERVICE admission/campaign is qualified, review an explicit permanent standing-mandate enrollment or exact successor-head adoption for uninterrupted autonomous operation. Preserve existing history; do not reactivate expired temporary mandates that already have standing replacements. No unconditional grant or automatic extension.

- [ ] **Identity & Access administration UX — comprehensive shared-module improvement.** Defer until the current VERIDYRA qualification is finished. Review the entire administration experience (service principals, clients, verification keys, managed policies and versions, policy assignments, tokens, resource boundaries, and operation mandates), not only the renewal drawer:
  - Replace manual UUID entry with searchable, human-readable selectors for principals, tenants, businesses/resource scopes, published policy versions and model versions. Display policy and resource names in lists and confirmations; preserve exact immutable IDs, copy actions and diagnostic details.
  - Provide a guided enrollment and assignment workflow with a clear review of the selected tenant, principal, client, policy/version, exact scope and required operations; distinguish registration/import, activation and effective authorization. Show missing prerequisites and actionable refusal diagnostics (including exact-scope admission failures).
  - Improve directory search/filtering/sorting, status badges, expiry and history visibility, cross-links, context preservation, keyboard accessibility, and responsive details/forms. Include the calendar renewal backlog above and clear warnings for expiration and overlapping policy versions.
  - Review safe multi-operation mandate import/renewal and assignment administration: explicit bounded selection and approval, per-item outcomes, authoritative readback, partial-failure reconciliation, no automatic retry of uncertain mutations, and no implicit activation or expanded grants.
  - Implement improvements in the shared Identity & Access module for all consumers, with SDK/API compatibility and regression qualification of existing HUMAN/SERVICE flows. Preserve server-owned authorization, tenant/resource isolation, explicit lifecycle decisions, version history, audit, and fail-closed checks. Prioritize the UX backlog separately; no code, live configuration, migration or deployment is authorized by this entry.
