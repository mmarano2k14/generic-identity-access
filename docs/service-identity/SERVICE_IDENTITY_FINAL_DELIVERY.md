# Service Identity — final delivery accepted

**Date:** 2026-12-11  
**Branch:** development/service-identity  
**Acceptance:** SI-FINAL - ALL GREEN reported by the operator on 2026-12-11 after the TypeScript toolchain repair and strict optional-prop fix. Accepted source commit: `8833895805182a98c1663bc4513f0b4334887b1d`. Development and qualification of the frozen scope are closed. Final TRX files, package manifests and execution logs were not independently inspected by the author.

## Frozen delivery scope

The final delivery combines the qualified service identity foundation, prepared runtime, HTTPS transport, governed administration, existing TypeScript connector, Generic Identity SDK facade and reusable React administration page. There are no remaining service identity development milestones in this delivery. Future changes require a separately agreed scope.

The API remains opt-in, Development/Testing-only and prepared using the existing independently approved inventory, schema, route, manifest and external RBAC pins. No historical SQL or human OIDC protocol changes are introduced. The service HTTP routes are mapped only when preparation has succeeded. Existing controller endpoints retain their behavior.

## Machine transport

- POST /connect/service-token, HTTPS, application/x-www-form-urlencoded, exactly grant_type=client_credentials, client_id, client_assertion_type=urn:ietf:params:oauth:client-assertion-type:jwt-bearer and client_assertion. The existing signed-assertion verifier and durable token service remain authoritative. No refresh token, password grant, client secret, human session or scope request. No bearer in the URL. No browser/cookie or mixed-credential transport. Responses carry no-store and never disclose provider diagnostics.
- GET /api/v1/service-identity/session, HTTPS, one service Bearer header. Returns only current authenticated service identity, registration identifiers and timestamps. This is online identity validation, not an authorization or execution lease.
- The actual operation admission gate remains bound to trusted host-owned operation definitions and consumer-resolved business targets. This release deliberately does not expose a generic endpoint that accepts arbitrary capability or business-target claims.

A workload signs a fresh assertion in its own protected key store using the previously qualified assertion profile. The SDK transports that assertion; it does not generate or store a private key, log credentials, or automatically retry an uncertain issuance.

## Human administration

Base: /api/v1/identity-scopes/{identityScopeId}/applications/{applicationKey}/service-identity.

All routes require HTTPS and the existing human authentication and scope RBAC guards. Service tokens cannot enter this human administration surface. Request JSON is bounded and accepts only its declared properties. Responses are flat identifier-only projections, not persistence or authentication objects.

| Method | Relative path | Purpose |
|---|---|---|
| GET | /principals | Bounded retained principal list |
| GET | /principals/{principalId} | Exact principal |
| POST | /principals | Register pending principal: displayName |
| POST | /principals/{principalId}/transition | expectedStatus, nextStatus, expectedVersion |
| GET | /clients/{clientId} | Exact reserved client metadata |
| POST | /clients/{clientId}/register | Register reserved client; empty body |
| POST | /clients/{clientId}/transition | Explicit lifecycle transition |
| GET | /clients/{clientId}/keys/{keyId} | Public key metadata |
| POST | /clients/{clientId}/keys | publicKeyDer (canonical base64 SPKI DER), notBefore, expiresAt (UTC) |
| POST | /clients/{clientId}/keys/{keyId}/transition | Explicit key lifecycle transition |
| GET | /principals/{principalId}/tenants/{targetTenantId}/assignments | Bounded exact target assignments |
| GET | /principals/{principalId}/tenants/{targetTenantId}/assignments/{assignmentId} | Exact assignment; query policyId, policyVersion, modelVersion, optional resourceScopeId |
| POST | /principals/{principalId}/tenants/{targetTenantId}/assignments | Pending assignment with explicit policyId, policyVersion, modelVersion and optional resourceScopeId |
| POST | /principals/{principalId}/tenants/{targetTenantId}/assignments/{assignmentId}/transition | Exact policy coordinates plus expectedStatus, nextStatus, expectedVersion |
| GET | /clients/{clientId}/tokens | Bounded retained metadata |
| GET | /clients/{clientId}/tokens/{tokenId} | Exact retained token metadata |
| POST | /clients/{clientId}/tokens/{tokenId}/revoke | Terminal governed revocation; empty body |

The initial administration profile remains identity-scope-wide within one application, using the existing five service administration feature read/write capabilities in the pinned consumer manifest. Client reservations remain deployment-owned. Client/key lookup uses known IDs; no client inventory publication or arbitrary reservation management is exposed.

## SDK and reusable administration page

The existing @identity-access/client exposes serviceIdentity. @generic-identity/auth adds createServiceIdentityClient, bindServiceIdentityAdministration and an additive serviceIdentity property on actual createIdentityClient results. The credential-bearing issuance result is exported only through the client/auth surface, not the passive Generic Identity contracts package. Safe service record types are available through @generic-identity/contracts.

Example for a trusted server-side workload:

```typescript
const client = createServiceIdentityClient({ baseUrl: "https://identity.example.test/" });
const token = await client.issue(reservedClientId, await signFreshAssertion());
const session = await client.validate(token.accessToken);
```

The reusable @generic-identity/react ServiceIdentityAdministrationPage takes authenticated host action callbacks and optional read/write UX affordances. Use bindServiceIdentityAdministration in a trusted host to implement those actions. In Next.js, keep the credential on the server and pass authenticated server actions; never serialize the bound credential, signed assertion or service bearer into browser props. Mount the page within the existing IdentityProvider, keyed by the current scope/application so old selection state cannot cross contexts. The page supports principal listing/registration/lifecycle, reserved-client lookup/registration/lifecycle, public-key lookup/registration/lifecycle, assignment listing/registration/lifecycle and retained token listing/revocation. The host chooses its route and permissions. The standalone reusable page is exported, not automatically added to a specific consumer navigation.

## One final qualification

Run scripts/service-identity/qualify-persistence.ps1 with the previously qualified RBAC reference directory. The single final marker is SI-FINAL - ALL GREEN. It requires the existing real external RBAC suite, complete staged PostgreSQL scenario including HTTPS-scheme TestServer exchange, online validation and governed revocation, all prior focused tests, 11 HTTP contract tests, ordinary regression, legacy TypeScript build/tests, shared package typechecks and five local package artifact checks.

The qualification does not perform npm publication, version promotion, operational database migration or a merge to main. Candidate tarballs retain the existing package versions and are written under this run's isolated results directory, not the established release directory. The existing production-environment startup refusal remains. TestServer exercises the HTTPS request scheme, not a network TLS handshake; the native human context is a clearly identified test fixture, not a live human OIDC session. Consumer-specific operation binding and deployment are outside this frozen Generic Identity delivery scope.

## Acceptance record

The operator reported `SI-FINAL - ALL GREEN` after fixes `3d2aba2` (repair incomplete local TypeScript installations) and `8833895` (omit absent optional ResourceScope props without removing existing features). An earlier qualification log recorded 1,324 passing ordinary .NET tests, zero failures and zero skips. The final marker confirms operator-reported completion of the combined qualification runner, not independent inspection of its artifacts. Acceptance is limited to the tested development scope. Main, production deployment and published package versions remain unchanged. Consumer integration is separate work, not another milestone of this completed delivery.


## Consolidation into the existing local database

At the operator's request following SI-FINAL acceptance, migrations 0029–0035 have been promoted unchanged from the staged directory to the ordinary `Migrations` directory. The application migrator and the existing PostgreSQL scripts now consume the same canonical 0001–0035 catalog. Historical prefixes are retained exclusively to reproduce upgrade paths in the isolated native fixture; they are not alternative deployable schemas.

This changes neither the migration filenames nor their SQL bodies or normalized checksums. No new migration, schema fork, human credential reset, data import from the qualification database, or automatic grant is introduced.

The existing `generic_identity_access_default` database must be upgraded in place after validating the promoted build. Stop the running local API/UI and any consumers writing to this database. From the normal repository worktree, after fast-forward integration of the validated branch, run:

```powershell
.\scripts\postgresql\upgrade-existing-local-default.ps1
```

The wrapper refuses any nonlocal or different database in the existing API connection environment variable `IDENTITY_ACCESS_POSTGRES_DEFAULT`. It checks the actual database/port and exact recorded migration history before applying anything. It creates a local custom-format backup outside Git, checks that its archive listing can be read, and invokes the same ordinary `apply-default-schema.ps1` and `verify-migration-integrity.ps1` scripts. Each pending SQL migration and its metadata are committed together. No database is created or reset, no scratch database is used, and no restore is automatically attempted. A failed migration stops the operation; the retained backup and recorded history permit supervised recovery or continuation.

The historical acceptance above remains operator-reported. Promotion and the operational upgrade have not been executed by the author. An actual service-enabled host still requires approved inventory/manifest pins and HTTPS transport; schema promotion alone does not enable the feature or change existing human permissions. Main is fast-forwarded only after validation.

## Consumer integration compatibility (after consolidation)

The trusted service route configuration accepts an optional paired `RbacProject` / `RbacNamespace` override. When both are absent, the existing administration coordinates remain the default. When present, the pair is used consistently for catalog validation, the explicit eligible operations and route-bound human service administration. The pinned model and its required declarations must match; incomplete pairs and mismatches fail closed. Global human administration configuration is unchanged. This is not a grant, a generic remote operation-admission endpoint, or a worker context. No migration or package version change. Local compilation and regression remain to be executed for this compatibility correction.

The optional paired route fields `AdministrationModelVersion` / `AdministrationManifestSha256` pin a distinct registered model on the same application and identity scope. The business model retains its operation, policy and ResourceScope coordinates. The separate administration catalog is verified before publication against the same trusted route RBAC coordinates and all ten required service administration declarations. With neither field present, the original combined-model contract remains unchanged. This permits adoption without remapping existing business ResourceScopes. No policy assignment, human grant or database change is automatic.


## Current local installation and activation — 2026-12-11

**Authoritative checkout:** `D:\Dev\Personal\identity-access`, branch `main`. The earlier service-identity worktree is a retained development/backup history, not a second installation. The consolidated commit is `4ff4f5a`. Operator evidence: in-place database migration to 0035 with integrity validation passed; full clean local build GREEN (1,311 .NET tests, 81 SDK tests, four shared package typechecks and complete Next.js administration host build). The route-specific RBAC and separate administration model compatibility fixes were followed by the operator's successful integration readback. The consumer SDK rebuild and VERIDYRA integration build were reported GREEN. No npm registry publication or production deployment is claimed.

### Prerequisites

- .NET 10 SDK; PostgreSQL client tools (`psql`, `pg_dump`, `pg_restore`) for local migration/backup and readback; Node.js/npm for the SDK and consumer builds. The workstation used Node.js 26.5.0.
- Existing configured local Identity database `generic_identity_access_default` at `127.0.0.1:5432`, schema `identity_access`, canonical migrations 0001–0035. Do not create/reset another database or rerun administrator bootstrap merely to enable services.
- Preserve the existing full `IDENTITY_ACCESS_POSTGRES_DEFAULT` connection environment variable and existing routing, signing key, authentication clients, callbacks, OIDC issuer and human administrator authority. Configure connection credentials locally, never in source or shared logs.
- The selected real RBAC reference directory must contain `Multiplexed.Rbac.Core.dll` and `Multiplexed.Abstractions.dll`; trusted activation pins must match these exact built artifacts.
- A consumer-owned immutable administration manifest declaring the five service features with `read` and `write`; a registered operational model and explicitly eligible operations; an independently approved inventory history and model/RBAC pins. An initial empty inventory admits directory administration, not service-client authentication.
- A trusted local HTTPS development certificate, with the consumer's Node TLS trust enabled when needed. Never disable certificate verification.

### Build or refresh from the single main checkout

```powershell
cd D:\Dev\Personal\identity-access
git pull --ff-only origin main
dotnet test IdentityAccess.sln -c Release
# Local consumer SDK artifact set (0.26.0 client; 1.5.0 shared packages):
node scripts/shared-identity/build-local-consumer-packages.mjs
# For an explicit release-artifact check, without publishing:
node scripts/shared-identity/qualify-release-packages.mjs
```

Use the normal migration wrapper only for a confirmed older local schema that needs upgrading, during an approved maintenance interval with writers stopped. The operator's current schema 0035 is already verified; no additional migration is required.

```powershell
cd D:\Dev\Personal\identity-access
# Only if upgrading an older, verified existing database:
.\scripts\postgresql\upgrade-existing-local-default.ps1
```

### Preferred persistent JSON startup (2026-12-11 update)

For the existing installation use the [local JSON configuration guide](../LOCAL_JSON_CONFIGURATION.md). It preserves the same PostgreSQL destination, signing key, issuer, clients and callbacks, with optional HTTPS and all approved Service Identity pins. No application environment exports are needed in this mode. The following legacy commands are retained for compatibility; they are not prerequisites for JSON mode. Local execution of the new JSON mode remains pending.

### Legacy API startup

Keep the running API in place while preparing the consumer catalog and activation profile. When starting the ordinary local host, reuse the established command and database environment:

```powershell
cd D:\Dev\Personal\identity-access
$rbac = 'D:\Dev\Personal\multiplexed-rbac\implementations\dotnet\src\Multiplexed.Rbac.Core\bin\Release\net10.0'
.\scripts\authentication\run-dev-admin-api.ps1 -RbacReferenceDirectory $rbac
```

Existing API: `http://127.0.0.1:5080`; Swagger: `http://127.0.0.1:5080/swagger`. Existing clients remain `admin-web` → `admin-web`, `consumer-web` → `consumer-app`, `runtime-web` → `runtime-admin`. Preserve the original human OIDC issuer `http://127.0.0.1:5080` and configured runtime callback `http://127.0.0.1:3100/auth/callback` (and all other callbacks). The existing local HTTP transport remains for the existing human integrations.

### Opt-in Service Identity activation (one process, additive TLS listener)

The local launcher accepts `-ServiceIdentityConfigurationFile` as an optional trusted JSON profile. It maps that profile to process-only configuration and adds `https://localhost:7080` to the existing `http://127.0.0.1:5080` listener in the SAME API process. No second API, port replacement, human issuer change, database creation or automatic migration. An already-running HTTP-only process cannot acquire these startup settings without restarting. Prepare and register the catalog while the existing API runs; schedule an explicit controlled restart only when the operator approves it. Do not launch a second instance on 5080.

```powershell
# Preparation; does not restart the existing API.
dotnet dev-certs https --trust
dotnet dev-certs https --check --trust

# ONLY at an approved restart of the existing API:
cd D:\Dev\Personal\identity-access
$rbac = 'D:\Dev\Personal\multiplexed-rbac\implementations\dotnet\src\Multiplexed.Rbac.Core\bin\Release\net10.0'
$activationPath = '<absolute path to reviewed consumer activation JSON>'
if (-not (Test-Path -LiteralPath $activationPath -PathType Leaf)) { throw 'Missing approved activation profile' }
if ([string]::IsNullOrWhiteSpace($env:IDENTITY_ACCESS_POSTGRES_DEFAULT)) { throw 'Set the existing Identity connection first' }
.\scripts\authentication\run-dev-admin-api.ps1 -RbacReferenceDirectory $rbac -ServiceIdentityConfigurationFile $activationPath
```

The JSON profile is the `ServiceIdentity` section object itself, not an entire appsettings file. Preserve explicit string scalars, complete append-only `InventoryHistory`, the expected inventory pin/revision, external DLL pins, exact prepared route/model pins and operation definitions. A distinct administration catalog can be pinned separately from the operational model on the same logical route. Do not overwrite a previously approved inventory or regenerate pins automatically after a mismatch. Keep the reviewed profile outside Git. See [trusted host configuration](TRUSTED_SERVICE_IDENTITY_HOST_PREPARATION.md) for the configuration contract; the paired route RBAC and administration-model extensions are specified above.

After startup, verify the existing HTTP clients still work, TLS certificate validation succeeds, and authenticated service administration resolves the exact application/scope. The reusable React administration page receives only authenticated server actions, not credentials. Token exchange and validation use HTTPS; no `-k`, certificate validation bypass, human-session impersonation or service token in browser props.

To return to ordinary local operation after a failed service-enabled startup, use the original launcher command without the optional configuration profile. Preserve the existing connection, signing key and configuration; do not reset the database or delete inventory history.

**Current acceptance boundary:** On 2026-12-11 the consumer registered the ten service administration declarations, confirmed the operational model/policy/ResourceScope remained unchanged, prepared revision-one empty inventory and reported `dotnet dev-certs https --trust` succeeded. The running HTTP API was intentionally not stopped. Actual service-enabled startup, live TLS, human-authorized directory enrollment, reserved-client/key lifecycle, token exchange/revocation and consumer mandate/effect authorization remain unverified. The business worker must not start on authentication evidence alone. All workstation outcomes here are operator-reported, not independently executed in the authoring environment.


## Shared administration UX follow-up — 2026-12-11

The operator confirmed the VERIDYRA Service Identities page rendered after establishing the certificate-pinned HTTPS channel. At the operator's request, the shared React workspace now uses five contextual sections, a reusable right-side IdentityDrawer, explicit lifecycle confirmations and optional server-seeded initial principal page. No API/SDK transport contract, backend grant, signing material, schema or Service Identity inventory changes are part of this UI follow-up. The consumer refreshes its local shared SDK artifacts to receive the page and theme. Browser acceptance and actual enrollment are still separate pending gates.
