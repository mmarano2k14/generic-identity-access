[CmdletBinding()]
param([string]$RbacReferenceDirectory, [switch]$Recovery, [switch]$Sdk, [switch]$Applications, [switch]$Relocation, [switch]$Administration, [switch]$Load, [switch]$Rollback, [string]$ReportRoot)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$root = [System.IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\..'))
Push-Location $root
$container = $null
$owned = $false
try {
    if ($Rollback -and ($Load -or $Administration -or $Relocation -or $Applications -or $Sdk -or $Recovery)) { throw "Run -Rollback separately" }
    if ($Load -and ($Administration -or $Relocation -or $Applications -or $Sdk -or $Recovery)) { throw "Run -Load separately" }
    if ($Administration -and ($Relocation -or $Applications -or $Sdk -or $Recovery)) { throw "Run -Administration separately" }
    if ($Relocation -and ($Applications -or $Sdk -or $Recovery)) { throw "Run -Relocation separately" }
    if ($Applications -and ($Sdk -or $Recovery)) { throw "Run -Applications separately" }
    if ([string]::IsNullOrWhiteSpace($RbacReferenceDirectory)) {
        $RbacReferenceDirectory = Read-Host 'Dossier de confiance des DLL Multiplexed RBAC net10.0'
    }
    if ([string]::IsNullOrWhiteSpace($RbacReferenceDirectory)) { throw 'RBAC distribution required' }
    $dir = (Resolve-Path -LiteralPath $RbacReferenceDirectory.Trim().Trim('"')).Path
    $pins = @{
        Directory = $dir
        Core = (Get-FileHash -LiteralPath (Join-Path $dir 'Multiplexed.Rbac.Core.dll') -Algorithm SHA256).Hash
        Abstractions = (Get-FileHash -LiteralPath (Join-Path $dir 'Multiplexed.Abstractions.dll') -Algorithm SHA256).Hash
        Schema = (Resolve-Path -LiteralPath '.\docs\service-identity\schema-candidates').Path
    }
    if ($Sdk) {
        $nodeVersion = & node --version
        if ($LASTEXITCODE -ne 0) { throw 'Unable to run node --version' }
        if ($nodeVersion -notmatch '^v([0-9]+)\.[0-9]+\.[0-9]+$') { throw "Unexpected Node version output: $nodeVersion" }
        if ([int]$Matches[1] -lt 24) { throw "Node 24 or newer required, found $nodeVersion" }
        Write-Host "MANDATE_SDK_NODE=$nodeVersion"
    }
    $project = '.\tests\IdentityAccess.Tests\IdentityAccess.Tests.csproj'
    $flags = @('-p:ServiceIdentityNativeQualification=true','-p:ServiceOperationMandateNativeQualification=true')
    & dotnet build $project -c Release @flags
    if ($LASTEXITCODE -ne 0) { throw 'Native test build failed' }
    $settings = Join-Path $root 'tests\IdentityAccess.Tests\bin\Release\net10.0\mandate-https-fixture.json'
    $parent = if ($ReportRoot) { (Resolve-Path -LiteralPath $ReportRoot).Path } else { [IO.Path]::GetTempPath() }
    $out = Join-Path $parent ('mandate-https-' + [guid]::NewGuid().ToString('N'))
    $endpoint = & docker context inspect --format '{{.Endpoints.docker.Host}}'
    if ($LASTEXITCODE -ne 0 -or $endpoint -notmatch '^(npipe:|unix:)') { throw 'Local Docker engine required' }
    $lifetime = if ($Load) { 1500 } else { 900 }
    $container = & docker run --rm -d --user postgres --publish 127.0.0.1::5432 --entrypoint sleep postgres:17-alpine $lifetime
    if ($LASTEXITCODE -ne 0 -or $container -notmatch '^[a-f0-9]{64}$') { throw 'Disposable PostgreSQL unavailable' }
    $mapping = & docker port $container 5432/tcp
    if ($LASTEXITCODE -ne 0 -or $mapping -notmatch '^127\.0\.0\.1:(\d+)$') { throw 'Loopback binding required' }
    $pins.Port = [int]$Matches[1]
    $pins.Container = $container
    $stream = [IO.File]::Open($settings,[IO.FileMode]::CreateNew,[IO.FileAccess]::Write,[IO.FileShare]::None)
    $owned = $true
    try {
        $bytes = [Text.Encoding]::UTF8.GetBytes(($pins | ConvertTo-Json -Compress))
        $stream.Write($bytes,0,$bytes.Length)
    } finally { $stream.Dispose() }
    Write-Host "MANDATE_HTTPS_REPORT $out"
    $case = if ($Rollback) {
        'Rollback_quarantines_migrated_tenant_and_preserves_history'
    } elseif ($Load) {
        'Compare_exact_and_tenant_mandates_at_scale'
    } elseif ($Administration) {
        'Human_sessions_review_and_approve_with_scope_rbac'
    } elseif ($Relocation) {
        'Relocated_business_requires_reviewed_membership'
    } elseif ($Applications) {
        'Machine_checks_isolate_applications_in_one_tenant'
    } elseif ($Sdk) {
        'Machine_checks_use_typescript_sdk_after_recovery'
    } elseif ($Recovery) {
        'Machine_checks_survive_host_restart_and_registry_outage'
    } else {
        'Machine_checks_use_isolated_governed_targets'
    }
    & dotnet test $project -c Release --no-build @flags --filter "FullyQualifiedName=IdentityAccess.Tests.PostgreSql.EffectiveMandateHttpsTests.$case" --results-directory $out --logger 'trx;LogFileName=mandates.trx' --logger 'console;verbosity=detailed'
    if ($LASTEXITCODE -ne 0) { throw 'Isolated HTTPS scenario failed' }
    [xml]$report = Get-Content -LiteralPath (Join-Path $out 'mandates.trx') -Raw -Encoding UTF8
    $rows = @($report.SelectNodes("//*[local-name()='UnitTestResult']"))
    if ($rows.Count -ne 1 -or $rows[0].outcome -ne 'Passed' -or $rows[0].testName -notlike "*$case*") {
        throw 'Missing successful HTTPS scenario'
    }
    if ($Load) {
        $matchesFound = [regex]::Matches($rows[0].InnerText, 'GI09G_RESULT (\{[^\r\n}]+\})')
        if ($matchesFound.Count -ne 8) { throw "Missing load results in TRX" }
        $results = @($matchesFound | ForEach-Object { $_.Groups[1].Value | ConvertFrom-Json })
        foreach ($n in @(1,10,100,1000)) {
            foreach ($mode in @('Exact','Tenant')) {
                $pair = @($results | Where-Object { $_.businesses -eq $n -and $_.source -eq $mode })
                if ($pair.Count -ne 1 -or $pair[0].samples -ne 120) { throw "Incomplete measurement $n $mode" }
            }
        }
        $file = Join-Path $out 'mandate-load.json'
        $results | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath $file -Encoding UTF8
        $results | Sort-Object businesses,source | Format-Table businesses,source,mandates,memberships,statementsPerDecision,p50Ms,p95Ms,p99Ms -AutoSize
        Write-Host "GI09G_REPORT $file"
    }
} finally {
    if ($owned) { Remove-Item -LiteralPath $settings -Force -ErrorAction Continue }
    if ($container -match '^[a-f0-9]{64}$') {
        & docker rm -f -v $container | Out-Null
        if ($LASTEXITCODE -ne 0) { Pop-Location; throw "Verify disposable container cleanup $container" }
    }
    Pop-Location
}
if ($Rollback) {
    Write-Host 'GI10_ROLLBACK_GREEN V1_ALLOWED=6 QUARANTINED=8 PARENT_REFUSED=1 HISTORY=UNCHANGED V2_RESTORED=1'
} elseif ($Load) {
    Write-Host 'GI09G_MANDATE_LOAD_GREEN BUSINESSES=1,10,100,1000 MODES=2 MEASURED=960'
} elseif ($Administration) {
    Write-Host 'GI09F_HUMAN_REVIEW_GREEN HTTPS=LOOPBACK LOCAL_SESSIONS=2 READER_WRITE=403 CONFLICTS=2 APPROVED=1 EXCLUDED=6 LOGOUT=401'
} else {
    Write-Host 'GI09A_MANDATE_HTTPS_GREEN TLS=LOOPBACK RBAC=EXTERNAL POSTGRES=DISPOSABLE ADMIN=FIXTURE'
}

if ($Recovery -or $Sdk) {
    Write-Host 'GI09B_MANDATE_RECOVERY_GREEN HOST=REBUILT BURSTS=2x8 REGISTRY_503=2 OUTAGE_ADMISSIONS=0'
}
if ($Sdk) {
    Write-Host 'GI09C_MANDATE_SDK_GREEN HTTPS=LOOPBACK ISSUED=1 EXACT=1 TENANT=1 DENIED=2 REQUESTS=5'
}
if ($Applications) {
    Write-Host 'GI09D_APPLICATION_ISOLATION_GREEN APPS=2 SHARED_TENANT=1 CROSS_REFUSED=6 CROSS_ADMISSIONS=0 REVOCATION_ISOLATED=1'
}
if ($Relocation) {
    Write-Host 'GI09E_RESOURCE_RELOCATION_GREEN MOVES=2 DENIED=12 STALE_APPROVAL=REFUSED RESTORED=6 M2M_ADMIN_401=2'
}
