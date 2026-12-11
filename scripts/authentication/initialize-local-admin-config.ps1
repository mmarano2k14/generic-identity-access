[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)][string]$RbacReferenceDirectory,
    [string]$PostgresUsername = 'postgres',
    [Parameter(Mandatory = $true)][string]$PostgresPassword,
    [string]$ServiceIdentityConfigurationFile,
    [string]$ConfigurationFile = (Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'GenericIdentity\config.json')
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$root = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
$configurationPath = [IO.Path]::GetFullPath($ConfigurationFile)
$localRoot = [IO.Path]::GetFullPath((Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'GenericIdentity'))
if (-not $configurationPath.StartsWith($localRoot + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)) {
    throw 'Credential-bearing configuration must be stored under the per-user GenericIdentity local directory.'
}
if (Test-Path -LiteralPath $configurationPath) {
    throw 'Local configuration already exists. Review or edit it explicitly; it will not be overwritten.'
}
if ([string]::IsNullOrWhiteSpace($PostgresUsername) -or [string]::IsNullOrWhiteSpace($PostgresPassword)) {
    throw 'Explicit PostgreSQL credentials are required.'
}
$rbac = (Resolve-Path -LiteralPath $RbacReferenceDirectory).Path
foreach ($dll in @('Multiplexed.Rbac.Core.dll', 'Multiplexed.Abstractions.dll')) {
    if (-not (Test-Path -LiteralPath (Join-Path $rbac $dll) -PathType Leaf)) {
        throw 'The specified external RBAC reference directory is incomplete.'
    }
}
$template = Get-Content -LiteralPath (Join-Path $root 'config\admin-local.config.example.json') -Raw | ConvertFrom-Json
$connection = [System.Data.Common.DbConnectionStringBuilder]::new()
$connection['Host'] = '127.0.0.1'
$connection['Port'] = '5432'
$connection['Database'] = 'generic_identity_access_default'
$connection['Username'] = [string]$PostgresUsername
$connection['Password'] = [string]$PostgresPassword
$template.ConnectionStrings.IdentityAccessDefault = $connection.ConnectionString
$template.IdentityAccess.Authorization.ReferenceDirectory = $rbac
$template.IdentityAccess.Routing.FilePath = (Resolve-Path -LiteralPath (Join-Path $root 'config\routing.admin-local.json.example')).Path

if (-not [string]::IsNullOrWhiteSpace($ServiceIdentityConfigurationFile)) {
    $service = Get-Content -LiteralPath $ServiceIdentityConfigurationFile -Raw | ConvertFrom-Json
    if ($null -eq $service -or $service.Enabled -cne 'true') {
        throw 'An explicitly enabled, reviewed Service Identity profile is required.'
    }
    # Optional empty sequences mean no entries to the existing strict host parser.
    # Omit only these empty sequences in the local projection, not the source profile.
    foreach ($snapshot in $service.InventoryHistory) {
        if ($snapshot.PSObject.Properties['Placements'] -and @($snapshot.Placements).Count -eq 0) {
            $snapshot.PSObject.Properties.Remove('Placements')
        }
    }
    foreach ($route in $service.Routes) {
        if ($route.PSObject.Properties['Operations'] -and @($route.Operations).Count -eq 0) {
            $route.PSObject.Properties.Remove('Operations')
        }
    }
    $template.IdentityAccess.ServiceIdentity = $service
    $template.Urls = 'http://127.0.0.1:5080;https://localhost:7080'
}
$null = New-Item -ItemType Directory -Path (Split-Path -Parent $configurationPath) -Force
# CreateNew makes accidental replacement, including concurrent initialization, fail closed.
$json = $template | ConvertTo-Json -Depth 100
$bytes = [Text.UTF8Encoding]::new($false).GetBytes($json + [Environment]::NewLine)
$stream = [IO.File]::Open($configurationPath, [IO.FileMode]::CreateNew, [IO.FileAccess]::Write, [IO.FileShare]::None)
try { $stream.Write($bytes, 0, $bytes.Length) }
finally { $stream.Dispose() }
Write-Host ('LOCAL JSON CONFIGURATION CREATED: ' + $configurationPath) -ForegroundColor Green
Write-Host 'Credentials are stored in the local file only. No database or inventory mutations were performed.'
