# Resource-scoped shared group memberships — candidate

One native Tenant/application Group ID may be used across independently assigned ResourceScopes. No template, clone, separate role catalogue or application-owned RBAC engine is involved.

## Compatibility and security

- Migration 0038 adds a legacy-default group membership mode and a separate exact scoped assignment relation. No historical row is converted to scoped mode and no grant is created by migration. Legacy group bindings/memberships retain their previous evaluation.
- Explicit scoped-mode activation requires an active non-template group, its exact row version, and no legacy memberships. The two composite foreign keys fence mixed legacy/scoped edges, including concurrent conversion. Scoped mode cannot be reversed. A scoped group cannot be marked reusable.
- The exact assignment is group + tenant membership + resource scope, under the existing IdentityScope/Tenant/Application keys. It pins the scope's security model. The human grant reader intersects current active assignment and group policy: an unscoped group binding becomes scoped only to the assigned resource, and a scoped binding must match that exact resource. No descendant inheritance, tenant-wide authority or mismatched model is inferred from a scoped membership. Legacy membership behavior and machine-policy assignments are unchanged.
- The native transactional security mutation trigger records the exact assignment coordinates. Removal is scoped and does not affect other resources.
- Initial API uses the existing group/membership capabilities and conservative existing full-group delegation guard; scoped mode activation is identity-scope administration only. No new manifest or privilege is automatically registered. Tenant administrators with narrower rights may be refused by this conservative guard.
- Existing native group-definition and managed-binding mutation guards also require identity-scope authority for scoped shared groups. Concurrent definition changes versus assignment and live endpoint behavior still require qualification before production use.
- The TypeScript SDK exposes accessControl.scopedGroups; its build and transport tests must pass before consumer installation. The generic group UI has not yet been adapted to advertise scoped-only mode. Do not switch operational groups or enable the new mode in the existing deployment before the native and API gates. VERIDYRA integration and explicit migration of selected historical rights are separate steps; retain A/B as currently qualified.

## Native test

Use the isolated generated database test from the repository root; it reads the existing private config.json, connects to the local maintenance database, migrates only a newly generated scratch database, and drops only that scratch database in finally. The operational Identity database is not opened by this test.

```powershell
dotnet build IdentityAccess.sln
dotnet test tests/IdentityAccess.Tests/IdentityAccess.Tests.csproj --filter FullyQualifiedName~ScopedGroupMembershipContractTests
dotnet test tests/IdentityAccess.Tests/IdentityAccess.Tests.csproj -p:ScopedGroupMembershipNativeQualification=true --filter FullyQualifiedName~ScopedGroupMembershipNativeTests
```

Expected: SCOPED GROUP MEMBERSHIP NATIVE QUALIFICATION - GREEN. The candidate has not been compiled or executed against local PostgreSQL at publication. Scope mode, projection, and native route/store APIs are the first gate; SDK/VERIDYRA UI, live authorization, historical grant migration and operational upgrade remain unqualified.

## SDK qualification

From the repository root:

```powershell
npm.cmd --prefix clients/typescript test
npm.cmd --prefix packages/contracts run typecheck
npm.cmd --prefix packages/auth run typecheck
```

The new SDK uses the existing protected transport and explicit scope paths. POST accepts HTTP 204 only; denial, conflict and missing endpoint are not treated as success or retried. All readback is separate. Existing packages continue using their legacy methods unless they explicitly adopt scopedGroups.

## Controlled operational upgrade (0037 to 0038)

Stop the local Identity API, VERIDYRA and any other clients of the Identity database. From the existing Identity repository root, with its private regular config.json and PostgreSQL tools on PATH:

```powershell
dotnet run --project scripts/postgresql/LocalIdentitySchemaUpgrade -- inspect
```

Review the physical database identity, exact canonical history, listeners stopped, zero other clients, and the approval hash. Apply only the reviewed hash:

```powershell
$Approval = Read-Host "Reviewed approvalSha256"
dotnet run --project scripts/postgresql/LocalIdentitySchemaUpgrade -- apply $Approval
```

The existing upgrade tool is now pinned to migrations 0001–0038 and accepts only complete 0037 or 0038 ledgers. It uses the existing JSON routing and canonical migrator, a private full backup and a readable archive listing, repeatable-read inspection, and fingerprints of retained legacy access, directory, policy, service assignment and audit records. The post-upgrade gate requires unchanged prior receipts, unchanged protected rows and no new scoped group or scoped membership. No group is converted and no assignment is created by this upgrade. Archive listing is not a restore qualification; no automatic restore or retry is performed. Keep the private backup and do not start an old 0037 binary on the upgraded database.

Expected: `IDENTITY 0038 OPERATIONAL UPGRADE - GREEN`. Restart the current Identity API using its existing private configuration only after that gate. This source update is not a claim that the local operational migration has run.

### Recovery after post-migration independent readback refusal

The canonical migration connection factory creates a pooled data source. A successful migration may leave the tool's own idle connection visible until its DI provider is disposed; this can cause the zero-other-client post-check to refuse even after commit. The maintenance tool now disposes that provider before the independent readback, without ignoring any other client or weakening the retained-data checks. The particular cause of a prior refusal is not established by source inspection alone.

Keep the applications stopped and the private backup retained. Do not rerun apply or restore solely because of a post-commit refusal. Use the original 0037 approval SHA-256 from the preflight (not a newly generated 0038 approval):

```powershell
dotnet run --project scripts/postgresql/LocalIdentitySchemaUpgrade -- verify $Approval
```

This read-only command requires a canonical 0038 ledger, reconstructs the exact original 0037 approval using the first 37 receipts, current physical/routing coordinates and retained access/mandate fingerprints, and checks zero other clients, stopped listeners and zero scoped groups/assignments. It performs no migration, grants, restores or metadata repair. Expected: IDENTITY 0038 POST-UPGRADE VERIFICATION - GREEN. If any check differs, retain the backup and investigate. Local compilation and readback of the recovery command are still required.
