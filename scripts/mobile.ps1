param(
  [Parameter(Position=0)][string]$Command = 'doctor',
  [Parameter(ValueFromRemainingArguments=$true)][string[]]$CommandArgs
)
$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path -Parent $PSScriptRoot
$toolsRoot = if ($env:CODEX_MOBILE_TOOLS) { $env:CODEX_MOBILE_TOOLS } else { Join-Path $projectRoot '.tools' }
$nodeCommand = Get-Command node.exe -ErrorAction SilentlyContinue
$nodePath = if ($nodeCommand) { $nodeCommand.Source } else { $null }
if ($nodePath) {
  $v = & $nodePath -p 'process.versions.node'
  if ($v -notmatch '^(22|24)\.' -or [version]$v -lt [version]'22.18.0') { $nodePath = $null }
}
if (-not $nodePath) {
  $nodePath = Join-Path $toolsRoot 'node/node.exe'
  if (-not (Test-Path -LiteralPath $nodePath)) {
    if ($Command -ne 'bootstrap') { throw 'Compatible Node missing. Run scripts/mobile.ps1 bootstrap first.' }
    $lock = (Get-Content (Join-Path $PSScriptRoot 'node-bootstrap.lock') | Where-Object { $_ -match '^windows ' }) -split ' '
    $downloads = Join-Path $toolsRoot 'downloads'
    New-Item -ItemType Directory -Force $downloads | Out-Null
    $archive = Join-Path $downloads 'node-bootstrap.zip'
    Invoke-WebRequest -Uri $lock[2] -OutFile $archive
    if ((Get-FileHash -LiteralPath $archive -Algorithm SHA256).Hash.ToLowerInvariant() -ne $lock[3]) { throw 'Node archive checksum mismatch.' }
    $stage = Join-Path $toolsRoot ('stage-node-' + [guid]::NewGuid())
    Expand-Archive -LiteralPath $archive -DestinationPath $stage
    $source = (Get-ChildItem -LiteralPath $stage -Directory | Select-Object -First 1).FullName
    $target = [IO.Path]::GetFullPath((Join-Path $toolsRoot 'node'))
    $boundary = [IO.Path]::GetFullPath($toolsRoot).TrimEnd('\') + '\'
    if (-not $target.StartsWith($boundary) -or -not $source.StartsWith($boundary)) { throw 'Unsafe tool path.' }
    Move-Item -LiteralPath $source -Destination $target
  }
}
& $nodePath (Join-Path $PSScriptRoot 'mobile.mjs') $Command @CommandArgs
exit $LASTEXITCODE
