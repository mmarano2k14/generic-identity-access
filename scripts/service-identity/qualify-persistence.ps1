[CmdletBinding()]
param(
    [ValidateRange(1, 65535)]
    [int]$Port = 5432,
    [string]$RbacReferenceDirectory = $env:MULTIPLEXED_RBAC_REFERENCE_DIR
)

$ErrorActionPreference = "Stop"
Set-StrictMode -Version Latest

$root = (Resolve-Path (Join-Path $PSScriptRoot "..\..")).Path
$branch = git -C $root branch --show-current
if ($LASTEXITCODE -ne 0 -or $branch -ne "development/service-identity") {
    throw "Native qualification requires development/service-identity."
}

# Mandatory real distribution. Never discover or substitute binaries automatically.
if ([string]::IsNullOrWhiteSpace($RbacReferenceDirectory)) {
    $RbacReferenceDirectory = Read-Host "Trusted Multiplexed RBAC net10.0 reference directory (both DLLs)"
}
if ([string]::IsNullOrWhiteSpace($RbacReferenceDirectory)) {
    throw "SI-04c2b requires an explicit trusted RBAC reference directory."
}
$reference = (Resolve-Path -LiteralPath $RbacReferenceDirectory.Trim().Trim('"')).Path
$corePath = Join-Path $reference "Multiplexed.Rbac.Core.dll"
$abstractionsPath = Join-Path $reference "Multiplexed.Abstractions.dll"
if (-not (Test-Path -LiteralPath $corePath -PathType Leaf) -or
    -not (Test-Path -LiteralPath $abstractionsPath -PathType Leaf)) {
    throw "SI-04c2b requires Multiplexed.Rbac.Core.dll and Multiplexed.Abstractions.dll in the selected directory."
}
$corePin = (Get-FileHash -LiteralPath $corePath -Algorithm SHA256).Hash.ToUpperInvariant()
$abstractionsPin = (Get-FileHash -LiteralPath $abstractionsPath -Algorithm SHA256).Hash.ToUpperInvariant()
Write-Host "External RBAC core SHA-256: $corePin"
Write-Host "External RBAC abstractions SHA-256: $abstractionsPin"

function Assert-RbacDistributionUnchanged {
    if ((Get-FileHash -LiteralPath $corePath -Algorithm SHA256).Hash.ToUpperInvariant() -cne $corePin -or
        (Get-FileHash -LiteralPath $abstractionsPath -Algorithm SHA256).Hash.ToUpperInvariant() -cne $abstractionsPin) {
        throw "The selected RBAC binary distribution changed during qualification."
    }
}

# A copied or interrupted npm installation may retain tsc.cmd without its compiler.
# Validate the actual local compiler and pinned version, not just the launcher.
function Test-QualificationTypeScript([string]$ExpectedVersion) {
    if (-not (Test-Path -LiteralPath "node_modules/.bin/tsc.cmd" -PathType Leaf) -or
        -not (Test-Path -LiteralPath "node_modules/typescript/bin/tsc" -PathType Leaf) -or
        -not (Test-Path -LiteralPath "node_modules/typescript/lib/tsc.js" -PathType Leaf)) {
        return $false
    }

    try {
        $reported = & ".\node_modules\.bin\tsc.cmd" --version 2>$null
        return ($LASTEXITCODE -eq 0 -and ($reported -join "`n").Trim() -ceq "Version $ExpectedVersion")
    }
    catch {
        return $false
    }
}

function Ensure-QualificationTypeScript([string]$PackagePath) {
    $manifest = Get-Content -LiteralPath "package.json" -Raw | ConvertFrom-Json
    $expectedVersion = [string]$manifest.devDependencies.typescript
    if ($expectedVersion -notmatch '^[0-9]+\.[0-9]+\.[0-9]+$') {
        throw "An exact TypeScript development dependency is required for $PackagePath."
    }

    if (Test-QualificationTypeScript $expectedVersion) {
        return
    }

    Write-Host "Restoring incomplete local TypeScript installation for $PackagePath (expected $expectedVersion)."
    # Do not follow a shared/junction-linked dependency tree when repairing it.
    foreach ($directory in @("node_modules", "node_modules/typescript", "node_modules/.bin")) {
        if (Test-Path -LiteralPath $directory) {
            $entry = Get-Item -LiteralPath $directory -Force
            if (($entry.Attributes -band [System.IO.FileAttributes]::ReparsePoint) -ne 0) {
                throw "Cannot repair a linked dependency directory: $PackagePath/$directory. Use a local npm installation."
            }
        }
    }

    # Remove only the incomplete generated compiler package. npm restores its launchers.
    if (Test-Path -LiteralPath "node_modules/typescript") {
        Remove-Item -LiteralPath "node_modules/typescript" -Recurse -Force
    }

    npm.cmd install --include=dev --no-save --ignore-scripts --no-audit --no-fund --package-lock=false
    if ($LASTEXITCODE -ne 0) { throw "Dependency installation failed for $PackagePath." }
    if (-not (Test-QualificationTypeScript $expectedVersion)) {
        throw "The pinned TypeScript compiler is still missing or unusable for $PackagePath."
    }
}

$credential = Get-Credential -UserName "postgres" -Message "Local PostgreSQL qualification only (127.0.0.1). The account needs CREATEDB and migration privileges in its new database."
if ($null -eq $credential) { throw "Qualification cancelled." }

$variables = @(
    "IDENTITY_SERVICE_QUALIFICATION",
    "IDENTITY_SERVICE_QUALIFICATION_PG_USER",
    "IDENTITY_SERVICE_QUALIFICATION_PG_PASSWORD",
    "IDENTITY_SERVICE_QUALIFICATION_PG_PORT",
    "MULTIPLEXED_RBAC_REFERENCE_DIR",
    "IDENTITY_SERVICE_QUALIFICATION_RBAC_CORE_SHA256",
    "IDENTITY_SERVICE_QUALIFICATION_RBAC_ABSTRACTIONS_SHA256"
)
$previous = @{}
foreach ($name in $variables) {
    $previous[$name] = [Environment]::GetEnvironmentVariable($name, "Process")
}

$results = Join-Path $root ("artifacts\test-results\service-identity-native-" + [Guid]::NewGuid().ToString("N"))
$trx = Join-Path $results "service-identity-native.trx"
$externalTrx = Join-Path $results "multiplexed-rbac-real-engine.trx"

Push-Location $root
try {
    [Environment]::SetEnvironmentVariable("IDENTITY_SERVICE_QUALIFICATION", "1", "Process")
    [Environment]::SetEnvironmentVariable("IDENTITY_SERVICE_QUALIFICATION_PG_USER", $credential.UserName, "Process")
    [Environment]::SetEnvironmentVariable("IDENTITY_SERVICE_QUALIFICATION_PG_PASSWORD", $credential.GetNetworkCredential().Password, "Process")
    [Environment]::SetEnvironmentVariable("IDENTITY_SERVICE_QUALIFICATION_PG_PORT", $Port.ToString(), "Process")

    [Environment]::SetEnvironmentVariable("MULTIPLEXED_RBAC_REFERENCE_DIR", $reference, "Process")
    [Environment]::SetEnvironmentVariable("IDENTITY_SERVICE_QUALIFICATION_RBAC_CORE_SHA256", $corePin, "Process")
    [Environment]::SetEnvironmentVariable("IDENTITY_SERVICE_QUALIFICATION_RBAC_ABSTRACTIONS_SHA256", $abstractionsPin, "Process")

    & (Join-Path $root "scripts\verify-authorization-source-consistency.ps1")
    Assert-RbacDistributionUnchanged
    dotnet test tests/IdentityAccess.Rbac.MultiplexedIntegrationTests/IdentityAccess.Rbac.MultiplexedIntegrationTests.csproj -c Release --filter "FullyQualifiedName~IdentityAccess.Rbac.MultiplexedIntegrationTests.MultiplexedWildcardIntegrationTests." --logger "console;verbosity=detailed" --logger "trx;LogFileName=multiplexed-rbac-real-engine.trx" --results-directory $results
    if ($LASTEXITCODE -ne 0) { throw "SI-04c2b REAL EXTERNAL RBAC TESTS FAILED" }
    if (-not (Test-Path -LiteralPath $externalTrx)) { throw "External RBAC TRX missing." }
    [xml]$externalReport = Get-Content -LiteralPath $externalTrx -Raw
    $externalCases = @($externalReport.SelectNodes("//*[local-name()='UnitTestResult']"))
    if ($externalCases.Count -ne 17) { throw "Expected exactly 17 external RBAC cases, got $($externalCases.Count)." }
    foreach ($case in $externalCases) {
        if ($case.GetAttribute("outcome") -ne "Passed") { throw "SI-04c2b external RBAC case not passed." }
    }
    Assert-RbacDistributionUnchanged

    dotnet test tests/IdentityAccess.Tests/IdentityAccess.Tests.csproj -c Release --no-restore -p:ServiceIdentityNativeQualification=true --filter "FullyQualifiedName~ServicePrincipalNativePostgreSqlTests" --logger "console;verbosity=detailed" --logger "trx;LogFileName=service-identity-native.trx" --results-directory $results
    if ($LASTEXITCODE -ne 0) { throw "SI-FINAL NATIVE POSTGRESQL FAILED" }

    if (-not (Test-Path -LiteralPath $trx)) { throw "Native TRX result missing." }
    [xml]$report = Get-Content -LiteralPath $trx -Raw
    $executed = @($report.SelectNodes("//*[local-name()='UnitTestResult']"))
    if ($executed.Count -ne 1 -or
        $executed[0].GetAttribute("outcome") -ne "Passed" -or
        $executed[0].GetAttribute("testName") -notlike "*FreshDatabaseQualifiesServiceDirectory*") {
        throw "Native qualification did not produce exactly one passed scenario."
    }
    Assert-RbacDistributionUnchanged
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
    if ($assignmentCases.Count -ne 29) { throw "Expected exactly 29 service assignment cases, got $($assignmentCases.Count)." }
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

    $assignmentAdmin = Join-Path $results "service-policy-assignment-administration.trx"
    dotnet test tests/IdentityAccess.Tests/IdentityAccess.Tests.csproj -c Release --no-build --no-restore --filter "FullyQualifiedName~IdentityAccess.Tests.Authorization.ServicePolicyAssignmentAdministrationOperationsTests." --logger "trx;LogFileName=service-policy-assignment-administration.trx" --results-directory $results
    if ($LASTEXITCODE -ne 0) { throw "SI-05a1 GOVERNED ASSIGNMENT ADMINISTRATION TESTS FAILED" }
    if (-not (Test-Path -LiteralPath $assignmentAdmin)) { throw "Service assignment administration TRX missing." }
    [xml]$assignmentAdminReport = Get-Content -LiteralPath $assignmentAdmin -Raw
    $assignmentAdminCases = @($assignmentAdminReport.SelectNodes("//*[local-name()='UnitTestResult']"))
    if ($assignmentAdminCases.Count -ne 33) { throw "Expected exactly 33 service assignment administration cases, got $($assignmentAdminCases.Count)." }
    foreach ($case in $assignmentAdminCases) {
        if ($case.GetAttribute("outcome") -ne "Passed") { throw "SI-05a1 governed assignment administration case not passed." }
    }

    $tokenAdmin = Join-Path $results "service-access-token-administration.trx"
    dotnet test tests/IdentityAccess.Tests/IdentityAccess.Tests.csproj -c Release --no-build --no-restore --filter "FullyQualifiedName~IdentityAccess.Tests.Authorization.ServiceAccessTokenAdministrationOperationsTests." --logger "trx;LogFileName=service-access-token-administration.trx" --results-directory $results
    if ($LASTEXITCODE -ne 0) { throw "SI-05a2 GOVERNED TOKEN ADMINISTRATION TESTS FAILED" }
    if (-not (Test-Path -LiteralPath $tokenAdmin)) { throw "Service token administration TRX missing." }
    [xml]$tokenAdminReport = Get-Content -LiteralPath $tokenAdmin -Raw
    $tokenAdminCases = @($tokenAdminReport.SelectNodes("//*[local-name()='UnitTestResult']"))
    if ($tokenAdminCases.Count -ne 29) { throw "Expected exactly 29 service token administration cases, got $($tokenAdminCases.Count)." }
    foreach ($case in $tokenAdminCases) {
        if ($case.GetAttribute("outcome") -ne "Passed") { throw "SI-05a2 governed token administration case not passed." }
    }

    $tokenAdminStore = Join-Path $results "service-access-token-administration-store.trx"
    dotnet test tests/IdentityAccess.Tests/IdentityAccess.Tests.csproj -c Release --no-build --no-restore --filter "FullyQualifiedName~IdentityAccess.Tests.PostgreSql.ServiceAccessTokenAdministrationStoreContractTests." --logger "trx;LogFileName=service-access-token-administration-store.trx" --results-directory $results
    if ($LASTEXITCODE -ne 0) { throw "SI-05a2 TOKEN ADMINISTRATION STORE TESTS FAILED" }
    if (-not (Test-Path -LiteralPath $tokenAdminStore)) { throw "Service token administration store TRX missing." }
    [xml]$tokenAdminStoreReport = Get-Content -LiteralPath $tokenAdminStore -Raw
    $tokenAdminStoreCases = @($tokenAdminStoreReport.SelectNodes("//*[local-name()='UnitTestResult']"))
    if ($tokenAdminStoreCases.Count -ne 23) { throw "Expected exactly 23 service token administration store cases, got $($tokenAdminStoreCases.Count)." }
    foreach ($case in $tokenAdminStoreCases) {
        if ($case.GetAttribute("outcome") -ne "Passed") { throw "SI-05a2 token administration store case not passed." }
    }

    $hostPreparation = Join-Path $results "service-identity-host-preparation.trx"
    dotnet test tests/IdentityAccess.Tests/IdentityAccess.Tests.csproj -c Release --no-build --no-restore --filter "FullyQualifiedName~IdentityAccess.Tests.Authorization.ServiceIdentityHostPreparationTests." --logger "trx;LogFileName=service-identity-host-preparation.trx" --results-directory $results
    if ($LASTEXITCODE -ne 0) { throw "SI-05b1 HOST PREPARATION TESTS FAILED" }
    if (-not (Test-Path -LiteralPath $hostPreparation)) { throw "Service identity host preparation TRX missing." }
    [xml]$hostPreparationReport = Get-Content -LiteralPath $hostPreparation -Raw
    $hostPreparationCases = @($hostPreparationReport.SelectNodes("//*[local-name()='UnitTestResult']"))
    if ($hostPreparationCases.Count -ne 49) { throw "Expected exactly 49 host preparation cases, got $($hostPreparationCases.Count)." }
    foreach ($case in $hostPreparationCases) {
        if ($case.GetAttribute("outcome") -ne "Passed") { throw "SI-05b1 host preparation case not passed." }
    }

    $httpTransport = Join-Path $results "service-identity-http-transport.trx"
    dotnet test tests/IdentityAccess.Tests/IdentityAccess.Tests.csproj -c Release --no-build --no-restore --filter "FullyQualifiedName~IdentityAccess.Tests.Api.ServiceIdentityHttpTransportTests." --logger "trx;LogFileName=service-identity-http-transport.trx" --results-directory $results
    if ($LASTEXITCODE -ne 0) { throw "FINAL SERVICE IDENTITY HTTP TESTS FAILED" }
    if (-not (Test-Path -LiteralPath $httpTransport)) { throw "Service identity HTTP TRX missing." }
    [xml]$httpReport = Get-Content -LiteralPath $httpTransport -Raw
    $httpCases = @($httpReport.SelectNodes("//*[local-name()='UnitTestResult']"))
    if ($httpCases.Count -ne 11) { throw "Expected exactly 11 service identity HTTP cases, got $($httpCases.Count)." }
    foreach ($case in $httpCases) {
        if ($case.GetAttribute("outcome") -ne "Passed") { throw "Final service identity HTTP case not passed." }
    }

    dotnet test IdentityAccess.sln -c Release --no-build --no-restore
    if ($LASTEXITCODE -ne 0) { throw "ORDINARY REGRESSION TESTS FAILED" }

    # One release qualification: the existing .NET gates, HTTP transport, SDK, reusable UI,
    # and isolated package artifacts. No npm publish or deployment is performed.
    foreach ($packagePath in @("clients/typescript", "packages/contracts", "packages/auth", "packages/react", "packages/next")) {
        Push-Location (Join-Path $root $packagePath)
        try {
            Ensure-QualificationTypeScript $packagePath
            if ($packagePath -eq "clients/typescript") {
                npm.cmd test
                if ($LASTEXITCODE -ne 0) { throw "FINAL TYPESCRIPT SDK TESTS FAILED" }
            }
            else {
                npm.cmd run typecheck
                if ($LASTEXITCODE -ne 0) { throw "FINAL PACKAGE TYPECHECK FAILED: $packagePath" }
            }
        }
        finally { Pop-Location }
    }

    $candidateArtifacts = Join-Path $results "shared-identity-release-candidate"
    node (Join-Path $root "scripts/shared-identity/qualify-release-packages.mjs") $candidateArtifacts
    if ($LASTEXITCODE -ne 0) { throw "FINAL PACKAGE ARTIFACT QUALIFICATION FAILED" }
    if (-not (Test-Path -LiteralPath (Join-Path $candidateArtifacts "release-manifest.json"))) {
        throw "Final package release manifest missing."
    }

    Assert-RbacDistributionUnchanged
    Write-Host "External RBAC TRX: $externalTrx"
    Write-Host "Native TRX: $trx"
    Write-Host "Replay contract TRX: $focused"
    Write-Host "Authentication composition TRX: $authentication"
    Write-Host "Service token store TRX: $tokens"
    Write-Host "Service token composition TRX: $tokenComposition"
    Write-Host "Service assignment TRX: $assignments"
    Write-Host "Service assignment administration TRX: $assignmentAdmin"
    Write-Host "Service token administration TRX: $tokenAdmin"
    Write-Host "Service token administration store TRX: $tokenAdminStore"
    Write-Host "Service identity host preparation TRX: $hostPreparation"
    Write-Host "Service identity HTTP TRX: $httpTransport"
    Write-Host "Qualified local package candidates: $candidateArtifacts"
    Write-Host "Service operation authorization TRX: $operationGate"
    Write-Host "Service authorization audit TRX: $serviceAudit"
    Write-Host "The isolated identity_service_qual_* database is retained for inspection."
    Write-Host "SI-FINAL - ALL GREEN" -ForegroundColor Green
}
finally {
    Pop-Location
}
