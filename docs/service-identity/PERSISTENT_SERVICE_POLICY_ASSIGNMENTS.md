# SI-04b — Persistent service policy assignments and current grant projection

**Date:** 2026-12-10  
**Status:** SI-04b ALL GREEN reported by operator. SI-04c1 authenticated operation gate delivered; new qualification pending.

## Staged migration 0033

The additive service_policy_assignments table binds one service principal to an exact tenant, application, managed-policy version, registered security-model version and optional resource scope. It reuses the existing principal, tenant, managed-policy version, registered-model and resource-scope tables through composite foreign keys. There is no human membership or second policy catalog.

An assignment is initially Pending at row version one. Valid transitions are Pending -> Active, Pending -> Revoked, and Active -> Revoked. Revocation is terminal. Coordinates are immutable, each successful transition increments the row version, and deletion/truncation are refused. A partial unique index permits only one pending or active assignment with the same exact coordinates. A new explicit assignment after revocation requires a new identifier.

Creation and activation lock and verify the exact active principal, tenant, managed policy, published policy version, registered model and active resource (if present), including resource/model agreement. An assignment can be revoked even if a parent is inactive. The existing security mutation ledger captures identifier-only assignment mutation events in the write transaction. The isolated store is not a governed administration API and does not establish actor authorization.

Migration 0033 is reachable only through the explicit staged qualification path. Ordinary migration discovery remains 0001–0028; historical migration SQL is unchanged. Previous migration sets reject a database upgraded to 0033.

## Current projection

PostgreSqlServiceAssignedCapabilityReader checks the exact route before opening a connection. One statement joins active assignments, active principals and tenants, current active managed-policy state, the exact published version, registered model and persisted statements. Resource grants require the exact active resource and matching model version. Returned coordinates are materialized from the observed database row and verified.

A null resource scope is tenant-level only; an exact resource scope does not inherit tenant-level assignments or assignments of another resource. No ancestor expansion, default policy-version switching, human groups or local wildcard evaluation occurs.

Assignment state is distinct from parent state. Temporary parent suspension or resource disablement suppresses current grants, but does not itself revoke the assignment. On parent reactivation, a still-active assignment may be projected again. Explicitly revoked assignments never resume. Existing service-token lifecycle rules independently invalidate tokens whose principal/client/key versions have changed. The projection is point-in-time, not an authorization lease or a business mandate.

The existing SI-04a evaluator consumes this projection using the existing TRN compiler and RBAC adapter. The native scenario uses the existing exact fixture adapter, not external binary conformance. The service-token context and operation gate are still not connected to this reader.

## Qualification

22 new focused ordinary cases cover the complete lifecycle matrix, registration and version guards, exact route and projection boundaries, cancellation before storage, and staged migration constraints. The scratch PostgreSQL scenario verifies 0033 upgrade/reentry and historical checksums, refusal by the previous migration set, pending-only projection, rejection of unpublished policies, duplicate assignment exclusion, concurrent activation, exact tenant/resource/model isolation, real persisted statements, current parent status, activation refusal under suspension, concurrent terminal revocation, explicit reassignment with a new identifier, retention guards and mutation-ledger counts.

The native runner checks the single complete scratch scenario, previous focused gates, exactly 22 new assignment cases and full ordinary regression. New execution is pending. No production database, real consumer, public endpoint, SDK, human authorization implementation or external RBAC engine is changed.

## Next gates

SI-04c: bind fresh service-token authentication to server-owned service-eligible operations, trusted resource coordinates and current grant projection; preserve typed denial and technical failure, service actor audit attribution and real external adapter qualification. Governed service assignment administration, operational migration and deployment, coordinated multi-database handover, resource ownership, consumer mandates and ongoing effect authorization remain explicit boundaries.

## SI-04c1 follow-up

See [Authenticated service authorization](AUTHENTICATED_SERVICE_AUTHORIZATION.md) for the isolated host operation gate, fresh bearer and grant confirmation. The preceding SI-04b qualification description records the prior gate. External RBAC binary qualification and typed service audit remain separate SI-04c2 obligations.
