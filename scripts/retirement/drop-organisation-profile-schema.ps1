[CmdletBinding()]
param(
    [switch]$ConfirmRetirement
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

if (-not $ConfirmRetirement) {
    throw 'Refusing to drop organisation_profile. Re-run with -ConfirmRetirement after inspecting/backing up any required data.'
}

function Parse-ConnectionString([string]$ConnectionString) {
    $values = @{}
    if (-not [string]::IsNullOrWhiteSpace($ConnectionString)) {
        foreach ($segment in $ConnectionString -split ';') {
            if ([string]::IsNullOrWhiteSpace($segment)) { continue }
            $parts = $segment -split '=', 2
            if ($parts.Count -eq 2) {
                $values[$parts[0].Trim().ToLowerInvariant()] = $parts[1].Trim()
            }
        }
    }
    return $values
}

$values = Parse-ConnectionString $env:IDENTITY_ACCESS_POSTGRES_DEFAULT
$hostName = if ($values.ContainsKey('host')) { $values['host'] } else { '127.0.0.1' }
$port = if ($values.ContainsKey('port')) { $values['port'] } else { '5432' }
$database = if ($env:IDENTITY_ACCESS_POSTGRES_DATABASE) {
    $env:IDENTITY_ACCESS_POSTGRES_DATABASE
} elseif ($values.ContainsKey('database')) {
    $values['database']
} else {
    'generic_identity_access_default'
}
$user = if ($env:IDENTITY_ACCESS_POSTGRES_USER) {
    $env:IDENTITY_ACCESS_POSTGRES_USER
} elseif ($values.ContainsKey('username')) {
    $values['username']
} elseif ($values.ContainsKey('user id')) {
    $values['user id']
} else {
    'postgres'
}
$password = if ($values.ContainsKey('password')) { $values['password'] } elseif ($env:PGPASSWORD) { $env:PGPASSWORD } else { $null }

$previousPassword = $env:PGPASSWORD
try {
    if ($password) { $env:PGPASSWORD = $password }

    $sql = @"
BEGIN;
DROP SCHEMA IF EXISTS organisation_profile CASCADE;
COMMIT;
"@

    & psql -h $hostName -p $port -U $user -d $database -v ON_ERROR_STOP=1 -c $sql
    if ($LASTEXITCODE -ne 0) { throw 'OrganisationProfile schema retirement failed.' }

    $remaining = & psql -h $hostName -p $port -U $user -d $database -v ON_ERROR_STOP=1 -At -c "SELECT count(*) FROM information_schema.schemata WHERE schema_name = 'organisation_profile';"
    if ($LASTEXITCODE -ne 0) { throw 'Could not verify OrganisationProfile schema retirement.' }
    if (($remaining | Out-String).Trim() -ne '0') { throw 'organisation_profile schema still exists after retirement.' }

    Write-Host "PostgreSQL schema 'organisation_profile' retired. Shared database remains intact."
}
finally {
    if ($null -eq $previousPassword) {
        Remove-Item Env:PGPASSWORD -ErrorAction SilentlyContinue
    } else {
        $env:PGPASSWORD = $previousPassword
    }
}
