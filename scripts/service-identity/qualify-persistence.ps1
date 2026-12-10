[CmdletBinding()]
param(
    [ValidateRange(1, 65535)]
    [int]$Port = 5432
)

$ErrorActionPreference = "Stop"
Set-StrictMode -Version Latest

$root = (Resolve-Path (Join-Path $PSScriptRoot "..\..")).Path
$branch = git -C $root branch --show-current
if ($LASTEXITCODE -ne 0 -or $branch -ne "development/service-identity") {
    throw "Native qualification requires development/service-identity."
}

$credential = Get-Credential -UserName "postgres" -Message "Local PostgreSQL qualification only (127.0.0.1). The account needs CREATEDB and migration privileges in its new database."
if ($null -eq $credential) { throw "Qualification cancelled." }

$variables = @(
    "IDENTITY_SERVICE_QUALIFICATION",
    "IDENTITY_SERVICE_QUALIFICATION_PG_USER",
    "IDENTITY_SERVICE_QUALIFICATION_PG_PASSWORD",
    "IDENTITY_SERVICE_QUALIFICATION_PG_PORT"
)
$previous = @{}
foreach ($name in $variables) {
    $previous[$name] = [Environment]::GetEnvironmentVariable($name, "Process")
}

$results = Join-Path $root ("artifacts\test-results\service-identity-native-" + [Guid]::NewGuid().ToString("N"))
$trx = Join-Path $results "service-identity-native.trx"

Push-Location $root
try {
    [Environment]::SetEnvironmentVariable("IDENTITY_SERVICE_QUALIFICATION", "1", "Process")
    [Environment]::SetEnvironmentVariable("IDENTITY_SERVICE_QUALIFICATION_PG_USER", $credential.UserName, "Process")
    [Environment]::SetEnvironmentVariable("IDENTITY_SERVICE_QUALIFICATION_PG_PASSWORD", $credential.GetNetworkCredential().Password, "Process")
    [Environment]::SetEnvironmentVariable("IDENTITY_SERVICE_QUALIFICATION_PG_PORT", $Port.ToString(), "Process")

    dotnet test tests/IdentityAccess.Tests/IdentityAccess.Tests.csproj -c Release --no-restore -p:ServiceIdentityNativeQualification=true --filter "FullyQualifiedName~ServicePrincipalNativePostgreSqlTests" --logger "console;verbosity=detailed" --logger "trx;LogFileName=service-identity-native.trx" --results-directory $results
    if ($LASTEXITCODE -ne 0) { throw "SI-04c2a NATIVE POSTGRESQL FAILED" }

    if (-not (Test-Path -LiteralPath $trx)) { throw "Native TRX result missing." }
    [xml]$report = Get-Content -LiteralPath $trx -Raw
    $executed = @($report.SelectNodes("//*[local-name()='UnitTestResult']"))
    if ($executed.Count -ne 1 -or
        $executed[0].GetAttribute("outcome") -ne "Passed" -or
        $executed[0].GetAttribute("testName") -notlike "*FreshDatabaseQualifiesServiceDirectory*") {
        throw "Native qualification did not produce exactly one passed scenario."
    }
}
finally {
    foreach ($name in $variables) {
        [Environment]::SetEnvironmentVariable($name, $previous[$name], "Process")
    }
    Pop-Location
}

# Restore the ordinary build so subsequent no-build test runs do not contain the opt-in fixture.
Push-Location $root
try {
    dotnet build IdentityAccess.sln -c Release --no-restore -p:ServiceIdentityNativeQualification=false
    if ($LASTEXITCODE -ne 0) { throw "ORDINARY BUILD FAILED" }

    $focused = Join-Path $results "service-identity-replay.trx"
    dotnet test tests/IdentityAccess.Tests/IdentityAccess.Tests.csproj -c Release --no-build --no-restore --filter "FullyQualifiedName~ServiceAssertionReplayContractTests" --logger "trx;LogFileName=service-identity-replay.trx" --results-directory $results
    if ($LASTEXITCODE -ne 0) { throw "SI-03c3 REPLAY CONTRACT TESTS FAILED" }
    if (-not (Test-Path -LiteralPath $focused)) { throw "Replay contract TRX missing." }
    [xml]$focusedReport = Get-Content -LiteralPath $focused -Raw
    $focusedCases = @($focusedReport.SelectNodes("//*[local-name()='UnitTestResult']"))
    if ($focusedCases.Count -ne 19) { throw "Expected exactly 19 replay contract cases, got $($focusedCases.Count)." }
    foreach ($case in $focusedCases) {
        if ($case.GetAttribute("outcome") -ne "Passed") { throw "SI-03c3 replay contract case not passed." }
    }

    $authentication = Join-Path $results "service-identity-authentication.trx"
    dotnet test tests/IdentityAccess.Tests/IdentityAccess.Tests.csproj -c Release --no-build --no-restore --filter "FullyQualifiedName~ServiceClientAuthenticationServiceTests" --logger "trx;LogFileName=service-identity-authentication.trx" --results-directory $results
    if ($LASTEXITCODE -ne 0) { throw "SI-03c3 AUTHENTICATION COMPOSITION TESTS FAILED" }
    if (-not (Test-Path -LiteralPath $authentication)) { throw "Authentication composition TRX missing." }
    [xml]$authenticationReport = Get-Content -LiteralPath $authentication -Raw
    $authenticationCases = @($authenticationReport.SelectNodes("//*[local-name()='UnitTestResult']"))
    if ($authenticationCases.Count -ne 32) { throw "Expected exactly 32 authentication composition cases, got $($authenticationCases.Count)." }
    foreach ($case in $authenticationCases) {
        if ($case.GetAttribute("outcome") -ne "Passed") { throw "SI-03c3 authentication composition case not passed." }
    }

    $tokens = Join-Path $results "service-access-token-store.trx"
    dotnet test tests/IdentityAccess.Tests/IdentityAccess.Tests.csproj -c Release --no-build --no-restore --filter "FullyQualifiedName~ServiceAccessTokenStoreContractTests" --logger "trx;LogFileName=service-access-token-store.trx" --results-directory $results
    if ($LASTEXITCODE -ne 0) { throw "SI-03d2a TOKEN STORE CONTRACT TESTS FAILED" }
    if (-not (Test-Path -LiteralPath $tokens)) { throw "Service token store TRX missing." }
    [xml]$tokenReport = Get-Content -LiteralPath $tokens -Raw
    $tokenCases = @($tokenReport.SelectNodes("//*[local-name()='UnitTestResult']"))
    if ($tokenCases.Count -ne 21) { throw "Expected exactly 21 token store cases, got $($tokenCases.Count)." }
    foreach ($case in $tokenCases) {
        if ($case.GetAttribute("outcome") -ne "Passed") { throw "SI-03d2a token store case not passed." }
    }

    $tokenComposition = Join-Path $results "service-access-token-composition.trx"
    dotnet test tests/IdentityAccess.Tests/IdentityAccess.Tests.csproj -c Release --no-build --no-restore --filter "FullyQualifiedName~IdentityAccess.Tests.Authentication.ServiceAccessTokenServiceTests." --logger "trx;LogFileName=service-access-token-composition.trx" --results-directory $results
    if ($LASTEXITCODE -ne 0) { throw "SI-03d2b TOKEN COMPOSITION TESTS FAILED" }
    if (-not (Test-Path -LiteralPath $tokenComposition)) { throw "Service token composition TRX missing." }
    [xml]$compositionReport = Get-Content -LiteralPath $tokenComposition -Raw
    $compositionCases = @($compositionReport.SelectNodes("//*[local-name()='UnitTestResult']"))
    if ($compositionCases.Count -ne 43) { throw "Expected exactly 43 token composition cases, got $($compositionCases.Count)." }
    foreach ($case in $compositionCases) {
        if ($case.GetAttribute("outcome") -ne "Passed") { throw "SI-03d2b token composition case not passed." }
    }

    $assignments = Join-Path $results "service-policy-assignments.trx"
    dotnet test tests/IdentityAccess.Tests/IdentityAccess.Tests.csproj -c Release --no-build --no-restore --filter "FullyQualifiedName~IdentityAccess.Tests.PostgreSql.ServicePolicyAssignmentStoreContractTests." --logger "trx;LogFileName=service-policy-assignments.trx" --results-directory $results
    if ($LASTEXITCODE -ne 0) { throw "SI-04b ASSIGNMENT CONTRACT TESTS FAILED" }
    if (-not (Test-Path -LiteralPath $assignments)) { throw "Service assignment TRX missing." }
    [xml]$assignmentReport = Get-Content -LiteralPath $assignments -Raw
    $assignmentCases = @($assignmentReport.SelectNodes("//*[local-name()='UnitTestResult']"))
    if ($assignmentCases.Count -ne 22) { throw "Expected exactly 22 service assignment cases, got $($assignmentCases.Count)." }
    foreach ($case in $assignmentCases) {
        if ($case.GetAttribute("outcome") -ne "Passed") { throw "SI-04b service assignment case not passed." }
    }

    $operationGate = Join-Path $results "service-operation-authorization.trx"
    dotnet test tests/IdentityAccess.Tests/IdentityAccess.Tests.csproj -c Release --no-build --no-restore --filter "FullyQualifiedName~IdentityAccess.Tests.Authorization.ServiceOperationAuthorizationGateTests." --logger "trx;LogFileName=service-operation-authorization.trx" --results-directory $results
    if ($LASTEXITCODE -ne 0) { throw "SI-04c1 OPERATION AUTHORIZATION TESTS FAILED" }
    if (-not (Test-Path -LiteralPath $operationGate)) { throw "Service operation authorization TRX missing." }
    [xml]$operationReport = Get-Content -LiteralPath $operationGate -Raw
    $operationCases = @($operationReport.SelectNodes("//*[local-name()='UnitTestResult']"))
    if ($operationCases.Count -ne 49) { throw "Expected exactly 49 service operation authorization cases, got $($operationCases.Count)." }
    foreach ($case in $operationCases) {
        if ($case.GetAttribute("outcome") -ne "Passed") { throw "SI-04c1 service operation authorization case not passed." }
    }

    $serviceAudit = Join-Path $results "service-authorization-audit.trx"
    dotnet test tests/IdentityAccess.Tests/IdentityAccess.Tests.csproj -c Release --no-build --no-restore --filter "FullyQualifiedName~IdentityAccess.Tests.PostgreSql.ServiceAuthorizationAuditContractTests." --logger "trx;LogFileName=service-authorization-audit.trx" --results-directory $results
    if ($LASTEXITCODE -ne 0) { throw "SI-04c2a AUDIT CONTRACT TESTS FAILED" }
    if (-not (Test-Path -LiteralPath $serviceAudit)) { throw "Service authorization audit TRX missing." }
    [xml]$auditReport = Get-Content -LiteralPath $serviceAudit -Raw
    $auditCases = @($auditReport.SelectNodes("//*[local-name()='UnitTestResult']"))
    if ($auditCases.Count -ne 19) { throw "Expected exactly 19 service audit cases, got $($auditCases.Count)." }
    foreach ($case in $auditCases) {
        if ($case.GetAttribute("outcome") -ne "Passed") { throw "SI-04c2a service audit case not passed." }
    }

    dotnet test IdentityAccess.sln -c Release --no-build --no-restore
    if ($LASTEXITCODE -ne 0) { throw "ORDINARY REGRESSION TESTS FAILED" }

    Write-Host "Native TRX: $trx"
    Write-Host "Replay contract TRX: $focused"
    Write-Host "Authentication composition TRX: $authentication"
    Write-Host "Service token store TRX: $tokens"
    Write-Host "Service token composition TRX: $tokenComposition"
    Write-Host "Service assignment TRX: $assignments"
    Write-Host "Service operation authorization TRX: $operationGate"
    Write-Host "Service authorization audit TRX: $serviceAudit"
    Write-Host "The isolated identity_service_qual_* database is retained for inspection."
    Write-Host "SI-04c2a - ALL GREEN" -ForegroundColor Green
}
finally {
    Pop-Location
}
