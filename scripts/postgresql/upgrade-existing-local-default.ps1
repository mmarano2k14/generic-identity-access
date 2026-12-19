[CmdletBinding()]
param([switch]$InspectOnly)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

# This is an operator-side safety wrapper, not another migration implementation.
# Both fresh installations and upgrades use apply-default-schema.ps1 and Migrations/*.sql.
foreach ($tool in @('psql', 'pg_dump', 'pg_restore')) {
    if (-not (Get-Command $tool -ErrorAction SilentlyContinue)) {
        throw "$tool was not found on PATH."
    }
}

$root = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
$database = 'generic_identity_access_default'
if ([string]::IsNullOrWhiteSpace($env:IDENTITY_ACCESS_POSTGRES_DEFAULT)) {
    throw 'Set the existing API connection environment variable IDENTITY_ACCESS_POSTGRES_DEFAULT first. No database has been changed.'
}

# Use only the non-secret routing coordinates from the API's existing local destination.
$connection = New-Object System.Data.Common.DbConnectionStringBuilder
$connection.GetType().GetProperty("ConnectionString").SetValue($connection, $env:IDENTITY_ACCESS_POSTGRES_DEFAULT, $null)
function Get-ConnectionValue([string[]]$Keys) {
    $values = @()
    foreach ($key in $Keys) {
        if ($connection.ContainsKey($key)) {
            $values += [string]$connection[$key]
        }
    }
    if ($values.Count -gt 1) {
        throw 'Ambiguous connection coordinates. Use one canonical host and database field.'
    }
    if ($values.Count -eq 1) { return $values[0] }
    return $null
}
$server = Get-ConnectionValue @('Host', 'Server', 'Data Source')
$configuredDatabase = Get-ConnectionValue @('Database', 'Initial Catalog')
$portValue = Get-ConnectionValue @('Port')
$port = 5432
if ($null -ne $portValue -and (-not [int]::TryParse($portValue, [ref]$port) -or $port -lt 1 -or $port -gt 65535)) {
    throw 'Invalid configured PostgreSQL port.'
}
if ($server -notin @('localhost', '127.0.0.1', '::1') -or $configuredDatabase -cne $database) {
    throw 'The configured API destination is not the expected existing local default database. No database has been changed.'
}

$migrations = @(Get-ChildItem -LiteralPath (Join-Path $root 'src\IdentityAccess.Infrastructure.PostgreSql\Migrations') -Filter '*.sql' -File | Sort-Object Name)
$targetVersion = 39
if ($migrations.Count -ne $targetVersion -or $migrations[-1].Name -cne '0039_reviewed_mandate_renewal.sql') {
    throw 'Expected the complete canonical migration catalog 0001-0039.'
}

function Get-Checksum([string]$Path) {
    $sql = [System.IO.File]::ReadAllText($Path).Replace("`r`n", "`n").Replace("`r", "`n")
    $bytes = [System.Text.UTF8Encoding]::new($false).GetBytes($sql)
    $sha = [System.Security.Cryptography.SHA256]::Create()
    try { return -join ($sha.ComputeHash($bytes) | ForEach-Object { $_.ToString('x2') }) }
    finally { $sha.Dispose() }
}
$catalog = @()
for ($i = 0; $i -lt $migrations.Count; $i++) {
    $file = $migrations[$i]
    if ($file.Name -notmatch '^(\d{4})_[a-z0-9_]+\.sql$' -or [int]$Matches[1] -ne ($i + 1)) {
        throw 'The canonical migration sequence is invalid.'
    }
    $catalog += "$($i + 1)|$($file.Name)|$(Get-Checksum $file.FullName)"
}

Write-Host "Existing local destination: $server`:$port / $database"
$prompt = if ($InspectOnly) { "Read-only schema inspection of $database." } else { "Migration and backup of existing local database $database only." }
$credential = Get-Credential -UserName 'postgres' -Message $prompt
if ($null -eq $credential) { throw 'Migration cancelled.' }

$names = @('PGHOST', 'PGHOSTADDR', 'PGPORT', 'PGPASSWORD', 'PGSERVICE', 'PGSERVICEFILE', 'PGOPTIONS',
    'IDENTITY_ACCESS_POSTGRES_DATABASE', 'IDENTITY_ACCESS_POSTGRES_USER')
$previous = @{}
foreach ($name in $names) { $previous[$name] = [Environment]::GetEnvironmentVariable($name, 'Process') }

function Read-PostgreSql([string]$Sql) {
    $result = & psql -X -w -v ON_ERROR_STOP=1 -h $server -p $port -U $credential.UserName -d $database -At -F '|' -c $Sql
    if ($LASTEXITCODE -ne 0) { throw 'Existing database preflight failed.' }
    return @($result)
}

try {
    foreach ($name in @('PGHOSTADDR', 'PGSERVICE', 'PGSERVICEFILE', 'PGOPTIONS')) {
        [Environment]::SetEnvironmentVariable($name, $null, 'Process')
    }
    $env:PGHOST = $server
    $env:PGPORT = [string]$port
    $env:PGPASSWORD = $credential.GetNetworkCredential().Password
    $env:IDENTITY_ACCESS_POSTGRES_DATABASE = $database
    $env:IDENTITY_ACCESS_POSTGRES_USER = $credential.UserName

    if ($InspectOnly) { $env:PGOPTIONS = '-c default_transaction_read_only=on' }
    $observed = @(Read-PostgreSql "SELECT current_database(), host(inet_server_addr()), inet_server_port();")
    if ($observed.Count -ne 1) { throw 'Could not verify the physical destination.' }
    $coordinates = $observed[0] -split '\|'
    if ($coordinates.Count -ne 3 -or $coordinates[0] -cne $database -or
        $coordinates[1] -notin @('127.0.0.1', '::1') -or $coordinates[2] -ne [string]$port) {
        throw 'The actual database connection does not match the expected local destination.'
    }

    # Refuse missing, unknown, gapped or changed history before invoking any migration.
    $before = @(Read-PostgreSql 'SELECT version, name, trim(checksum) FROM identity_access.schema_migrations ORDER BY version;')
    if ($before.Count -lt 28 -or $before.Count -gt $targetVersion) {
        throw 'Expected a previously initialized identity schema at version 0028 through 0039.'
    }
    for ($i = 0; $i -lt $before.Count; $i++) {
        if ($before[$i] -cne $catalog[$i]) {
            throw "Existing migration history differs at position $($i + 1). Nothing has been migrated."
        }
    }
    Write-Host "Verified existing migration history: $($before.Count) / $targetVersion."

    if ($InspectOnly) {
        foreach ($pending in ($migrations | Select-Object -Skip $before.Count)) {
            Write-Host "Pending: $($pending.Name)"
        }
        Write-Host 'IDENTITY SCHEMA INSPECTION GREEN - no migration applied.'
        return
    }

    if ($before.Count -lt $targetVersion) {
        # Store a full database backup outside the repository. It contains sensitive identity data.
        if ([string]::IsNullOrWhiteSpace($env:LOCALAPPDATA)) { throw 'LOCALAPPDATA is required for the private local backup.' }
        $backupDirectory = Join-Path $env:LOCALAPPDATA 'GenericIdentity\Backups'
        New-Item -ItemType Directory -Path $backupDirectory -Force | Out-Null
        $backup = Join-Path $backupDirectory ($database + '-' + (Get-Date -Format 'yyyyMMdd-HHmmss') + '-' + [Guid]::NewGuid().ToString('N') + '.dump')
        & pg_dump -w -h $server -p $port -U $credential.UserName -d $database -Fc -f $backup
        if ($LASTEXITCODE -ne 0 -or -not (Test-Path -LiteralPath $backup -PathType Leaf)) {
            throw 'Database backup failed. No migration has been applied.'
        }
        & pg_restore -l $backup | Out-Null
        if ($LASTEXITCODE -ne 0) { throw 'Database backup cannot be read. No migration has been applied.' }
        Write-Host "Verified backup: $backup"

        # The normal schema script verifies known checksums and applies each missing
        # migration in a transaction. No restore, reset, seed or database creation.
        & (Join-Path $PSScriptRoot 'apply-default-schema.ps1')
    }
    & (Join-Path $PSScriptRoot 'verify-migration-integrity.ps1')
    $after = @(Read-PostgreSql 'SELECT version, name, trim(checksum) FROM identity_access.schema_migrations ORDER BY version;')
    if ($after.Count -ne $catalog.Count) { throw 'Final canonical migration history is incomplete.' }
    for ($i = 0; $i -lt $catalog.Count; $i++) {
        if ($after[$i] -cne $catalog[$i]) { throw 'Final migration history does not match the canonical catalog.' }
    }
    Write-Host "Database $database is on the canonical schema 0039. Existing migration history verified." -ForegroundColor Green
}
finally {
    foreach ($name in $names) { [Environment]::SetEnvironmentVariable($name, $previous[$name], 'Process') }
}
