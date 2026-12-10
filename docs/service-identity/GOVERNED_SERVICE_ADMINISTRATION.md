# SI-02c — Governed service administration

**Date:** 2026-12-10  
**Status:** SI-02c1 ALL GREEN reported by operator. SI-02c2a route-bound directory operations source delivered; new build/tests/native administration qualification NOT_RUN.  
**Scope:** internal server-side admission and operation composition, not a live administration endpoint.

## Separation of responsibilities

ServicePrincipal registration belongs to one IdentityScope and one ApplicationKey. Its administrative lifecycle is managed by an authenticated human with the appropriate identity-scope authority. Tenant-local group permissions must not be used as an implicit substitute for identity-scope permission. A service principal is not a human SubjectReference and must not authenticate through this administrative guard.

The proposed exact capability coordinates are:

| Operation | Resource | Feature | Action |
| --- | --- | --- | --- |
| Read service registrations | identity-access | service-principal | read |
| Register or transition a service registration | identity-access | service-principal | write |

These are proposed concrete metadata, following the existing read/write convention. No security-model manifest, policy, grant, role or bootstrap administrator permission is created or changed by this increment. Capability declaration is not permission. A future host must explicitly register the approved manifest version and govern the relevant assignments through the existing administration process.

## Admission sequence

The internal ServicePrincipalAdministrationGuard receives trusted server-side dependencies and an exact ApplicationSecurityModelReference plus manifest SHA-256 pin. The model pin is not accepted from HTTP request data. A request must pass all of the following:

1. Resolve an authenticated current human context through the existing IAdministrationRequestContextResolver. Missing, expired and unavailable authentication are distinguished.
2. Match explicit identityScopeId and applicationKey against both the authenticated context and the pinned model. Reject tenant routes.
3. Resolve the registered database route and check its logical request coordinates. Read only the exact immutable manifest version through IApplicationSecurityCatalogStore; require matching reference, fingerprint, RBAC project and namespace.
4. Require the exact concrete capability declaration in that registered model.
5. Ask the existing IIdentityScopeAuthorizationService to evaluate current human scope-administration grants. Do not evaluate TRN patterns in the new component or fall back to tenant authority.
6. Check that the authenticated context has not expired while the checks were in progress. On an allowed decision, project the validated human actor through the existing AdministrationAuditActivityContext. The existing activity mechanism is best-effort when no Activity exists.

The output is the existing AdministrationAccessResult: Allowed, Denied, Unauthenticated or Unavailable. Exceptions from dependency operations fail closed with existing technical failure codes; cancellation propagates. The guard does not issue a durable permission or store a positive authorization decision. It never writes the directory or grants, issues a service credential, or trusts a caller-supplied identity.

## Important open gates

The guard is intentionally not registered in production DI and has no endpoint or directory mutation composition. Its catalog lookup uses one resolved route, while the existing scope-authorization service resolves its own route internally. Before composing the guard with mutations, a reviewed operation-bound routing contract must ensure that the RBAC projection, manifest lookup and directory mutation use compatible pinned placement. A successful guard result alone is not a durable proof across route reconfiguration, revocation, or later requests. The current callback performs an expiry check, not an atomic revocation fence across remote dependencies. Trusted human audit tags are projected but no native administration transaction or typed service-actor audit is yet qualified.

SI-02c2 must complete that composition and authorized registration/lifecycle operations with negative and native audit tests. The already native-qualified SQL candidate remains outside embedded migrations until explicit promotion and shared-schema compatibility review; do not apply it to the operational database. The existing migrator rejects unknown migration versions in older binaries. No service authentication, SDK or RBAC changes are enabled.

## Qualification

Nineteen new behavior cases use existing capturing authentication/RBAC doubles and dedicated catalog/routing doubles. They exercise exact read/write coordinates, actor projection, required route boundaries, authentication failure/expiry, exact manifest pin and declaration, route mismatch, and distinction between denial and technical unavailability. These tests are not real RBAC or service-administration PostgreSQL transactions.

```powershell
dotnet build IdentityAccess.sln -c Release --no-restore
dotnet test tests/IdentityAccess.Tests/IdentityAccess.Tests.csproj -c Release --no-build --no-restore --filter "FullyQualifiedName~ServicePrincipalAdministrationGuardTests"
dotnet test IdentityAccess.sln -c Release --no-build --no-restore
```

No changes to main, operational databases, historical migrations or existing SDK versions.

## SI-02c1 acceptance / SI-02c2a route-bound operations

Operator reported `SI-02c1 - ALL GREEN` after the focused and full solution verification. Final counts were not separately supplied. The admission source gate is accepted.

SI-02c2a adds IRouteBoundIdentityScopeAuthorizationService and implements it in the existing IdentityScopeAuthorizationService. The ordinary AuthorizeAsync entry point still resolves its own route and delegates to the same evaluator. The operation-bound entry point accepts only the trusted server-resolved placement snapshot, validates its logical scope/application/data-set coordinates and passes that exact instance to the existing grant reader. No new wildcard evaluation, grant projection semantics, policy-version semantics, or external RBAC adapter is introduced. The route-bound contract must never receive HTTP/request-provided physical routing information.

The internal ServicePrincipalAdministrationOperations composes Get, List, Register and Transition with the guard. Each invocation resolves authentication and admission anew. Catalog validation, grant projection and the actual directory call use the same immutable ResolvedDatabaseRoute instance. Registration generates a new principal ID on the server and derives identity scope/application from that route; the directory creates Pending metadata. The guard does not expose a reusable admitted route or a cached positive authorization receipt. Exact read/write capabilities are checked separately. Mutations are refused when the audit Activity is missing; validated human actor/session tags are applied before storage. Cancellation and native concurrency/storage failures are not converted into successful or denied authorization results. An allowed Get with no record is distinct from refused access.

The eight new behavior cases exercise registration with actor projection and exact route object identity, per-invocation read/write authorization, deny/unavailable with no directory calls, missing audit context, concurrency failure propagation, actual existing RBAC evaluator composition with a capturing grant reader and adapter, and refusal of a mismatched logical route. The previous 19 admission cases now exercise the route-bound contract. No new endpoint, production DI registration or migration application is introduced. The test doubles do not establish real PostgreSQL actor propagation or external adapter integration.

**Remaining SI-02c2b:** qualify the composed administration path against an isolated real PostgreSQL directory, registered manifest and existing grants, including audit actor readback and rollback. Review native routing consistency/production composition and promote the additive migration only after the schema compatibility gate. The shared operational database and older binary remain untouched. Each operation pins placement for its duration; this does not atomically prevent route/credential/grant revocation after evaluation or provide a distributed transaction. Do not reuse a route snapshot as permission, or claim service authentication is implemented. SI-03 remains gated on this work.
