# SI-02 final gate — staged migration promotion and compatibility

**Date:** 2026-12-10  
**Status:** SI-02 FINAL ALL GREEN reported by operator; staged migration qualification accepted on the isolated path. Operational rollout remains open.
**Scope:** source-level promotion and isolated qualification, not a production rollout.

## Migration ownership

The original Identity Access migration history remains 0001 through 0028. The already qualified service_principals.candidate.sql is preserved as historical review evidence; its exact contents are copied into:

```text
src/IdentityAccess.Infrastructure.PostgreSql/StagedMigrations/0029_service_principals.sql
```

The ordinary embedded migration resource namespace and scripts continue discovering only Migrations/*.sql. The staged 0029 has a distinct embedded resource name and is not returned by LoadMigrations(). Its checksum uses the existing MigrationChecksum implementation. A test asserts normalized SQL equality with the reviewed candidate, exact version/name, and append-only placement after the unchanged baseline. No historical migration is edited.

## Explicit qualification path

The internal PostgreSqlSchemaMigrator.MigrateWithStagedServiceIdentityAsync entry point explicitly adds staged 0029 to the existing migration set and uses the same lock, transaction, name/checksum verification and metadata ledger. Duplicate migration versions fail closed. The public IIdentitySchemaMigrator.MigrateAsync contract continues using the original baseline set. The generic PowerShell apply/verify scripts are unchanged and will not discover the staged file. No new production DI or HTTP endpoint invokes the staging path.

The native qualification creates a fresh local scratch database, applies and verifies the original baseline, inserts a synthetic human directory record, then applies staged 0029 through the real migrator. It verifies:

- baseline version range 1–28 and absence of service_principals before promotion;
- unchanged existing migration names, checksums and application timestamps;
- exactly one additional version 29 with matching name and canonical checksum;
- repeat staged migration is idempotent, including application timestamps;
- unchanged original human directory record and row version;
- ordinary baseline migration set refuses the promoted database with MigrationIntegrityViolation and leaves metadata unchanged;
- no service registrations are synthesized by migration;
- all previous native directory, lifecycle, concurrency, retention, rollback and governed administration audit/revocation checks still run after promotion.

The older-version compatibility test uses the current migrator with the unchanged baseline migration set. It is not a separately executed historical binary. Real authentication, external RBAC and production multi-database topology are still separate qualification gates.

## Operator rollout boundary

Do not apply the staged migration to the operational identity database. An older migrator rejects a database containing version 29; this is intentional fail-closed behavior, not backward-compatible mixed-version deployment. A future coordinated rollout must explicitly choose and back up each destination, qualify restore, stop incompatible migration/deployment processes, advance every required Identity server and migration tool coherently, and validate service directory composition before traffic is enabled. Do not delete migration metadata or weaken integrity checks as rollback. A database backup/restore strategy must account for writes after cutover.

No shared database is modified by publishing this source. The staging method is internal and the service administration components remain outside production composition. This gate qualifies the additive schema transition only. Production migration discovery/activation and coordinated deployment remain deliberately deferred.

## Local qualification

From the isolated service identity worktree:

```powershell
.\scripts\service-identity\qualify-persistence.ps1
```

The existing script asks for local PostgreSQL credentials and creates a new random identity_service_qual_* database. The complete native scenario and ordinary regression suite must pass before the final label SI-02 FINAL - ALL GREEN is printed. The scratch database and native TRX are retained for inspection. Neither the new build nor database execution is claimed at publication. The operator-reported SI-02c2b result closes the previous native gate; detailed TRX/counts were not independently supplied.

## SI-02 final acceptance

The operator reported `SI-02 FINAL - ALL GREEN` after the guarded native migration and regression runner. Accept the isolated migration, directory and governed administration gates on this operator evidence. Final TRX/counts were not separately supplied. The staged migration remains outside ordinary discovery and is not applied to shared operational databases by this change. Proceed with [SI-03a non-interactive authentication foundation](NON_INTERACTIVE_AUTHENTICATION.md); coordinated schema/host deployment remains separate.
