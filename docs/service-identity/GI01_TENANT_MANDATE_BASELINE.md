# GI-01 — Exact service mandate compatibility baseline

Baseline main commit `0664e78c54196a9179a6099a36ec48eb19bdd75d`. Test scope only. No tenant inheritance is enabled. No private profile, live credential, database or running application is required. Use an independent checkout. Keep the 21 December 2026 demo installation unchanged, including its branch, packages, services, ports and configuration. Deployment requires a separate owner decision.

## Current path and compatibility obligations

| Boundary | Current behavior | Extension constraint |
|---|---|---|
| ServiceIdentityHostConfiguration and ServiceOperationMandate | The host prepares a placement, operation and exact resource reference. The resource has to be active and match type, external ID and model. | Missing new configuration keeps exact selection. A missing resource must never mean all businesses. |
| PostgreSQL migrations 0036 and 0037, ServiceOperationMandateRegistry | Registry templates pin allowed coordinates. The durable head determines validity, revision, successor or revocation. Standing and temporary lifetimes are distinct. | Preserve old rows, digests and migration bytes. Do not derive tenant scope from a null expiry. |
| ServiceOperationMandateHttpEndpoints | V1 HTTPS POST uses a mandate ID and version. Query parameters, target bodies and mixed human credentials are refused. The response projects exact target and audit metadata. | Keep this route intact. Use a separate typed contract for requests that must identify a concrete business under a tenant policy. |
| ServiceOperationAuthorizationGate | Actor, registered operation, route, scoped assignment, RBAC, audit, resource and registry confirmations constrain admission. A resource version change can invalidate a positive evaluation. | Resolve centrally before RBAC. Confirm membership, policy and exception revisions again before releasing a decision. Revalidate for each sensitive operation. Preserve non-resource operations. |
| ServiceOperationMandateAdministrationOperations and packages/auth/src/service-identity.ts | Human administration binds context and expected version or revision. The SDK delegates list, import, successor and revoke. | Reuse the human guard. Separate preview from mutation. Never infer authority from the presence of a template. |
| packages/react/src/pages/ServiceOperationMandates.tsx | The existing panel displays templates and retained heads. | Add server-derived effective coverage, source and exceptions. No client-side policy evaluator. |

## Qualification

From the repository root run `& .\scripts\service-identity\qualify-gi01.ps1` with Node 24 and a .NET 10 SDK matching global.json. Standard dependency restore may require package access. Both native database test switches are off. The runner requires a new TRX file, successful cases from both suites and all three added cases. No application startup or configuration changes are requested.

The Node checks inspect the V1 route, visible response fields and errors in source. They also execute the real administration binding with a test client. These are not HTTP transport tests. The .NET theories exercise the existing authorization gate with test stores. The two initial mismatches must deny before grant reads. Replacing a scope after audit must deny even if the replacement has the same row version. Existing variants cover expiry, revocation, policy refusal, mixed credentials and registry changes.

## Next decisions and estimate

Keep ten Identity packs plus two separate consumer packs. Reserve up to three additional packs for model governance, extra supported SDKs and independent consumer provisioning. No storage or rollout estimate can assume the live demo is available.

1. GI-02 specifies explicit participation, direct-only operation, inherited operation and overriding exclusion. Reject contradictory selection. A revoked direct selection cannot silently switch to inheritance. Add a matrix for new, transferred, suspended and cross-tenant businesses.
2. GI-03 adds versioned storage and concurrency tests on an isolated database. GI-04 implements one server resolver. GI-05 rechecks revisions around authorization and audit. Re-estimate after GI-05.
3. GI-06 through GI-08 cover administration, SDK compatibility and the existing UI. GI-09 requires physical isolated HTTPS and PostgreSQL tests. GI-10 verifies rollback with exclusions, regression and operating guidance.
4. Consumer integration remains separate. VERIDYRA currently requires an exact business mandate and exact capture and publication pins. No release of a V1-compatible synthetic child grant. PHYSICAL-16 requires its own independent evidence and commit-fence qualification.
