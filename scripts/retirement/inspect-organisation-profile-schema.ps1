[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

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
SELECT table_name, (xpath('/row/c/text()', query_to_xml(format('SELECT count(*) AS c FROM organisation_profile.%I', table_name), false, true, '')))[1]::text::bigint AS row_count
FROM information_schema.tables
WHERE table_schema = 'organisation_profile'
  AND table_type = 'BASE TABLE'
ORDER BY table_name;
"@

    & psql -h $hostName -p $port -U $user -d $database -v ON_ERROR_STOP=1 -P pager=off -c $sql
    if ($LASTEXITCODE -ne 0) { throw 'Could not inspect organisation_profile schema.' }
}
finally {
    if ($null -eq $previousPassword) {
        Remove-Item Env:PGPASSWORD -ErrorAction SilentlyContinue
    } else {
        $env:PGPASSWORD = $previousPassword
    }
}
