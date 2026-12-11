[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$root = (Resolve-Path (Join-Path $PSScriptRoot '../..')).Path

$retiredPaths = @(
    'src/OrganisationProfile.Domain',
    'src/OrganisationProfile.Application',
    'src/OrganisationProfile.Infrastructure.PostgreSql',
    'tests/OrganisationProfile.FoundationProbe',
    'tests/OrganisationProfile.PostgreSqlProbe',
    'tests/OrganisationProfile.TemplateCatalogProbe',
    'tests/OrganisationProfile.CompositionProbe',
    'tests/OrganisationProfile.QualificationProbe',
    'scripts/organisation-profile',
    'docs/organisation-profile',
    'scripts/retirement/apply-organisation-profile-active-retirement.ps1',
    'scripts/retirement/verify-organisation-profile-active-retirement.ps1'
)

foreach ($relativePath in $retiredPaths) {
    $path = Join-Path $root $relativePath
    if (Test-Path -LiteralPath $path) {
        Remove-Item -LiteralPath $path -Recurse -Force
        Write-Host "Removed $relativePath"
    }
}

Write-Host 'OrganisationProfile physical source retirement applied.'
Write-Host 'The PostgreSQL organisation_profile schema is NOT dropped by this script.'
Write-Host 'Inspect it separately before running drop-organisation-profile-schema.ps1 -ConfirmRetirement.'
