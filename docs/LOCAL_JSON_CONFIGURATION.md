# Persistent local JSON configuration

**2026-12-11 — current local installation.** The normal administration launcher prefers the existing private file %LOCALAPPDATA%\GenericIdentity\config.json when no legacy arguments are supplied. The API directly loads the explicitly selected JSON file before dependency registration. It does not translate the JSON into environment variables. Legacy explicit launcher arguments retain their prior behavior for other development consumers.

## Prerequisites

- Existing consolidated Identity database generic_identity_access_default, schema 0035. No migration, administrator reset or database creation is required.
- .NET 10 SDK, existing trusted OIDC signing key and compatible external Multiplexed RBAC assemblies.
- For Service Identity: the approved consumer profile (the already registered models, RBAC and inventory pins), and a trusted HTTPS development certificate.
- Keep the credential-bearing config.json outside Git under the current user's LocalApplicationData directory. It contains a plaintext PostgreSQL connection string for local development only. Do not copy it into a public repository, console output, issue, log, or shared artifact.

## Initialize once

From the Identity repository root in PowerShell:

```powershell
$rbac = 'D:\Dev\Personal\multiplexed-rbac\implementations\dotnet\src\Multiplexed.Rbac.Core\bin\Release\net10.0'
$serviceConfig = Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'GenericIdentity\VERIDYRA\service-identity.json'
.\scripts\authentication\initialize-local-admin-config.ps1 `
    -RbacReferenceDirectory $rbac `
    -PostgresUsername 'postgres' `
    -PostgresPassword '<local-postgres-password>' `
    -ServiceIdentityConfigurationFile $serviceConfig
```

Use the existing PostgreSQL role and password. Without the optional service profile, initialization selects the original HTTP-only mode. Initialization creates a new file, refuses to overwrite any existing one, and never writes to PostgreSQL or changes an inventory pin. The committed template is config/admin-local.config.example.json and contains placeholders only.

The routing example config/routing.admin-local.json.example preserves the destination, application/identity-scope routes, route versions and authentication contexts. Its configuration revision is 2 because the secret reference uses config:IdentityAccessDefault rather than env:IDENTITY_ACCESS_POSTGRES_DEFAULT. The config-only resolver snapshots the ConnectionStrings section and rejects absent and unsupported references without falling back to the environment. Organization Directory uses the same configured shared database connection. Existing legacy env-based profiles are unchanged.

The approved ServiceIdentity section is projected into the local file without altering the source profile or pins. Optional empty Placements/Operations arrays are omitted in the projection so that the existing strict configuration sequence parser receives zero entries. The active config.json is the authority at startup; any later inventory update must be explicitly reviewed and applied to its ServiceIdentity section. No automatic pin refresh or config overwrite is allowed.

## Normal startup

After stopping the existing process at an approved restart, run:

```powershell
cd D:\Dev\Personal\identity-access
.\scripts\authentication\run-dev-admin-api.ps1
```

Or provide -ConfigurationFile with the absolute local file path. Do not combine JSON mode with legacy override arguments. The file supplies the existing HTTP issuer, all three trusted clients and callbacks, and the external RBAC path. The existing signing key is required rather than silently replaced in JSON mode. Service Identity adds https://localhost:7080 on the same process; HTTP remains at http://127.0.0.1:5080. No application environment variable exports or password prompts are needed on subsequent startups.

For an intentional HTTP-only rollback, edit the private JSON to set Urls to http://127.0.0.1:5080 and replace the whole ServiceIdentity object with {"Enabled":"false"} after preserving the approved profile separately. Do not delete the inventory history or change database, signing key, clients or callbacks.

## Validation / journal

- Added the configuration-only PostgreSQL secret provider and tests for frozen snapshots, missing references, rejected env references and malformed non-scalar secrets.
- Added explicit host JSON loading, shared Organization Directory connection selection, immutable routing example, initialization and startup support.
- Remote source readback is complete; local .NET compilation, PowerShell syntax validation, live PostgreSQL, dual-listener and existing-client regressions remain to be executed. The new configuration mode does not close Service Identity enrollment or worker authorization acceptance.
- Validation commands: dotnet test IdentityAccess.sln -c Release, then start the launcher and check the existing HTTP endpoints, HTTPS certificate, human administration and authenticated Service Identity directory read.
