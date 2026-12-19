[CmdletBinding()]
param()
$ErrorActionPreference = 'Stop'
Push-Location ([System.IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\..')))
try {
    & node --test .\scripts\service-identity\gi01-compatibility.test.mjs .\scripts\service-identity\qualify-mandate-sdk.mjs
    if ($LASTEXITCODE -ne 0) { throw 'SDK qualification failed' }
    Write-Host 'GI07_MANDATE_SDK_GREEN'
    & node --test .\scripts\service-identity\mandate-review-session.test.mjs .\packages\react\test\mandate-validity.test.mjs
    if ($LASTEXITCODE -ne 0) { throw 'Review session qualification failed' }
    Write-Host 'GI08_REVIEW_SESSION_GREEN TRANSPORT=FAKE BROWSER=OFF'
} finally {
    Pop-Location
}
