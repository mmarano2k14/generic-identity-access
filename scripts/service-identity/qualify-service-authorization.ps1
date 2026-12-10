[CmdletBinding()]
param()

$ErrorActionPreference = "Stop"
Set-StrictMode -Version Latest

$root = (Resolve-Path (Join-Path $PSScriptRoot "..\..")).Path
$branch = git -C $root branch --show-current
if ($LASTEXITCODE -ne 0 -or $branch -ne "development/service-identity") {
    throw "SI-04a qualification requires development/service-identity."
}

$results = Join-Path $root ("artifacts\test-results\service-authorization-" + [Guid]::NewGuid().ToString("N"))
$trx = Join-Path $results "service-authorization.trx"
Push-Location $root
try {
    dotnet build IdentityAccess.sln -c Release --no-restore -p:ServiceIdentityNativeQualification=false
    if ($LASTEXITCODE -ne 0) { throw "SI-04a BUILD FAILED" }

    dotnet test tests/IdentityAccess.Tests/IdentityAccess.Tests.csproj -c Release --no-build --no-restore --filter "FullyQualifiedName~IdentityAccess.Tests.Authorization.ServicePolicyAssignmentTests.|FullyQualifiedName~IdentityAccess.Tests.Authorization.ServiceCapabilityAuthorizationEvaluatorTests." --logger "console;verbosity=detailed" --logger "trx;LogFileName=service-authorization.trx" --results-directory $results
    if ($LASTEXITCODE -ne 0) { throw "SI-04a FOCUSED TESTS FAILED" }
    if (-not (Test-Path -LiteralPath $trx)) { throw "Service authorization TRX missing." }

    [xml]$report = Get-Content -LiteralPath $trx -Raw
    $cases = @($report.SelectNodes("//*[local-name()='UnitTestResult']"))
    if ($cases.Count -ne 51) { throw "Expected exactly 51 service authorization cases, got $($cases.Count)." }
    foreach ($case in $cases) {
        if ($case.GetAttribute("outcome") -ne "Passed") { throw "SI-04a focused case not passed." }
    }

    dotnet test IdentityAccess.sln -c Release --no-build --no-restore
    if ($LASTEXITCODE -ne 0) { throw "ORDINARY REGRESSION TESTS FAILED" }

    Write-Host "Service authorization TRX: $trx"
    Write-Host "SI-04a - ALL GREEN" -ForegroundColor Green
}
finally {
    Pop-Location
}
