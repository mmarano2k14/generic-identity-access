[CmdletBinding()]
param()
$ErrorActionPreference = 'Stop'
Push-Location ([System.IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\..')))
try {
    & .\scripts\service-identity\qualify-gi04.ps1
    & node .\scripts\service-identity\qualify-gi03.mjs --docker --audit
    if ($LASTEXITCODE -ne 0) { throw 'MANDATE_AUDIT_FAILED' }
    Write-Host 'GI05B_EFFECTIVE_MANDATES_GREEN TRANSPORT=IN_MEMORY SQL=DISPOSABLE LIVE_HTTPS=OFF'
} finally {
    Pop-Location
}
