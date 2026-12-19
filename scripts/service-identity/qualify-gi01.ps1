[CmdletBinding()]
param([switch]$IncludeTenantSelection)
$ErrorActionPreference = 'Stop'
$root = [System.IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\..'))
Push-Location $root
try {
    $version = & node -p 'process.versions.node'
    if ($LASTEXITCODE -ne 0 -or [version]$version -lt [version]'24.0.0') { throw 'Node 24 or newer required' }
    & node --test .\scripts\service-identity\gi01-compatibility.test.mjs
    if ($LASTEXITCODE -ne 0) { throw 'GI01_CONTRACT_FAILED' }
    $sdk = & dotnet --version
    if ($LASTEXITCODE -ne 0 -or $sdk -notmatch '^10\.') { throw 'Select a .NET SDK supported by global.json' }

    $out = Join-Path ([System.IO.Path]::GetTempPath()) ('gi01-' + [guid]::NewGuid().ToString('N'))
    $trx = Join-Path $out 'gi01.trx'
    Write-Host "GI01_REPORT $trx"
    $filter = 'FullyQualifiedName~IdentityAccess.Tests.Authorization.ServiceOperationMandateTests|FullyQualifiedName~IdentityAccess.Tests.Authorization.ServiceOperationAuthorizationGateTests'
    if ($IncludeTenantSelection) {
        $filter += '|FullyQualifiedName~IdentityAccess.Tests.Authorization.ServiceMandateSelectionTests'
        $filter += '|FullyQualifiedName~IdentityAccess.Tests.Authorization.ServiceOperationMandateRegistryTests.Governance_'
    }
    & dotnet test .\tests\IdentityAccess.Tests\IdentityAccess.Tests.csproj -c Release --filter $filter `
        -p:ServiceIdentityNativeQualification=false -p:ServiceOperationMandateNativeQualification=false `
        --results-directory $out --logger 'trx;LogFileName=gi01.trx'
    if ($LASTEXITCODE -ne 0) { throw 'GI01_DOTNET_FAILED' }
    [xml]$xml = Get-Content -LiteralPath $trx -Raw -Encoding UTF8
    $rows = @($xml.SelectNodes("//*[local-name()='UnitTestResult']"))
    if ($rows.Count -eq 0 -or @($rows | Where-Object { $_.outcome -ne 'Passed' }).Count -ne 0) {
        throw 'GI01_RESULTS_INCOMPLETE'
    }
    foreach ($case in @('same-tenant-other-resource','other-tenant-same-resource-id','scope-replaced-after-audit',
        'Exact_operation_binds_authenticated_actor_target_and_same_route','Standing_requires_explicit_registry_configuration_and_no_expiry')) {
        if (-not ($rows | Where-Object { $_.testName -like "*$case*" })) { throw "GI01_MISSING_CASE $case" }
    }
    if ($IncludeTenantSelection) {
        $selection = @($rows | Where-Object { $_.testName -like '*ServiceMandateSelectionTests*' })
        $effective = @($rows | Where-Object { $_.testName -like '*effective-*' })
        $human = @($rows | Where-Object { $_.testName -like '*Governance_human_gate*' })
        $review = @($rows | Where-Object { $_.testName -like '*Governance_review_uses_shared_selection*' })
        if ($human.Count -ne 5 -or $review.Count -ne 13) { throw 'GOVERNANCE_CASES_INCOMPLETE' }
        Write-Host "GOVERNANCE_REVIEW_GREEN HUMAN=$($human.Count) IMPACT=$($review.Count)"
        $baseline = $rows.Count - $selection.Count - $effective.Count - $human.Count - $review.Count
        if ($baseline -lt 98 -or $selection.Count -lt 7) { throw 'GI02_RESULTS_INCOMPLETE' }
        foreach ($case in @('Explicit_enrollment_selects_parent','Direct_never_falls_back','Exclusions_override',
            'Missing_removed_or_ambiguous','Revocation_or_competing','Mixed_business_preserves')) {
            if (-not ($selection | Where-Object { $_.testName -like "*$case*" })) { throw "GI02_MISSING_CASE $case" }
        }
        foreach ($case in @('effective-https-allowed','effective-https-insecure','effective-https-foreign','effective-https-cookie','effective-https-denied','effective-https-audit-failure',
            'effective-allowed','effective-exact','effective-same-token','effective-lookup-failure','effective-detail-failure','effective-audit-failure','effective-revoked-before-audit','effective-reenrolled-after-audit','effective-excluded-final','effective-scope-changed','effective-foreign-row','effective-wrong-parent','effective-pending-import','effective-token-revoked-after-audit','effective-expired-after-audit','effective-rbac-denied','effective-no-grants')) {
            if (-not ($effective | Where-Object { $_.testName -like "*$case*" })) { throw "MISSING_ADMISSION_CASE $case" }
        }
        Write-Host "GI05_EFFECTIVE_ADMISSION_GREEN CASES=$($effective.Count) STORES=FAKE HTTPS=OFF"
        Write-Host "GI02_MANDATE_SELECTION_GREEN BASELINE=$baseline SELECTION=$($selection.Count) NO_NATIVE_DATABASE"
    } else {
        Write-Host "GI01_EXACT_MANDATE_BASELINE_GREEN DOTNET=$($rows.Count) NO_NATIVE_DATABASE"
    }
} finally {
    Pop-Location
}
