# SI-03b2b1 — Governed client provisioning and key rotation

**Date:** 2026-12-10  
**Status:** SI-03b2b1 ALL GREEN reported by operator. SI-03b2b2 pinned inventory and staged migration qualification delivered; execution pending.
**Scope:** Internal administration of pre-reserved client placements; no public endpoints, live authentication or production composition.

## Authority and inventory

The existing trusted human administration guard now exposes fixed internal entry points for the following additional concrete capabilities:

| Resource | Feature | Action |
| --- | --- | --- |
| identity-access | service-client | read |
| identity-access | service-client | write |
| identity-access | service-client-key | read |
| identity-access | service-client-key | write |

The existing service-principal capability and its behavior are preserved. A registered manifest must declare the exact requested capability, and the existing identity-scope RBAC evaluator must allow the operation. Nothing here automatically declares permissions in operational catalogs, publishes a grant, or creates a human or service credential.

ServiceClientAdministrationOperations uses the same resolved route for admission and persistence. The client ID must resolve to a pre-reserved immutable placement in the trusted issuer inventory. Scope and application must match the admitted route. Registration uses the already reserved ID, not a caller-generated placement, and key IDs are generated internally. Missing or out-of-bound read targets return no record; missing or ineligible mutation targets are refused. Unknown placements cannot cause directory reads or writes. Readback verifies client/key provenance. Public key administration returns metadata, not stored DER bytes.

Inventory publication, cross-instance coordination, tombstones, and deployment activation are not implemented. The registry is still an immutable candidate snapshot. A reserved placement must remain discoverable for revocation/retirement, and an identifier must not be reassigned. The final provisioning contract must ensure those guarantees across physical destinations and issuer instances. This increment does not claim global uniqueness across databases.

## Lifecycle and audit

The governed operations are client read, registration and status transition, and key metadata read, registration and status transition. New clients and keys are Pending. Client registration requires an active principal at the operation precheck. Key registration requires an active principal and a Pending or Active client. Key bytes are copied, validated using the existing canonical RSA profile and fingerprinted internally; the directory revalidates the stored material. Missing audit Activity prevents writes. Every operation independently checks authorization.

Client activation requires an active principal. Key activation requires both active principal and active client. The PostgreSQL repository now repeats these checks under parent row locks inside the same transaction as the optimistic activation mutation. Lock order is principal then client. Activation cannot commit against a parent status change that has already committed; a conflicting change waits for the activation transaction or is observed before activation. No distributed transaction or atomic RBAC revocation fence is claimed. New Pending registrations still use prechecks followed by insertion; no parent-lock guarantee is asserted for those non-activating inserts.

Suspension, retirement and key revocation do not require active parent metadata. No automatic cascading status updates are introduced. An active key beneath a suspended principal or retired client does not imply eligibility. Terminal retirement and revocation remain irreversible. Current-state revalidation at authentication and resource use remains future work.

The existing transactional mutation ledger records safe identifiers and human actor context. No private key, JWT, assertion, public DER or fingerprint is included in the new client/key audit record-key projection.

## Qualification

Eighteen new ordinary behavior cases exercise exact capability separation, trusted placement boundaries, parent lifecycle checks, audit context, canonical public material, key metadata readback, retirement/revocation behavior and distinct concurrency failures.

The existing native client/key scenario additionally checks activation refusal under Pending principal, Pending client and Suspended principal. All original eleven client/key audit events and rollback checks are preserved. The governed native scenario uses the actual PostgreSQL connection factory, catalog, scope grant reader, principal/client/key stores, platform public-key validator and route-bound guard. Its trusted human authentication context and exact RBAC adapter remain explicitly qualification-only doubles. It checks denial without authority, reservation-bound registration, independent client/key grants, two-key rotation, refusal under inactive parents, allowed key revocation while suspended, subsequent denial after write-grant removal, and client retirement. Exactly eight governed client/key mutations must carry the expected scope, application, human actor, session, client, authentication context, correlation and identifier-only record keys.

Run from the isolated Windows worktree:

```powershell
.\scripts\service-identity\qualify-persistence.ps1
```

The wrapper creates a fresh local scratch database, preserves the prior native stages, runs the extended scenario and verifies its TRX before restoring the ordinary build and running all regressions. Expected final label: SI-03b2b1 - ALL GREEN. New execution is pending; do not treat implementation assertions as observed test results.

## Remaining gates

SI-03b2b2: review and qualify authoritative issuer-wide inventory publication/retirement and multi-instance consistency, staged migration 0030 promotion and compatibility. Keep ordinary migration discovery at 0001–0028 and operational rollout separate until explicitly approved. The candidate SQL is unchanged from SI-03b2a and remains non-embedded. No operational database, SDK, existing human OIDC protocol or production DI is modified. SI-03c will implement cryptographic service authentication and replay prevention only after these foundations are qualified.

## SI-03b2b1 acceptance / SI-03b2b2 candidate

Operator reported `SI-03b2b1 - ALL GREEN` after the combined native and regression runner; detailed TRX and counts were not separately supplied. The isolated governed provisioning gate is accepted. [Pinned client inventory and migration](CLIENT_INVENTORY_AND_MIGRATION.md) now provides immutable issuer/revision/hash publication validation, append-only reservations and explicit staged migration 0030. New qualification is pending. The deployment authority and cross-instance activation are not implemented by the snapshot validator; actual coordinated rollout remains an explicit production gate. No service authentication is enabled.
