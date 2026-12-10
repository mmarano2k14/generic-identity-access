# SI-02a — Persistent service directory candidate

**Date:** 2026-12-10  
**Status:** source candidate published; new build, regression and native database qualification NOT_RUN.  
**Predecessor:** SI-01-HF1 local ALL GREEN reported by operator.

## Boundaries

This increment adds internal storage and lifecycle contracts to the existing Identity Directory data set. No new HTTP endpoint, production DI registration, authentication method, grant, credential, session or SDK release is introduced. The current human directory and RBAC are unchanged.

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

The candidate table uses the existing transactional security mutation ledger function from migration 0011. It records only safe keys (scope, application and principal ID) and reuses the current human administration correlation/actor context when available. This is not a proof of authorized service administration or typed non-human audit attribution. No changes to the audit ledger or its actor model are made in SI-02a. Typed service actor provenance and verified service authority remain future work.

## Qualification

The source/guard suite adds 21 cases: all 16 lifecycle pairs, invalid scope/application and activation-on-create, invalid version/retirement, listing bounds, and a non-embedded schema/ledger contract test. The guard tests use a connection factory that must not open a connection. They are not real SQL execution or proof of isolation under concurrency.

Run from the isolated worktree:

```powershell
dotnet build IdentityAccess.sln -c Release --no-restore
dotnet test tests/IdentityAccess.Tests/IdentityAccess.Tests.csproj -c Release --no-build --no-restore --filter "FullyQualifiedName~ServicePrincipal"
dotnet test IdentityAccess.sln -c Release --no-build --no-restore
```

Next, SI-02b must verify native PostgreSQL on an explicitly isolated database: registration uniqueness, cross-scope/app predicates, state transition constraints, stale concurrent update rejection, transactional audit co-commit and rollback, and retention. Review migration numbering against the complete current set before promoting the candidate into embedded migrations. SI-02c must implement the trusted authorized administrative lifecycle boundary, including application registration verification, audit attribution and negative authorization tests. Then SI-03 non-interactive authentication, SI-04 service RBAC, SI-05 SDK/admin and SI-06 real consumer integration remain separate gates.

No database migration was applied by this increment, and no existing SDK package version was changed.
