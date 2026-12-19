# Effective service evaluation audit and isolated HTTP adapter

Run `./scripts/service-identity/qualify-effective-mandates.ps1` from the existing checkout. The runner checks the full TRX including 17 gate and six HTTP handler cases. It runs the 23 resolver cases and the audit checks in separate disposable databases. No application database, service restart, external port or environment variable is needed.

## Evaluation evidence

The effective gate requires an IServiceMandateAuditWriter. PostgreSqlServiceAuthorizationAuditWriter now writes the base event and the mandate selection detail on the same connection and in one transaction. A missing capability, duplicate event, rejected detail or unconfirmed commit cannot return an admission. The V1 writer path executes only the original insert. Candidate 0041 is outside embedded migrations and has no grants. Keep both tables behind authorized audit access.

The detail records the selection reason. The base event records the authorization decision. A selected parent with denied RBAC is a denied evaluation. Historical revision checks refer to the evaluated versions even if a newer head exists. The database retains evaluation history, never an execution lease. Changes observed after the allowed audit can still block delivery.

## Explicit isolated host composition

Use one ServiceMandatePolicy per configured placement, tenant, operation and resource type with the complete runtime mandate inventory, durable registry and PostgreSqlServiceMandateResolver.ResolveAsync. Bind the same policy ID and object to the eligible server-resolved targets with ServiceMandateBinding. Only a dedicated test host should call EffectiveServiceMandateEndpoint.Map. No default host registration is installed.

The V2 POST accepts a policy ID and concrete resource ID in the path, an empty body and a single service bearer over HTTPS. Neither ID grants access. The gate derives actor and route from authentication. Verify the returned target, operation, model, manifest and source before use. No fallback to V1.

## Scope of qualification

The HTTP tests invoke the handler with DefaultHttpContext. They do not exercise TLS, live routing or a real network. SQL probes use synthetic token metadata and direct statements. They test the schema and rollback behavior separately from the .NET writer. GI-09 must verify the combined Npgsql, host, HTTPS and M2M path. Nothing is deployed.
