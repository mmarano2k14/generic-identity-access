# Dynamic service operation mandate governance

## HF5.31.12b2b2i1 — durable registry foundation (candidate)

The current host loads deployment-owned OperationMandates into an immutable dictionary. This increment intentionally does not replace that live path. Identity owns the registry; VERIDYRA consumes authorization and owns business execution. A mandate is a restriction, not a grant.

### Storage candidate

[0036 i1 historical candidate](https://github.com/mmarano2k14/generic-identity-access/blob/715303cf4c66d4dc453ffc42671fd57d04220f11/docs/service-identity/schema-candidates/0036_service_operation_mandates.sql) is deliberately **outside** the production embedded migration catalog. It is embedded only in the explicitly opted-in native test project. The canonical migration ledger remains 0001–0035. No existing migration bytes change.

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


## HF5.31.12b2b2i2 — canonical migration and routed read store (candidate)

Promote the exact i1 SQL blob (3fc6454ebaad5a66d65167e7168ea9f552f97a78) unchanged into [canonical migration 0036](../../src/IdentityAccess.Infrastructure.PostgreSql/Migrations/0036_service_operation_mandates.sql). The historical candidate header is retained deliberately to preserve the qualified bytes; catalog membership, not the comment, makes it canonical. Remove the separate test resource. Prior migrations 0001–0035 and their checksums are untouched. The normal migrator and exact schema readiness probe discover the complete 36-entry catalog automatically; an old 0035 route is not ready for a newly built service-identity host. Do not restart a newly built host against an unmigrated operational DB. Operational upgrade is **not** part of this qualification; prepare a separate reviewed JSON-only backup/migration procedure before touching it. The old legacy upgrade wrapper has its migration-count pins advanced only; it is not the new qualification procedure.

`IServiceOperationMandateStore.GetHeadAsync` reads the latest event through the supplied immutable resolved route. Scope and application are derived from the route; the exact mandate ID is a parameter. A missing head returns null, expired/revoked heads remain visible, SQL errors/cancellation propagate, and no cached or older-version fallback exists. Complete immutable actor/client/model/manifest/tenant/resource/type/external ID coordinates are reconstructed as typed metadata. Registration in staged stores does not connect the port to the live gate. No write API, grant, automatic import, worker change, or runtime authority switch. `IsWithinValidityWindow` is a metadata predicate, not permission.

The existing dedicated JSON-only qualification now creates a fresh database, applies 0001–0035 via the existing historical prefix path, seeds registered parents, verifies incomplete schema readiness and missing-store failure, applies canonical 0036, verifies all prior migration receipts and parent snapshots unchanged, exact 0036 checksum, repeated migration, refusal of old catalog and readiness. It then reruns the complete i1 lifecycle/concurrency/audit campaign and compares fresh typed store reads against the independent SQL observations, including expired/active/revoked heads, identical ID in different identity scopes, unrelated application, and rolled-back/absent ID. Five additional ordinary contract tests exercise route preservation, no retry on storage failure, cancellation/invalid identifiers, exact typed provenance, validity boundaries. No operational DB accessed. Same physical scratch database hosts distinct logical routes; separate physical databases are supported through the existing connection factory but not demonstrated by this test.

```powershell
dotnet test tests/IdentityAccess.Tests/IdentityAccess.Tests.csproj -p:ServiceOperationMandateNativeQualification=true --filter "FullyQualifiedName~LocalMandateQualificationSettingsTests|FullyQualifiedName~ServiceOperationMandateStoreContractTests|FullyQualifiedName~ServiceOperationMandateRegistryNativeTests|FullyQualifiedName~PostgreSqlMigrationIntegrityTests" --logger "console;verbosity=detailed"
```

Expected: DYNAMIC MANDATE CANONICAL MIGRATION AND ROUTED STORE - GREEN. Source candidate, local compilation/tests/native execution pending. After acceptance, i3 introduces explicit live source mode and repeated authorization-fence reads; i4 human administration and i5 live transition proof remain separate gates. No new environment-variable configuration; existing private config.json only.


## HF5.31.12b2b2i3+i4 — final Identity development pack (candidate)

Operator supplied HF5.31.12b2b2i2 - GREEN on 12 December 2026 after the prescribed build, JSON-only parser, store, canonical migration and isolated native regression sequence. Acceptance is based on the operator marker; detailed test counts, scratch database ID and raw audit receipts were not supplied. This does not establish operational migration or live authorization integration.

The existing static mode remains the default. Explicit trusted private JSON configuration under `IdentityAccess.ServiceIdentity` selects `"OperationMandateSource": "registry"`. Existing `OperationMandates` entries remain reviewed, immutable coordinate templates and baseline import metadata (including original version and interval), not current authority. Registry mode requires active configured templates, but an absent, expired, superseded or revoked registry head can never fall back to those templates. Keep the template version/interval unchanged across successor events. The registry is scoped by the authenticated actor's pinned route; no caller-chosen physical DB. Prepared client, operation, manifest, model, tenant, resource and external ID coordinates remain exact. Version/revision progression is verified against the imported baseline. Source mode is an explicit deployment decision, not a runtime retry mechanism.

The existing machine HTTPS check endpoint and response contract are preserved. Registry mode first authenticates the machine, resolves the exact current head and passes it into the existing RBAC/resource/audit gate. Four additional fresh registry confirmations fence initial evaluation, before recording an allowed audit, after the audit and before returning admission. A changed head, missing head or expired authority denies; storage failures are unavailable; no automatic grant or renewal. Static mode retains its previous scope checks. A successful check is point-in-time evidence, never an execution lease; a revocation committed after the final read is not atomic with a later cross-database business effect.

Human administration uses the existing identity-scope human guard and HTTPS transport with dedicated capabilities `identity-access/service-operation-mandate/read` and `identity-access/service-operation-mandate/write`. They must be explicitly declared in the pinned administration model and granted by the authority owner; existing service-token or service-principal rights do not substitute. No manifest or grant is changed by this pack. Machine credentials remain rejected by the human administration transport.

Under the existing administration base path `/api/v1/identity-scopes/{identityScopeId}/applications/{applicationKey}/service-identity` (registry mode only):

| Endpoint | Strict body | Effect |
|---|---|---|
| GET /mandates/{mandateId} | None | Retained latest head (including expired/revoked) |
| POST /mandates/{mandateId}/import | expectedVersion | Import the exact reviewed configured baseline once; no fabricated prior history |
| POST /mandates/{mandateId}/successor | expectedRevision, expectedVersion, durationMinutes | Explicit next version after natural expiry; duration 1–1440 min; start from DB clock |
| POST /mandates/{mandateId}/revoke | expectedRevision, expectedVersion | Append terminal revocation retaining version and interval |

No caller-provided actor, client, resource, capability or policy coordinates. All mutations are constrained to prepared templates. The server constructs the admitted human actor, verifies the exact prior head, uses the existing 0036 append guards/CAS, re-reads the inserted event, and requires exactly one co-committed matching human actor/session/client/context/correlation audit while the session deadline remains current. A mismatched or missing audit rolls back. Stale transition conflicts return 409; uncertain commit/storage failure is not retried. Revoked mandate identities cannot be resurrected. New unrelated templates are outside this pack.

Qualification: existing JSON-only isolated canonical migration/concurrency campaign extended with actual PostgreSqlConnectionFactory and governed write-store import, concurrent succession, stale/terminal refusal, mismatched/expired actor rollback and exact transaction audit. This native test uses synthetic human context; separate behavior tests exercise the real guard with fixture admission and dynamic gate revocation points. No actual human login or live HTTP/worker campaign is claimed here. Six added gate cases, two explicit source-mode cases, eight new registry/admin cases, and expanded isolated native mutation test authored. Local .NET compilation and execution are pending. No new migration, no config edit, no operational DB mutation, no grant, no SDK change.

```powershell
dotnet test tests/IdentityAccess.Tests/IdentityAccess.Tests.csproj -p:ServiceOperationMandateNativeQualification=true --filter "FullyQualifiedName~ServiceOperationMandate|FullyQualifiedName~LocalMandateQualificationSettingsTests|FullyQualifiedName~ServiceIdentityHostPreparationTests|FullyQualifiedName~ServicePrincipalAdministrationGuardTests|FullyQualifiedName~ServiceAccessTokenAdministrationOperationsTests|FullyQualifiedName~ServiceIdentityHttpTransportTests|FullyQualifiedName~PostgreSqlMigrationIntegrityTests" --logger "console;verbosity=detailed"
```

Require DYNAMIC MANDATE GOVERNED MUTATION STORE - GREEN and DYNAMIC MANDATE CANONICAL MIGRATION AND ROUTED STORE - GREEN plus all selected tests passing. The generated scratch DB is retained for inspection.

**Fixed remaining scope:** after this development pack is GREEN, one consolidated i5+i6 live qualification: reviewed JSON-only backup and 0036 upgrade, approved dedicated human administration capability/assignment, one explicit mode switch/import, successor and same-token predecessor refusal, terminal revocation with no new worker effect, and exact worker provenance/readback. Adapt the existing worker's static enrollment lifecycle to the reviewed dynamic version without implicit mandate renewal. Preserve old receipts and stop/reconcile on failures. No new infrastructure feature pack. Existing 0035 operational schema is still incompatible with a newly built service Identity host; do not restart or switch mode before the final reviewed procedure.


## HF5.31.12b2b2i5+i6 — consolidated final live qualification

Operator supplied HF5.31.12b2b2i3+i4 - GREEN after the combined development qualification on 12 December 2026. Accept the selected source, gate, administration and isolated native mutation tests on the operator marker. Raw test counts and native audit receipts were not supplied. No operational 0036 installation, actual human administration or live worker transition is implied.

The last development pack is complete. One live campaign remains. Do not expand the functional scope.

Step 1 uses the operator-only local maintenance command in `scripts/postgresql/LocalIdentitySchemaUpgrade`. It reads only the existing private root `config.json`, resolves the enrolled consumer-app route through the existing JSON routing provider, pins the actual local database/OID/user, verifies all existing migration names and checksums against the embedded catalog, and reports a non-secret approval digest. Inspection is read-only. The apply command requires the exact reviewed digest, stopped 5080/7080 listeners, and no other client connections. Stop all materialization workers before apply.

```powershell
cd D:\Dev\Personal\identity-access
git pull --ff-only origin main
dotnet run --project scripts/postgresql/LocalIdentitySchemaUpgrade/LocalIdentitySchemaUpgrade.csproj -- inspect
```

Review database generic_identity_access_default, local address, exact ledger 35, and pending migration 0036. Only if correct, stop the existing API/workers and other clients, and apply with the digest returned by inspection:

```powershell
$UpgradePin = Read-Host "Reviewed 0036 upgrade approval SHA-256"
dotnet run --project scripts/postgresql/LocalIdentitySchemaUpgrade/LocalIdentitySchemaUpgrade.csproj -- apply $UpgradePin
```

No environmental credential configuration or repeated password prompt. The tool uses a temporary private libpq passfile under the user's local application-data backup directory to authenticate pg_dump with the existing JSON credentials, deletes it in a finally block, retains a full custom-format backup and verifies pg_restore --list plus SHA-256. Listing verifies archive readability, not full restore qualification. Existing privileges must permit the dump and migration; no auto-grant. The tool rechecks database identity/history/client activity and config bytes before invoking the normal embedded migrator, verifies all 35 previous ledger receipts unchanged, exact full catalog and empty fresh registry. No automatic restore, schema reset, seed, grant or change to config.json. The operator must keep other writers stopped throughout; listener/activity checks cannot exclude arbitrary concurrent clients starting after a check. Existing 0036 is read-only accepted without re-running migration. Source authored, local compile and actual upgrade remain pending.

After successful schema readback, start the usual static-configured host with the existing JSON, register the reviewed successor administration manifest and verify the human's dedicated authorization before switching explicitly to registry mode. The existing static baseline mandate remains unchanged until imported; do not use the old configuration successor tool in registry mode. The final live authority and worker receipt campaign follows only the approved exact scope. This remains a single i5+i6 qualification, not a new development roadmap.


### Operational Identity schema 0036 — GREEN

12 December 2026 — HF5.31.12b2b2i5+i6 operational upgrade step accepted on operator evidence: inspection reported generic_identity_access_default, OID 16388, 127.0.0.1:5432, complete 0035 ledger, stopped Identity listeners and zero other clients. Reviewed 0036 migration checksum 48ebf97622bbc2a5f1edaee58366432e910625ce5e1637a9a40b6ebd2869a35c. Operator then supplied IDENTITY 0036 OPERATIONAL UPGRADE - GREEN and exact readback '35 prior receipts retained; canonical 0036 installed; empty registry; no grant or config change.' This confirms the local tool completed; backup filename/hash and raw DB ledger were not supplied. No independent DB access. Continue the existing consolidated final live campaign: restart Identity in its unchanged static configuration, register immutable administration-only manifest 2026121201 through the existing authorized Security Models UI, verify 12 declarations and exact SHA-256 277bfd7213f69c5fe1186a9bc4236a0ed7334267b5ca500376c9d9f33e13387c. The new fingerprint was independently derived from the canonical manifest algorithm and its output cross-checked against the previous accepted 2026121101 fingerprint. Registration is not a grant; preserve existing business model 2026121002, principal/client/key, inventory and mandate baseline. Do not switch registry mode, grant rights or start workers until actual admission/model readback. No additional architecture milestone.
