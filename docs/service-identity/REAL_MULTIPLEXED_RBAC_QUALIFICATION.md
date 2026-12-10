# SI-04c2b — Real Multiplexed RBAC qualification

**Date:** 2026-12-10  
**Status:** SI-04c2b ALL GREEN reported by operator. SI-05a1 governed assignment administration candidate delivered; new qualification pending.

## Required distribution and evidence

The local runner requires a trusted, explicitly selected directory containing Multiplexed.Rbac.Core.dll and Multiplexed.Abstractions.dll. Supply -RbacReferenceDirectory, reuse MULTIPLEXED_RBAC_REFERENCE_DIR, or enter the directory when prompted. No automatic discovery, download or substitution with a test adapter is allowed.

The runner captures the SHA-256 fingerprints of both selected files and verifies that they remain unchanged before, between and after the external and native qualification processes. The actual compatibility report in the native test must match both expected fingerprints and include assembly versions. The existing external integration suite verifies the same pins on each adapter creation during this run. The native test writes the versions and fingerprints to test output. Pins identify the operator-selected artifacts for this qualification; they do not independently certify the trustworthiness, signatures or release provenance of the binaries. The operator must use a trusted distribution.

The existing authorization-source consistency validation and the complete 17-case real external integration suite must pass. Its context-isolation test explicitly schedules 64 tasks. The fresh external TRX must contain exactly 17 passed results. The previous ordinary suite remains independent of external binary configuration.

## Real service authorization against PostgreSQL

The complete isolated native scenario still exercises migrations 0001–0034 and prior identity lifecycle gates. At its start, a real MultiplexedRbacAuthorizationAdapter is constructed and checked against the required compatibility report. That same adapter is passed to the signed-service-token operation scenario. No exact-fixture fallback is permitted in that scenario. Earlier isolated grant/administration tests retain their deliberately scoped fixture adapters.

The service scenario uses actual signed assertions, committed opaque tokens, online authentication, persisted published managed-policy statements, active service assignments, the original routed database, explicit operation definitions and durable typed authorization audit.

The real adapter evaluates allowed reads and denied writes with nonempty projected grants. Other tenant/resource targets are denied before unsafe projection. Revocation hooks delegate the decision to the real adapter before changing the real grant or token state. A separate missing-distribution adapter intentionally demonstrates typed technical failure, no admission and a corresponding audit outcome. This is a controlled unavailable-provider test, not a fallback.

Twelve concurrent requests exercise alternating read and write capabilities on a shared real adapter with an active persisted read grant; exactly six are allowed, six denied, and the six returned admissions carry distinct audit event IDs. Existing audit readback verifies the updated expected counts and exact original admission/event correlation.

## Wildcard boundary

The six supported grant-pattern forms are also exercised through ServiceCapabilityAuthorizationEvaluator, the existing TRN compiler and the same real adapter, with two concrete requested capabilities for each pattern (12 evaluations). The manifest is read from real scratch PostgreSQL, but the projected grant is an explicitly synthetic test value. It is not persisted or connected to the host operation gate.

Important existing schema limitation: migration 0023 retains fk_managed_policy_statements_capability, requiring each managed-policy statement to reference a declared concrete application capability. Migration 0006 applied wildcard support to the older policy_statements table, not to managed_policy_statements. No later migration through 0034 changes that managed-policy foreign key. The native scenario asserts that a wildcard managed statement is refused with the corresponding foreign-key violation. Real wildcard engine behavior and wildcard-capable projection are not proof of durable managed-policy wildcard support. A separately reviewed extension is required if persisted wildcard assignments are desired; existing human policy semantics must not be changed implicitly by this qualification.

## Local verification

Run from the development/service-identity worktree:

```powershell
.\scripts\service-identity\qualify-persistence.ps1 -RbacReferenceDirectory "<trusted directory containing both DLLs>"
```

The runner also accepts the existing MULTIPLEXED_RBAC_REFERENCE_DIR environment variable, or prompts for the directory when absent. It requires the actual 17-case engine TRX, the complete passed native scenario, previous focused gates and ordinary solution regression before printing SI-04c2b - ALL GREEN. Missing/incompatible binaries, fingerprint mismatch, any failed/skipped test or native failure prevent that marker. The PostgreSQL target remains a newly created local scratch database.

No new ordinary test cases, production source, schema migration, external engine change, human authentication/audit, production DI, SDK or endpoint is introduced. External RBAC execution and native verification require the operator's real local distribution and PostgreSQL. Governed administration, transport activation, retention and consumer-owned mandate/effect authorization remain subsequent gates.

## SI-05a1 follow-up

See [Governed service policy assignment administration](GOVERNED_SERVICE_POLICY_ASSIGNMENT_ADMINISTRATION.md). The real pinned adapter remains mandatory in the native runner and is reused for the new scope-administration scenario. Prior managed-policy wildcard storage limitations remain unchanged.
