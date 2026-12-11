[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$root = (Resolve-Path (Join-Path $PSScriptRoot '../..')).Path
$relativePath = 'clients/typescript/test/client.test.mjs'
$path = Join-Path $root $relativePath

if (-not (Test-Path -LiteralPath $path -PathType Leaf)) {
    throw "TypeScript client test file is missing: $relativePath"
}

$source = [System.IO.File]::ReadAllText($path)
$marker = 'test("OrganisationProfile clients expose focused API routes and deterministic contracts", async () => {'
$start = $source.IndexOf($marker, [System.StringComparison]::Ordinal)

if ($start -lt 0) {
    Write-Host 'Stale OrganisationProfile TypeScript test is already absent.'
    exit 0
}

$nextTest = $source.IndexOf(
    "`ntest(`"",
    $start + $marker.Length,
    [System.StringComparison]::Ordinal
)

if ($nextTest -ge 0) {
    throw "Refusing automatic edit: another test follows the retired OrganisationProfile test. Remove the named test block manually and preserve following tests."
}

$prefix = $source.Substring(0, $start).TrimEnd("`r", "`n", " ", "`t")
$updated = $prefix + [Environment]::NewLine

[System.IO.File]::WriteAllText(
    $path,
    $updated,
    [System.Text.UTF8Encoding]::new($false)
)

Write-Host 'Removed stale OrganisationProfile TypeScript client test.'
