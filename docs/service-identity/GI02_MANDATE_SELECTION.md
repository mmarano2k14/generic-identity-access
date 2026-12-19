# GI-02 — Selection before service authorization

GI-01 operator report, 19 December 2026, revision dc1a2a04. 98 .NET cases passed without native database access. Run the same suite and the seven selection cases from the root with PowerShell.

```powershell
& .\scripts\service-identity\qualify-gi01.ps1 -IncludeTenantSelection
```

This pack adds a pure application contract. No endpoint, live policy, deployment configuration or persistence change. Do not accept any field of ServiceMandateSelectionInput from clients. A selected path is never an admission.

| First applicable condition | Path |
|---|---|
| Snapshot unavailable or changed, unknown mode, unverified concrete target | None |
| Applicable service exclusion or operation exclusion, conflicting selection | None |
| Legacy exact or mandatory direct | Exact only with a current direct head |
| Inherit without current explicit membership | None |
| Inherit with an unresolved direct selection or retained direct history | None |
| Inherit with explicit membership, no blocking direct history and a current parent | Tenant |
| Anything else | None |

Missing configuration on a known legacy boundary preserves V1. A failed lookup is never missing configuration. Legacy requests outside migrated boundaries retain their existing behavior. The selector only concerns resource-bound operations. A tenant path must still bind one active resource, verify its external ID and version, and pass the full service policy, RBAC and audit checks.

GI-03 must store explicit, versioned participation, operation overrides and service exclusions. Scope every record to Identity scope, application, service placement and tenant. Keep explicit parent operation, model and manifest pins. Bind resource membership to the exact resource and its lifecycle. A new, transferred or reactivated business requires fresh enrollment. Retain revoked and expired direct history until an explicit audited readmission supersedes it. A parent cannot displace an existing direct selection by itself.

GI-04 must assemble one coherent server snapshot with those coordinates, resolve applicable history and validate concrete resources. GI-05 must recheck the selected revisions and exclusions before releasing an admission. Neither migration nor active Identity configuration is part of this pack.
