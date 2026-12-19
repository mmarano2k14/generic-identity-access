[CmdletBinding()]
param([string]$RbacReferenceDirectory)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$root = [System.IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\..'))
Push-Location $root
$container = $null
$owned = $false
try {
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
    & dotnet test $project -c Release --no-build @flags --filter 'FullyQualifiedName=IdentityAccess.Tests.PostgreSql.EffectiveMandateHttpsTests.Machine_checks_use_isolated_governed_targets' --results-directory $out --logger 'trx;LogFileName=mandates.trx' --logger 'console;verbosity=detailed'
    if ($LASTEXITCODE -ne 0) { throw 'Isolated HTTPS scenario failed' }
    [xml]$report = Get-Content -LiteralPath (Join-Path $out 'mandates.trx') -Raw -Encoding UTF8
    $rows = @($report.SelectNodes("//*[local-name()='UnitTestResult']"))
    if ($rows.Count -ne 1 -or $rows[0].outcome -ne 'Passed' -or $rows[0].testName -notlike '*Machine_checks_use_isolated_governed_targets*') {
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
Write-Host 'GI09A_MANDATE_HTTPS_GREEN TLS=LOOPBACK RBAC=EXTERNAL POSTGRES=DISPOSABLE ADMIN=FIXTURE'
