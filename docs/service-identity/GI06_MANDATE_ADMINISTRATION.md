# Tenant service mandate administration

Run `./scripts/service-identity/qualify-effective-mandates.ps1` in the existing checkout. Require the governance review counts, the SQL governance verdict and successful completion of the shared runner.

## Isolated host contract

Prepare each ServiceMandatePlan from a reviewed change, the trusted policy, the complete host binding inventory and the selected resource IDs. A parent change covers the operation's full prepared inventory. Membership and service exceptions cover all prepared operations for the selected resources. No automatic enrollment of new resources. Rebuild plans when the inventory changes. The host is responsible for completeness. No default route registration, live profile or migration is changed.

MapMandateReviews adds two POST handlers under the existing human service administration base path. Both require HTTPS and the existing human credential transport. They use the registered service-operation-mandate capability and the trusted database route. The machine bearer cannot approve a plan.

- `/mandate-plans/{planId}/preview` takes an empty body and requires read access. The database transaction is read-only. The impact counts describe candidate paths gained and lost across operation/resource pairs. A direct template awaiting import or a missing RBAC assignment can still prevent admission.
- `/mandate-plans/{planId}/approve` requires write access and only the expectedDigest from review. The digest includes the change, complete ordered snapshots and projected impacts. Approval rechecks the state, appends one event per distinct stream, reads back all projections and verifies each human mutation ledger entry before commit. Refresh after a 409. Never retry an uncertain write blindly.

Supported streams include membership enrollment, removal and re-enrollment, service exclusion and clearing, operation-level exclude, direct and inherit, and parent issue, renewal and revocation. Parent windows are prepared in UTC at PostgreSQL precision. Renewal must remain within the existing 60-second start constraint. A revoked direct head still blocks inheritance. No direct history is erased.

## Qualification boundaries

The .NET cases exercise the human guard and shared resolver with fixtures. The database probe uses the store SQL with synthetic audit context to check read-only enforcement, attribution, rollback and concurrent writers. Live HTTPS plus Npgsql remains a separate qualification. The approval transaction uses short, nonwaiting table locks across the directory and registries. Keep this isolated until narrower contention controls have been qualified. Inactive or missing targets refuse the review. A projected selection never grants execution authority.
