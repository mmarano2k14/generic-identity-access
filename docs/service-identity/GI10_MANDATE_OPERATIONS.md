# Tenant mandates candidate and rollback guide

The candidate is the tested commit on feature/m2m-tenant-mandates. Use the revision and Git tree IDs recorded in qualification.json to pin the API source, tests, TypeScript client, auth bindings and React UI together. These are unpublished source versions. This qualification does not install the candidate schemas, enable V2 on a deployed host, publish packages or authorize changes to VERIDYRA.

## Run the isolated suite

Use the existing checkout with the supported .NET 10 SDK, Node 24 or newer, a local Linux Docker engine and the reviewed net10.0 distribution containing Multiplexed.Rbac.Core.dll and Multiplexed.Abstractions.dll. Pass the directory as -RbacReferenceDirectory to scripts/service-identity/qualify-mandate-release.ps1. No secret is requested. The operator selects the trusted binaries. Hashes detect changes during the run.

The runner checks the tracked candidate paths, executes storage, effective authorization and audit, SDK and review UI tests, then runs six distinct HTTPS cases. The SDK case includes the baseline and recovery. The other cases cover rollback, application isolation, relocation, human administration and load. This is the mandate regression suite. UI interaction uses a simulated transport. The administration test logs in using test wrappers around the local authentication service. No production session is used.

GI10_REPORT locates the temporary report. Each HTTPS stage has a separate TRX and a separate disposable cluster. The load JSON is copied beside the report. Only the final GI10_MANDATES_GREEN marker with all nine stages completed counts as a pass. On failure retain the incomplete report and inspect the named stage. Check cleanup when interrupted. Remove only a positively identified disposable resource. Never rerun a business delivery to recover a qualification.

## Rehearsal and operating boundary

1. Freeze governance changes and stop new admissions on the affected route. Drain outstanding work. Preserve the approved inventory, revision, governance and audit history. Treat unknown or changing state as blocked.
2. Stop the effective host before opening any legacy path. Keep every migrated tenant unavailable to V1, even if some direct mandates still look valid. Never use a V2 denial or outage to trigger V1 fallback.
3. In the isolated test, T1 has six direct A and two direct B templates. B is excluded and one parent is revoked. T2 has six direct D templates with no governance history. The test rejects T1 inventory selection, then starts a V1-only host with the explicit T2 inventory. All eight T1 direct identifiers and a parent identifier must fail. All six T2 checks must authenticate and produce distinct V1 audit records. The V2 route must be absent.
4. Stop V1. Compare the fingerprint of the direct and governance streams, their mutation audits, V2 decisions and details. Keep the new V1 audit rows. Never drop tables, delete events or restore a pre-revocation database.
5. Restart the effective host in isolation. Recheck the exclusion, revoked parent, unaffected direct and inherited controls on the same token. A failed check keeps the route closed. Operational restoration requires an explicit reconciliation and owner decision.

The allowlist and the absence-of-history check are test host composition under a single writer. An old deployed binary does not learn to enforce V2 exclusions. Production needs an enforced routing boundary and a write freeze or equivalent coordination throughout rollback. No automatic cutover is installed.

## Measured reference

Operator-reported GI09G, revision 2528d7dda1749b299e6606609d6411a623721a6a. There were 120 measured sequential HTTPS decisions per row after warm-up. SQL counts include top-level statements and connection overhead.

| Businesses | Source | Mandates | Memberships | SQL per decision | p50 ms | p95 ms | p99 ms |
|---:|---|---:|---:|---:|---:|---:|---:|
| 1 | Exact | 6 | 0 | 61 | 58.133 | 64.336 | 68.199 |
| 1 | Tenant | 6 | 1 | 49 | 49.601 | 55.465 | 59.660 |
| 10 | Exact | 60 | 0 | 61 | 57.652 | 65.201 | 72.850 |
| 10 | Tenant | 6 | 10 | 49 | 50.244 | 56.202 | 58.151 |
| 100 | Exact | 600 | 0 | 61 | 55.954 | 61.300 | 74.283 |
| 100 | Tenant | 6 | 100 | 49 | 49.875 | 55.198 | 58.859 |
| 1000 | Exact | 6000 | 0 | 61 | 57.767 | 80.639 | 167.500 |
| 1000 | Tenant | 6 | 1000 | 49 | 50.295 | 63.568 | 102.728 |

These measurements do not establish throughput or a production latency guarantee. Both modes still require 1000 active resource assignments at the largest size.

## VERIDYRA handoff after qualification

For V-01 pin the tested source revision and follow GI07_MANDATE_SDK.md. Use checkExactMandate only on explicitly legacy routes. For checkEffectiveMandate supply independent trusted expectations for the concrete resource, actor, application, model, policy, source and mandate. Never derive the expected source from a returned proof. A review grants no execution authority. Check again before sensitive effects.

V-02 must still demonstrate the six actual operations for both isolated businesses, distinct fresh observations, governed captures and publications, B3A reconstruction against its own baseline and a separately verified commit fence. PHYSICAL-16 remains open. No rollout, change to a demo profile, business write or extension of the freshness window is authorized.
