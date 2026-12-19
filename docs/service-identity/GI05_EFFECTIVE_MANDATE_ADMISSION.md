# GI-05 — Effective mandate admission

Run `./scripts/service-identity/qualify-gi04.ps1` from the existing checkout. The shared runner checks the TRX for the 98 baseline cases, 7 selection cases and 17 effective admission cases before running the 23 disposable PostgreSQL resolver cases. The admission cases use the token service, gate and evaluator with fixture stores, route, clock and RBAC adapter. No public route or dependency registration is enabled.

## Server contract

Prepare ServiceMandatePolicy once for an authenticated service placement, tenant, concrete resource type and registered operation. Supply the complete trusted deployment template inventory, registry, scope store, clock, PostgreSqlServiceMandateResolver.ResolveAsync and a required audit detail writer. An exact template pending import blocks inheritance. Duplicate templates for the same resource fail preparation. Pin a parent ID explicitly to allow inheritance. Resolve the actual target independently of the caller.

AuthorizeEffectiveMandateAsync performs four governance reads on success, before RBAC, before audit, after audit and after final token validation. A direct decision also checks the exact registry template and lifecycle. Changes in observed revisions including removal and re-enrollment invalidate the attempt. A later request with the same bearer starts over. An allowed evaluation in the audit can be followed by a refusal. Only the returned successful result includes a point-in-time proof. Never reuse it at the next sensitive operation or serialize the internal result on V1.

## Remaining integration

The base event and required detail share an ID. The two calls are not atomic. Failure to record either prevents admission. The isolated host still needs durable restricted detail storage, reconciliation for partial audit writes and HTTPS composition before physical qualification. The last read cannot fence a later commit in a consumer database. No active migration, application deployment or SDK change.

Allow one extra integration pack for durable audit detail persistence and host wiring before physical tests. Revised estimate is 11 Identity packs and 2 separate consumer packs, with optional SDK or provisioning splits still possible.
