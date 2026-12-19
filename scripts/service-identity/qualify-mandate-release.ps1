[CmdletBinding()]
param([Parameter(Mandatory)][string]$RbacReferenceDirectory)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$dir = (Resolve-Path -LiteralPath $RbacReferenceDirectory).Path
Push-Location ([IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\..')))
try {
    $revision = & git rev-parse --verify HEAD
    if ($LASTEXITCODE -ne 0) { throw 'Missing candidate revision' }
    $root = Join-Path ([IO.Path]::GetTempPath()) ('mandate-release-' + [guid]::NewGuid().ToString('N'))
    [void][IO.Directory]::CreateDirectory($root)
    $report = Join-Path $root 'qualification.json'
    Write-Host "GI10_REPORT $report"
    $state = [ordered]@{
        revision = $revision
        status = 'INCOMPLETE'
        completed = @()
        current = 'preflight'
        published = $false
        executionAuthority = 'NOT_GRANTED'
        physical16 = 'OPEN'
        candidateTrees = [ordered]@{}
        binaries = [ordered]@{}
    }
    function Save-MandateQualification {
        $state | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath $report -Encoding UTF8
    }
    Save-MandateQualification
    $endpoint = & docker context inspect --format '{{.Endpoints.docker.Host}}'
    if ($LASTEXITCODE -ne 0 -or $endpoint -notmatch '^(npipe:|unix:)') { throw 'Local Docker required' }
    $paths = @('src','tests','clients/typescript/src','packages/auth/src','packages/react/src','docs/service-identity','scripts/service-identity')
    foreach ($path in $paths) {
        $tree = & git rev-parse --verify "HEAD:$path"
        if ($LASTEXITCODE -ne 0) { throw "Missing candidate path $path" }
        $state.candidateTrees[$path] = $tree
    }
    foreach ($file in @('Multiplexed.Rbac.Core.dll','Multiplexed.Abstractions.dll')) {
        $state.binaries[$file] = (Get-FileHash -LiteralPath (Join-Path $dir $file) -Algorithm SHA256).Hash
    }
    function Confirm-MandateCandidate {
        $head = & git rev-parse --verify HEAD
        if ($LASTEXITCODE -ne 0 -or $head -ne $revision) { throw 'Candidate changed' }
        & git diff --quiet HEAD -- @paths
        if ($LASTEXITCODE -ne 0) { throw 'Tracked candidate files changed. No files were reset.' }
        foreach ($file in $state.binaries.Keys) {
            if ((Get-FileHash -LiteralPath (Join-Path $dir $file) -Algorithm SHA256).Hash -ne $state.binaries[$file]) {
                throw "RBAC distribution changed $file"
            }
        }
    }
    Confirm-MandateCandidate
    $stages = @('Storage','Effective','SdkUi','Rollback','Sdk','Applications','Relocation','Administration','Load')
    foreach ($stage in $stages) {
        $state.current = $stage
        Save-MandateQualification
        Write-Host "GI10_BEGIN $stage"
        switch ($stage) {
            'Storage' {
                & node .\scripts\service-identity\qualify-gi03.mjs --docker
                if ($LASTEXITCODE -ne 0) { throw 'Storage qualification failed' }
            }
            'Effective' { & .\scripts\service-identity\qualify-effective-mandates.ps1 }
            'SdkUi' { & .\scripts\service-identity\qualify-mandate-ui.ps1 }
            default {
                $folder = Join-Path $root $stage
                [void][IO.Directory]::CreateDirectory($folder)
                $options = @{ RbacReferenceDirectory = $dir; ReportRoot = $folder }
                $options[$stage] = $true
                & .\scripts\service-identity\qualify-mandate-https.ps1 @options
                $trx = @(Get-ChildItem -LiteralPath $folder -Recurse -File -Filter 'mandates.trx')
                if ($trx.Count -ne 1) { throw "Missing dedicated result $stage" }
                if ($stage -eq 'Load') {
                    Copy-Item -LiteralPath (Join-Path $trx[0].DirectoryName 'mandate-load.json') -Destination $root
                }
            }
        }
        $state.completed += $stage
        Save-MandateQualification
    }
    Confirm-MandateCandidate
    $state.current = 'complete'
    $state.status = 'ISOLATED_MANDATE_REGRESSION_GREEN'
    Save-MandateQualification
    Write-Host "GI10_REPORT $report"
    Write-Host "GI10_MANDATES_GREEN STAGES=$($stages.Count) REVISION=$revision PUBLISHED=0 PHYSICAL16=OPEN"
} finally {
    Pop-Location
}
