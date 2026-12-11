# Dynamic service operation mandate governance

## HF5.31.12b2b2i1 — durable registry foundation (candidate)

The current host loads deployment-owned OperationMandates into an immutable dictionary. This increment intentionally does not replace that live path. Identity owns the registry; VERIDYRA consumes authorization and owns business execution. A mandate is a restriction, not a grant.

### Storage candidate

[0036 candidate](schema-candidates/0036_service_operation_mandates.sql) is deliberately **outside** the production embedded migration catalog. It is embedded only in the explicitly opted-in native test project. The canonical migration ledger remains 0001–0035. No existing migration bytes change.

Logical identity is (identity_scope_id, application_key, mandate_id). Each append-only event carries exact client/principal/operation/manifest/model/tenant/resource/type/external-id pins, an increasing revision and a business mandate version. Import starts at revision one and the independently reviewed existing version (e.g. V3); no synthetic pre-import V1/V2 history is created. A missing head denies; it is not an invitation to fall back.

An explicit successor is permitted only after natural expiration of the current non-revoked version. It must increment the version and revision by exactly one, retain all pins, use a current non-overlapping time window of at most 24 hours, and retain active exact parent rows. The DB clock establishes transition time. The 60-second recent-start window is a candidate bound, not an automatic renewal policy. Revocation preserves the version and original time window, appends one terminal event, and remains available when a parent is disabled. Re-admission after revocation requires a separately reviewed new mandate identity; never resurrect this head.

The primary key serializes competing appends by expected next revision, including successor-versus-revoke races. Stale writers fail closed (constraint violation or uniqueness conflict). A latest-event view resolves head before checking version or status; never filter older active versions first. UPDATE, DELETE and TRUNCATE are refused. The existing transaction mutation ledger captures exact event coordinates; rollback removes both the append and its audit. This is storage integrity under normal DB privileges, not protection against a privileged database owner or proof of a governed human mutation.

The candidate checks durable registered parents, not service RBAC or the runtime's operation whitelist. Neither direct SQL nor the fixture's parent registration is a permission. No caller-facing administration endpoint, direct worker write, new grant, token issuance, runtime store or new authority source is enabled.

### Native qualification

The new test creates a generated local identity_service_qual_ scratch database using the private repository-root config.json already used by the local Identity launcher, applies the canonical migration catalog through 35, then applies only the candidate DDL to that database. It retains the database for inspection, never touches an operational database and never writes migration 36 into the canonical ledger.

The dedicated build property ServiceOperationMandateNativeQualification=true is the explicit opt-in. The test reads ConnectionStrings.IdentityAccessDefault through Npgsql, not PowerShell or environment variables. It requires the existing local generic_identity_access_default destination with explicit credentials, preserves the configured server/port and transport settings, opens only the postgres maintenance database, verifies actual loopback destination, port, user and CREATEDB, then creates a generated scratch database. No password prompt, no configuration writes, no fallback credentials. Keep config.json private and outside Git. From the Identity repository root:

```powershell
dotnet test tests/IdentityAccess.Tests/IdentityAccess.Tests.csproj -p:ServiceOperationMandateNativeQualification=true --filter "FullyQualifiedName~ServiceOperationMandateRegistryNativeTests" --logger "console;verbosity=detailed"
```

Expected: DYNAMIC MANDATE REGISTRY NATIVE FOUNDATION - GREEN. Covers exact route isolation, imported V3 with no fabricated history, stale/gapped/mismatched and invalid-parent refusal, 12 concurrent successors, 12 concurrent revocations, successor/revoke competition, terminal history and immutable rows, transactional audit and rollback. The test source has been authored and checked against the existing contracts; compilation, native execution and audit readback must still be verified locally. No production activation is authorized by this candidate.

### Next gate

After native GREEN: promote reviewed migration 0036 through the canonical migration path, update exact schema readiness and regression fixtures. Add a routed read port and explicit source mode with no fallback, compare the resolved current version and full immutable pins against the prepared operation/actor/route, re-read during the existing authorization gate before/after audit and immediately before delivering admission. Any revocation committed after the final read remains a separate point-in-time race; never advertise cross-database atomic authorization/effect. Add guarded human administration capabilities and transactional actor attribution before admitting operational mutations; then qualify live revoke/successor without restart, including same-token rejection and stopping subsequent worker effects. Keep existing static mode unchanged until explicit migration/admission. Worker enrollment and configuration pins in VERIDYRA must be revised separately, not silently switched. No automatic mandate renewal.


### 12 December 2026 — Dynamic mandate registry foundation accepted

HF5.31.12b2b2i1: operator reports GREEN on the combined LocalMandateQualificationSettingsTests and ServiceOperationMandateRegistryNativeTests invocation after the JSON-only configuration fix d4efb34. Accept the isolated durable registry foundation on operator confirmation; detailed xUnit output, individual PASS markers, scratch DB identifier and audit readback have not been supplied. Candidate 0036 remains outside the canonical 0001–0035 migration catalog. No operational migration, live authority switch or worker effect is implied. Configuration decision: new local qualification tooling reads the existing private repository-root config.json (ConnectionStrings.IdentityAccessDefault via Npgsql); no environment-variable configuration, repeated credential prompts or fallback credentials. Explicit build/command opt-in and isolated test DB checks remain required. Historical legacy qualification paths are not changed by this checkpoint. Next gate i2: reviewed promotion of migration 0036, routed registry read store, exact schema readiness and isolated regression qualification, before live authorization integration.
