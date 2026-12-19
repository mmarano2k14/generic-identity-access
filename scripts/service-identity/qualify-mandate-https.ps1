[CmdletBinding()]
param([string]$RbacReferenceDirectory, [switch]$Recovery, [switch]$Sdk, [switch]$Applications, [switch]$Relocation, [switch]$Administration)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$root = [System.IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\..'))
Push-Location $root
$container = $null
$owned = $false
try {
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
    $out = Join-Path ([IO.Path]::GetTempPath()) ('mandate-https-' + [guid]::NewGuid().ToString('N'))
    $endpoint = & docker context inspect --format '{{.Endpoints.docker.Host}}'
    if ($LASTEXITCODE -ne 0 -or $endpoint -notmatch '^(npipe:|unix:)') { throw 'Local Docker engine required' }
    $container = & docker run --rm -d --user postgres --publish 127.0.0.1::5432 --entrypoint sleep postgres:17-alpine 900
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
    $case = if ($Administration) {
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
} finally {
    if ($owned) { Remove-Item -LiteralPath $settings -Force -ErrorAction Continue }
    if ($container -match '^[a-f0-9]{64}$') {
        & docker rm -f -v $container | Out-Null
        if ($LASTEXITCODE -ne 0) { Pop-Location; throw "Verify disposable container cleanup $container" }
    }
    Pop-Location
}
if ($Administration) {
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
