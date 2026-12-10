[CmdletBinding()]
param()

$ErrorActionPreference = "Stop"
Set-StrictMode -Version Latest

$root = (Resolve-Path (Join-Path $PSScriptRoot "..\..")).Path
$branch = git -C $root branch --show-current
if ($LASTEXITCODE -ne 0 -or $branch -ne "development/service-identity") {
    throw "SI-03d1 qualification requires development/service-identity."
}

$results = Join-Path $root ("artifacts\test-results\service-access-token-" + [Guid]::NewGuid().ToString("N"))
$trx = Join-Path $results "service-access-token.trx"
Push-Location $root
try {
    dotnet build IdentityAccess.sln -c Release --no-restore -p:ServiceIdentityNativeQualification=false
    if ($LASTEXITCODE -ne 0) { throw "SI-03d1 BUILD FAILED" }

    dotnet test tests/IdentityAccess.Tests/IdentityAccess.Tests.csproj -c Release --no-build --no-restore --filter "FullyQualifiedName~CryptographicServiceAccessTokenServiceTests|FullyQualifiedName~ServiceAccessTokenCandidateFactoryTests" --logger "console;verbosity=detailed" --logger "trx;LogFileName=service-access-token.trx" --results-directory $results
    if ($LASTEXITCODE -ne 0) { throw "SI-03d1 FOCUSED TESTS FAILED" }
    if (-not (Test-Path -LiteralPath $trx)) { throw "Service access-token TRX result missing." }

    [xml]$report = Get-Content -LiteralPath $trx -Raw
    $cases = @($report.SelectNodes("//*[local-name()='UnitTestResult']"))
    if ($cases.Count -ne 51) { throw "Expected exactly 51 focused cases, got $($cases.Count)." }
    foreach ($case in $cases) {
        if ($case.GetAttribute("outcome") -ne "Passed") { throw "SI-03d1 focused case not passed." }
    }

    dotnet test IdentityAccess.sln -c Release --no-build --no-restore
    if ($LASTEXITCODE -ne 0) { throw "ORDINARY REGRESSION TESTS FAILED" }

    Write-Host "Service access-token TRX: $trx"
    Write-Host "SI-03d1 - ALL GREEN" -ForegroundColor Green
}
finally {
    Pop-Location
}
