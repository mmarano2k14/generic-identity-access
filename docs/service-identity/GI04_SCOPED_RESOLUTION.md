# GI-04 — Scoped service mandate selection

GI-03 operator run confirmed the 37 migrations and the separate candidate, V1 preservation, DDL rollback, 11 events, 11 audit records, 16 refusals and one winning writer. GI-04 adds a reverse lookup index to the disposable candidate only. No embedded migration, registration, active credential or API change.

Run from the existing checkout with Node 24, .NET 10 and Docker Linux containers.

```powershell
& .\scripts\service-identity\qualify-gi04.ps1
```

The existing baseline runs first. The GI-03 harness then uses an independent disposable database in resolver mode. It prepares the exact SQL constant from PostgreSqlServiceMandateResolver and forwards the 23 synthetic observations through stdin to the compiled application resolver. No policy interpretation is implemented in JavaScript. This path checks the SQL and the decision logic together. It does not open the production Npgsql connection factory, exercise real authentication or issue an admission.

## Selection contract

The server must derive all coordinates from authenticated placement, registered operation, model and concrete target. Never accept a policy snapshot from a caller. One SQL statement checks active parents, entity identity, tenant and manifest. It retrieves the latest service, operation, membership and parent events, plus at most two distinct exact mandate heads. Two exact IDs are sufficient to detect ambiguity. Lookup errors must propagate. No legacy retry.

A direct head takes precedence by default, including expired and revoked history. An operation-specific direct requirement cannot fall back. A parent can be selected only for explicitly enrolled resources with no blocking direct history. Service and operation exclusions override both paths. A resource version mismatch invalidates prior membership or exception evidence. The GI-02 selector handles final precedence. A path carries a candidate ID and version, never execution authority.

## GI-05 boundary

Keep V1 unchanged. Require an explicit registry-enabled boundary for this reader and enforce trusted operation templates including any direct template without an imported head. Verify service identity, current authorization, target and RBAC. Re-read and structurally compare the coordinates, resource version, revisions, selected mandate and clock validity around audit. Never use reference equality for arrays. Deny a changed or missing decision. Do not treat these checks as an atomic fence for external business commits.
