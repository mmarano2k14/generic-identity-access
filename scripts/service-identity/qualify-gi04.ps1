[CmdletBinding()]
param()
$ErrorActionPreference = 'Stop'
Push-Location ([System.IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\..')))
try {
    & .\scripts\service-identity\qualify-gi01.ps1 -IncludeTenantSelection
    & dotnet build .\scripts\service-identity\service-mandate-resolution\IdentityAccess.Qualification.ServiceMandateResolution.csproj -c Release
    if ($LASTEXITCODE -ne 0) { throw 'GI04_BUILD_FAILED' }
    & node .\scripts\service-identity\qualify-gi03.mjs --docker --resolver
    if ($LASTEXITCODE -ne 0) { throw 'GI04_RESOLVER_FAILED' }
} finally {
    Pop-Location
}
