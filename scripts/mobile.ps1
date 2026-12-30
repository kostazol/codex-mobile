param(
  [Parameter(Position=0)][string]$Command = 'doctor',
  [Parameter(ValueFromRemainingArguments=$true)][string[]]$CommandArgs
)
$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path -Parent $PSScriptRoot
$toolsRoot = if ($env:CODEX_MOBILE_TOOLS) { $env:CODEX_MOBILE_TOOLS } else { Join-Path $projectRoot '.tools' }
$lock = (Get-Content (Join-Path $PSScriptRoot 'node-bootstrap.lock') | Where-Object { $_ -match '^windows ' }) -split ' '
$target = Join-Path $toolsRoot ('node/' + $lock[1])
$nodePath = Join-Path $target 'node.exe'
if (-not (Test-Path -LiteralPath $nodePath)) {
    $installed = Get-Command node.exe -ErrorAction SilentlyContinue
    if ($installed -and (& $installed.Source -p 'process.versions.node') -eq $lock[1]) {
        $nodePath = $installed.Source
    } elseif ($Command -eq 'bootstrap') {
        $downloads = Join-Path $toolsRoot 'downloads'
        New-Item -ItemType Directory -Force $downloads | Out-Null
        $archive = Join-Path $downloads 'node-bootstrap.zip'
        Invoke-WebRequest -Uri $lock[2] -OutFile $archive
        if ((Get-FileHash -LiteralPath $archive -Algorithm SHA256).Hash.ToLowerInvariant() -ne $lock[3]) { throw 'Node archive checksum mismatch.' }
        $stage = Join-Path $toolsRoot ('stage-node-' + [guid]::NewGuid())
        Expand-Archive -LiteralPath $archive -DestinationPath $stage
        $source = (Get-ChildItem -LiteralPath $stage -Directory | Select-Object -First 1).FullName
        New-Item -ItemType Directory -Force -Path (Split-Path -Parent $target) | Out-Null
        Move-Item -LiteralPath $source -Destination $target
        Remove-Item -LiteralPath $stage
    } else { throw 'Pinned Node missing. Run scripts/mobile.ps1 bootstrap.' }
}
if ((& $nodePath -p 'process.versions.node') -ne $lock[1]) { throw 'Unexpected Node version.' }
& $nodePath (Join-Path $PSScriptRoot 'mobile.mjs') $Command @CommandArgs
exit $LASTEXITCODE
