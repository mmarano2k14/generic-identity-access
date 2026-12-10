[CmdletBinding()]
param()

$ErrorActionPreference = "Stop"
Set-StrictMode -Version Latest

$root = (Resolve-Path (Join-Path $PSScriptRoot "..\..")).Path
$branch = git -C $root branch --show-current
if ($LASTEXITCODE -ne 0 -or $branch -ne "development/service-identity") {
    throw "SI-03c1 qualification requires development/service-identity."
}

$results = Join-Path $root ("artifacts\test-results\service-identity-assertion-" + [Guid]::NewGuid().ToString("N"))
$trx = Join-Path $results "service-identity-assertion.trx"

Push-Location $root
try {
    dotnet build IdentityAccess.sln -c Release --no-restore -p:ServiceIdentityNativeQualification=false
    if ($LASTEXITCODE -ne 0) { throw "SI-03c1 BUILD FAILED" }

    dotnet test tests/IdentityAccess.Tests/IdentityAccess.Tests.csproj -c Release --no-build --no-restore --filter "FullyQualifiedName~RsaServiceClientAssertionVerifierTests" --logger "console;verbosity=detailed" --logger "trx;LogFileName=service-identity-assertion.trx" --results-directory $results
    if ($LASTEXITCODE -ne 0) { throw "SI-03c1 ASSERTION TESTS FAILED" }

    if (-not (Test-Path -LiteralPath $trx)) { throw "SI-03c1 TRX result missing." }
    [xml]$report = Get-Content -LiteralPath $trx -Raw
    $executed = @($report.SelectNodes("//*[local-name()='UnitTestResult']"))
    if ($executed.Count -ne 35) { throw "Expected exactly 35 assertion cases, got $($executed.Count)." }
    foreach ($result in $executed) {
        if ($result.GetAttribute("outcome") -ne "Passed") {
            throw "SI-03c1 assertion case not passed."
        }
    }

    dotnet test IdentityAccess.sln -c Release --no-build --no-restore
    if ($LASTEXITCODE -ne 0) { throw "ORDINARY REGRESSION TESTS FAILED" }

    Write-Host "Assertion TRX: $trx"
    Write-Host "SI-03c1 - ALL GREEN" -ForegroundColor Green
}
finally {
    Pop-Location
}
