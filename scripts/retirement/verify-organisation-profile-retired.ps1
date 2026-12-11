[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$root = (Resolve-Path (Join-Path $PSScriptRoot '../..')).Path

function Reject-Path([string]$RelativePath) {
    $path = Join-Path $root $RelativePath
    if (Test-Path -LiteralPath $path) {
        throw "Retired OrganisationProfile path still exists: $RelativePath"
    }
}

function Require-Path([string]$RelativePath) {
    $path = Join-Path $root $RelativePath
    if (-not (Test-Path -LiteralPath $path)) {
        throw "Required Generic Identity path is missing after OrganisationProfile retirement: $RelativePath"
    }
}

function Read-Source([string]$RelativePath) {
    $path = Join-Path $root $RelativePath
    if (-not (Test-Path -LiteralPath $path -PathType Leaf)) {
        throw "Required source file is missing: $RelativePath"
    }
    return [System.IO.File]::ReadAllText($path)
}

function Reject-Text([string]$RelativePath, [string]$Needle) {
    if ((Read-Source $RelativePath).Contains($Needle)) {
        throw "Retired OrganisationProfile marker '$Needle' remains in active source '$RelativePath'."
    }
}

foreach ($path in @(
    'src/OrganisationProfile.Domain',
    'src/OrganisationProfile.Application',
    'src/OrganisationProfile.Infrastructure.PostgreSql',
    'tests/OrganisationProfile.FoundationProbe',
    'tests/OrganisationProfile.PostgreSqlProbe',
    'tests/OrganisationProfile.TemplateCatalogProbe',
    'tests/OrganisationProfile.CompositionProbe',
    'tests/OrganisationProfile.QualificationProbe',
    'scripts/organisation-profile',
    'docs/organisation-profile'
)) {
    Reject-Path $path
}

foreach ($path in @(
    'src/OrganizationDirectory.Domain',
    'src/OrganizationDirectory.Application',
    'src/OrganizationDirectory.Contracts',
    'src/OrganizationDirectory.Infrastructure.PostgreSql',
    'tests/OrganizationDirectory.Tests',
    'scripts/organization-directory',
    'docs/organization-directory'
)) {
    Require-Path $path
}

$solution = Read-Source 'IdentityAccess.sln'
if ($solution -match 'OrganisationProfile') {
    throw 'IdentityAccess.sln still contains retired OrganisationProfile projects.'
}

Reject-Text 'src/IdentityAccess.Api/Program.cs' 'AddOrganisationProfile'
Reject-Text 'src/IdentityAccess.Api/IdentityAccess.Api.csproj' 'OrganisationProfile.'
Reject-Text 'clients/typescript/src/admin-contracts.ts' 'IdentityOrganisationProfile'

# Regression gate: Phase 0B also retires the old TypeScript client tests.
# A stale test must never force reintroduction of a retired SDK surface.
Reject-Text 'clients/typescript/test/client.test.mjs' 'OrganisationProfile clients expose focused API routes and deterministic contracts'
Reject-Text 'clients/typescript/test/client.test.mjs' 'api.administration.organisationProfiles'

$audit = Read-Source 'src/IdentityAccess.Application/Security/SecurityAuditEventType.cs'
foreach ($marker in @(
    'OrganisationProfileCreated = 79',
    'OrganisationProfileEffectiveVersionResolved = 84',
    'OrganisationProfileTemplateVersionRetired = 91'
)) {
    if (-not $audit.Contains($marker)) {
        throw "Historical OrganisationProfile audit tombstone is missing: $marker"
    }
}

$category = Read-Source 'docs/shared-identity/FULL_SDK_CATEGORY_MODEL.md'
foreach ($marker in @(
    'BusinessProfile',
    'BusinessMembership',
    'Domain Registry',
    'outside the Generic Identity ownership boundary'
)) {
    if (-not $category.Contains($marker)) {
        throw "Generic Identity business-boundary documentation is missing '$marker'."
    }
}

Write-Host 'OrganisationProfile physical source retirement validation: GREEN'
