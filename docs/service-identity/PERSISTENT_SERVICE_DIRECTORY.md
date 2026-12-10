# SI-02b — Persistent service directory and native qualification

**Date:** 2026-12-10  
**Status:** SI-02a, SI-02b and SI-02c2b ALL GREEN reported by operator. SQL staged as 0029 outside ordinary discovery; explicit final migration qualification pending.
**Predecessor:** SI-01-HF1 and SI-02a local ALL GREEN reported by operator.

## Boundaries

The internal storage and lifecycle contracts use the existing Identity Directory data set. No new HTTP endpoint, production DI registration, authentication method, grant, credential, session or SDK release is introduced. The current human directory and RBAC are unchanged.

The SQL review candidate is deliberately outside the embedded Migrations directory. The application must not use this store against the active operational database until isolated native qualification, authorized administration composition, and explicit migration promotion have passed. Do not manually install the candidate into the shared database. The existing migrator fails closed on unknown historical versions; do not share a new schema with an older running binary without an explicit compatibility plan.

## Model and persistence

A registration is uniquely identified by IdentityScopeId and ServicePrincipalId. It belongs to one immutable ApplicationKey, with an immutable display name for this increment. The store uses the supplied ResolvedDatabaseRoute and its registered application; it never resolves another destination or manufactures authority. Reads and updates include both scope and application predicates. Lists are scoped, ordered and bounded to 1–100 records. Creation requires Pending and version one; lifecycle changes use expected status and expected row version. A nonmatching update raises the existing IdentityConcurrencyException, including a missing record in the requested route. No hard-delete operation exists.

Allowed transitions:

| Current | Allowed next |
| --- | --- |
| Pending | Active, Retired |
| Active | Suspended, Retired |
| Suspended | Active, Retired |
| Retired | None |

Same-state requests are rejected. State changes are administrative metadata only: Active does not authenticate a service or authorize any action. The SQL candidate enforces identity/application/name immutability, valid status transitions and monotonic versions and rejects ordinary deletion/truncation. The eventual application service must check current administrative authority before invoking this internal store. No raw credentials exist in this model.

## Audit

The candidate table uses the existing transactional security mutation ledger function from migration 0011. It records only safe keys (scope, application and principal ID) and reuses the current human administration correlation/actor context when available. This is not a proof of authorized service administration or typed non-human audit attribution. No changes to the audit ledger or its actor model are made. Typed service actor provenance and verified service authority remain future work.

## SI-02a source qualification

The source/guard suite adds 21 cases: all 16 lifecycle pairs, invalid scope/application and activation-on-create, invalid version/retirement, listing bounds, and a non-embedded schema/ledger contract test. The guard tests use a connection factory that must not open a connection. They are not real SQL execution or proof of isolation under concurrency. The operator reported SI-02a ALL GREEN; final test counts were not separately supplied.

## SI-02b isolated native qualification

Run from the service-identity worktree:

```powershell
.\scripts\service-identity\qualify-persistence.ps1
```

A local PostgreSQL instance must be available on 127.0.0.1, port 5432 by default. A different local port can be selected with -Port. Enter the local database account at the credential prompt. It must be allowed to create a database and apply the baseline schema to its own new database. Credentials are not committed or written to the test report; the script supplies them to the child process through temporarily scoped environment variables and restores their previous values in finally.

The harness explicitly opts in at both compilation and execution. It uses the postgres maintenance database only to create a randomly named identity_service_qual_* database from template0. The generated name is not accepted from caller configuration. Every qualification connection checks the selected database. The existing embedded migrations are applied and then rerun to check checksum/idempotent reentry; the unembedded service directory candidate is applied only to that new database. No existing operational database is migrated, dropped or truncated.

The single native scenario exercises:

- actual PostgreSQL store persistence and bounded listing;
- repeated local service IDs across separate identity scopes and application-specific read/write isolation;
- native scoped uniqueness and rejection of invalid initial status, missing version increments and immutable-coordinate/name changes;
- two competing independent connections using the same expected row version, with exactly one successful activation and one concurrency failure;
- suspend, reactivate, retire, stale-version and terminal-state rejection;
- rejection of ordinary DELETE and TRUNCATE on the scratch table;
- exact transactional ledger keys, co-committed mutation counts (5 + 1 + 1 = 7) and rollback of a newly inserted principal and its audit record.

The report records the scratch database name and normalized candidate SHA-256. The wrapper requires a fresh TRX containing exactly one passed native scenario before restoring the ordinary build and rerunning the full solution tests. A missing or skipped native scenario is not success. The scratch database is intentionally retained for inspection; clean it up separately after evidence review. It contains only synthetic fixtures and the baseline schema. Test report files are under artifacts/test-results.

**Acceptance boundaries:** the new test is not part of ordinary builds and has not yet been executed. It verifies separate logical scopes and applications on one local scratch database using a qualification-specific connection factory; it does not independently prove production multi-database routing, service authentication, administrative RBAC or typed service-actor audit attribution. It uses a privileged local database account for DDL and controlled fixture checks, not the eventual least-privilege service role.

## Next acceptance gates

After real SI-02b evidence is supplied, review the complete current migration set and explicitly promote the SQL candidate using the next available migration number. Do not automatically apply it to the operational database. SI-02c must implement the trusted authorized administrative lifecycle boundary, including application registration verification, audit attribution and negative authorization tests. Then SI-03 non-interactive authentication, SI-04 service RBAC, SI-05 SDK/admin and SI-06 real consumer integration remain separate gates.

No shared database migration, production DI, human authentication, RBAC or SDK version was changed by SI-02b.

## SI-02b-HF1 — source layout correction

The operator's qualification reached the ordinary regression phase, which the runner executes only after verifying exactly one passed native scenario in the fresh TRX. The native scenario therefore passed in that run by the runner's control flow; the underlying TRX, database name and SQL checksum were not separately supplied. Ordinary regression summary: 683 passed, 2 failed, 0 skipped, total 685. Both failures concern the same existing architecture invariant: one declared type per C# file, with a matching filename. The native test previously nested QualificationConnectionFactory in ServicePrincipalNativePostgreSqlTests.cs.

HF1 extracts the factory as ServicePrincipalQualificationConnectionFactory.cs and retains the same conditional compilation, destination/prefix and actual database verification. Both architecture suites and native scenario assertions remain unchanged. No production code, database schema, existing migration, RBAC, SDK or main-branch change. Fix commits: 1dbe08fab7fa67aa0e12db11113e26cfe370b5ab and 30d0c19d3a32abe6591fd5290c2f7851a8f39208. Rebuild both configurations and rerun qualification; native proof at the corrected revision and full regression pass remain OPEN. A new full native run creates another fresh scratch database and does not alter the earlier scratch database or active database.

## SI-02b acceptance checkpoint

Operator reported `SI-02b - ALL GREEN` after the corrected HF1 qualification script. The script gates that result on a fresh passed native TRX and successful ordinary build/full regression rerun. Final counts, database name and candidate checksum were not separately supplied. Accept the operator-reported native directory scenario and ordinary regressions on the isolated qualification path. Do not claim live production routing, service RBAC, or authentication qualification. The SQL candidate is not promoted or applied to any shared database. [SI-02c1 admission and remaining gates](GOVERNED_SERVICE_ADMINISTRATION.md).

## SI-02c2b extended native qualification

The same opt-in native test and scratch database creation now also exercise governed directory administration with the actual PostgreSQL catalog, grant reader, directory repository and pooled audit propagation. The earlier persistence, concurrency, retention and rollback checks remain unchanged. The final wrapper label is SI-02c2b - ALL GREEN. See [governed administration](GOVERNED_SERVICE_ADMINISTRATION.md) for exact fixture limitations and assertions. Extended scenario/native compilation and full regression rerun are pending. No embedded migration promotion or production configuration change.

## Final staged migration gate

SI-02c2b ALL GREEN was reported by the operator. The SQL candidate remains immutable evidence, and its exact contents now exist as staged migration 0029 in a separate embedded resource namespace outside ordinary migration discovery. The qualification migrator explicitly applies version 29 after the baseline, verifies historical metadata, repeat application, old-version-set refusal and preservation of a human record, and reruns all directory and governed administration scenarios. The wrapper's final label is SI-02 FINAL - ALL GREEN. See [migration promotion and compatibility](MIGRATION_PROMOTION_AND_COMPATIBILITY.md). Production DI, ordinary migration discovery and operational databases remain unchanged.
