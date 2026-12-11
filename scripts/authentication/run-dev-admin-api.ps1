[CmdletBinding()]
param(
    [string]$RbacReferenceDirectory = $env:IDENTITY_ACCESS_RBAC_REFERENCE_DIRECTORY,
    [string]$RoutingFile = '..\..\config\routing.admin-local.example.json',
    [string]$SigningKeyPath = '..\..\secrets\oidc-dev-signing-key.pem',
    [string]$ServiceIdentityConfigurationFile
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

if ([string]::IsNullOrWhiteSpace($env:IDENTITY_ACCESS_POSTGRES_DEFAULT)) {
    throw 'IDENTITY_ACCESS_POSTGRES_DEFAULT must contain the local PostgreSQL connection string.'
}

if ([string]::IsNullOrWhiteSpace($RbacReferenceDirectory)) {
    throw 'Provide -RbacReferenceDirectory or set IDENTITY_ACCESS_RBAC_REFERENCE_DIRECTORY.'
}

if (-not (Test-Path -LiteralPath $RbacReferenceDirectory)) {
    throw 'The external RBAC reference directory does not exist.'
}

$root = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)

$apiProject = Join-Path `
    $root `
    'src\IdentityAccess.Api\IdentityAccess.Api.csproj'

$signingKeyAbsolute = [IO.Path]::GetFullPath(
    (
        Join-Path `
            (Join-Path $root 'src\IdentityAccess.Api') `
            $SigningKeyPath
    )
)

if (-not (Test-Path -LiteralPath $signingKeyAbsolute)) {
    & (Join-Path $PSScriptRoot 'create-dev-oidc-signing-key.ps1') `
        -OutputPath $signingKeyAbsolute
}

$values = [ordered]@{
    'IdentityAccess__Routing__Provider' = 'configuration'
    'IdentityAccess__Routing__FilePath' = $RoutingFile

    'IdentityAccess__PostgreSql__Enabled' = 'true'

    'IdentityAccess__Authentication__Enabled' = 'true'
    'IdentityAccess__Authentication__SessionLifetimeMinutes' = '60'
    'IdentityAccess__Authentication__LockoutAttempts' = '5'
    'IdentityAccess__Authentication__LockoutMinutes' = '15'

    # ------------------------------------------------------------
    # Generic Identity administration UI
    # ------------------------------------------------------------

    'IdentityAccess__Authentication__Clients__0__ClientId' = 'admin-web'
    'IdentityAccess__Authentication__Clients__0__ApplicationKey' = 'admin-web'
    'IdentityAccess__Authentication__Clients__0__AuthenticationContextKey' = 'admin-web-primary'

    'IdentityAccess__Authentication__Clients__0__RedirectUris__0' = `
        'http://127.0.0.1:3000/auth/callback'

    'IdentityAccess__Authentication__Clients__0__PostLogoutRedirectUris__0' = `
        'http://127.0.0.1:3000/'

    'IdentityAccess__Authentication__Clients__0__OidcEnabled' = 'true'
    'IdentityAccess__Authentication__Clients__0__AllowedOidcScopes__0' = 'openid'

    # ------------------------------------------------------------
    # Generic consumer / MAGELLAN
    # ------------------------------------------------------------

    'IdentityAccess__Authentication__Clients__1__ClientId' = 'consumer-web'
    'IdentityAccess__Authentication__Clients__1__ApplicationKey' = 'consumer-app'
    'IdentityAccess__Authentication__Clients__1__AuthenticationContextKey' = 'consumer-primary'

    'IdentityAccess__Authentication__Clients__1__RedirectUris__0' = `
        'http://localhost:3002/settings/access'

    'IdentityAccess__Authentication__Clients__1__PostLogoutRedirectUris__0' = `
        'http://localhost:3002/settings/access/login'

    'IdentityAccess__Authentication__Clients__1__OidcEnabled' = 'false'

    # ------------------------------------------------------------
    # Deterministic AI Runtime Admin Console
    # ------------------------------------------------------------

    'IdentityAccess__Authentication__Clients__2__ClientId' = 'runtime-web'
    'IdentityAccess__Authentication__Clients__2__ApplicationKey' = 'runtime-admin'
    'IdentityAccess__Authentication__Clients__2__AuthenticationContextKey' = 'runtime-primary'

    'IdentityAccess__Authentication__Clients__2__RedirectUris__0' = `
        'http://127.0.0.1:3100/auth/callback'

    'IdentityAccess__Authentication__Clients__2__PostLogoutRedirectUris__0' = `
        'http://127.0.0.1:3100/login'

    'IdentityAccess__Authentication__Clients__2__OidcEnabled' = 'false'

    # ------------------------------------------------------------
    # OIDC
    # ------------------------------------------------------------

    'IdentityAccess__Authentication__Oidc__Enabled' = 'true'
    'IdentityAccess__Authentication__Oidc__Issuer' = 'http://127.0.0.1:5080'
    'IdentityAccess__Authentication__Oidc__AccessTokenAudience' = 'identity-access-api'
    'IdentityAccess__Authentication__Oidc__AccessTokenLifetimeMinutes' = '20'

    'IdentityAccess__Authentication__Oidc__ActiveSigningKeyId' = `
        'admin-local-key'

    'IdentityAccess__Authentication__Oidc__SigningKeys__0__KeyId' = `
        'admin-local-key'

    'IdentityAccess__Authentication__Oidc__SigningKeys__0__PemPath' = `
        $SigningKeyPath

    # ------------------------------------------------------------
    # Authorization / external RBAC
    # ------------------------------------------------------------

    'IdentityAccess__Authorization__Enabled' = 'true'
    'IdentityAccess__Authorization__Provider' = 'multiplexed'
    'IdentityAccess__Authorization__RbacProject' = 'identity-access'
    'IdentityAccess__Authorization__RbacNamespace' = 'administration'

    'IdentityAccess__Authorization__ReferenceDirectory' = `
        [IO.Path]::GetFullPath($RbacReferenceDirectory)
}

# Optional trusted local deployment profile. Preserve the original human issuer,
# HTTP listener, routing and authentication registrations.
if (-not [string]::IsNullOrWhiteSpace($ServiceIdentityConfigurationFile)) {
    if (Get-ChildItem Env: | Where-Object { $_.Name -like 'IdentityAccess__ServiceIdentity__*' }) {
        throw 'Remove pre-existing ServiceIdentity environment overrides before loading the explicit profile.'
    }
    $profile = Get-Content -LiteralPath $ServiceIdentityConfigurationFile -Raw | ConvertFrom-Json
    if ($null -eq $profile -or $profile -isnot [pscustomobject] -or
        $profile.Enabled -cne 'true') {
        throw 'Expected an explicitly enabled ServiceIdentity deployment configuration object.'
    }

    function Add-ServiceConfigurationValue([string]$Key, $Value) {
        if ($null -eq $Value) {
            throw "Null service configuration field: $Key"
        }
        if ($Value -is [pscustomobject]) {
            foreach ($property in $Value.PSObject.Properties) {
                if ($property.Name -notmatch '^[A-Za-z][A-Za-z0-9]*
foreach ($entry in $values.GetEnumerator()) {
    $previous[$entry.Key] = `
        [Environment]::GetEnvironmentVariable(
            $entry.Key,
            'Process'
        )

    [Environment]::SetEnvironmentVariable(
        $entry.Key,
        $entry.Value,
        'Process'
    )
}

try {
    Write-Host 'Starting Generic Identity Access API for the local administration host...'
    Write-Host 'API:     http://127.0.0.1:5080'
    Write-Host 'Swagger: http://127.0.0.1:5080/swagger'
    Write-Host ''
    Write-Host 'Registered local clients:'
    Write-Host '  admin-web     -> admin-web'
    Write-Host '  consumer-web  -> consumer-app'
    Write-Host '  runtime-web   -> runtime-admin'
    Write-Host ''
    Write-Host 'Runtime callback:'
    Write-Host '  http://127.0.0.1:3100/auth/callback'
    Write-Host ''

    if (-not [string]::IsNullOrWhiteSpace($ServiceIdentityConfigurationFile)) {
        Write-Host 'Service Identity HTTPS: https://localhost:7080'
        & dotnet run --project $apiProject --launch-profile http -- --urls 'http://127.0.0.1:5080;https://localhost:7080'
    }
    else {
        & dotnet run --project $apiProject --launch-profile http
    }

    if ($LASTEXITCODE -ne 0) {
        throw 'Development administration API exited with a non-zero status.'
    }
}
finally {
    foreach ($entry in $previous.GetEnumerator()) {
        [Environment]::SetEnvironmentVariable(
            $entry.Key,
            $entry.Value,
            'Process'
        )
    }
}) {
                    throw 'Invalid service configuration field name.'
                }
                Add-ServiceConfigurationValue ($Key + '__' + $property.Name) $property.Value
            }
        }
        elseif ($Value -is [array]) {
            for ($index = 0; $index -lt $Value.Count; $index++) {
                Add-ServiceConfigurationValue ($Key + '__' + $index) $Value[$index]
            }
        }
        elseif ($Value -is [string]) {
            if ([string]::IsNullOrWhiteSpace($Value)) {
                throw "Empty service configuration field: $Key"
            }
            $values[$Key] = $Value
        }
        else {
            throw "Service configuration scalars must be explicit strings: $Key"
        }
    }

    Add-ServiceConfigurationValue 'IdentityAccess__ServiceIdentity' $profile
    & dotnet dev-certs https --check --trust
    if ($LASTEXITCODE -ne 0) {
        throw 'A trusted HTTPS development certificate is required. Run dotnet dev-certs https --trust.'
    }
}

$previous = @{}

foreach ($entry in $values.GetEnumerator()) {
    $previous[$entry.Key] = `
        [Environment]::GetEnvironmentVariable(
            $entry.Key,
            'Process'
        )

    [Environment]::SetEnvironmentVariable(
        $entry.Key,
        $entry.Value,
        'Process'
    )
}

try {
    Write-Host 'Starting Generic Identity Access API for the local administration host...'
    Write-Host 'API:     http://127.0.0.1:5080'
    Write-Host 'Swagger: http://127.0.0.1:5080/swagger'
    Write-Host ''
    Write-Host 'Registered local clients:'
    Write-Host '  admin-web     -> admin-web'
    Write-Host '  consumer-web  -> consumer-app'
    Write-Host '  runtime-web   -> runtime-admin'
    Write-Host ''
    Write-Host 'Runtime callback:'
    Write-Host '  http://127.0.0.1:3100/auth/callback'
    Write-Host ''

    & dotnet run `
        --project $apiProject `
        --launch-profile http

    if ($LASTEXITCODE -ne 0) {
        throw 'Development administration API exited with a non-zero status.'
    }
}
finally {
    foreach ($entry in $previous.GetEnumerator()) {
        [Environment]::SetEnvironmentVariable(
            $entry.Key,
            $entry.Value,
            'Process'
        )
    }
}