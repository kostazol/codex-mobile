param(
  [Parameter(Mandatory=$true)][ValidateSet('validate','stop','status','uninstall')][string]$Action,
  [Parameter(Mandatory=$true)][string]$ServiceHome
)
$ErrorActionPreference = 'Stop'
# Do not inherit PowerShell 7 module resolution when hosted by the Node CLI.
Import-Module (Join-Path $PSHOME 'Modules\Microsoft.PowerShell.Utility\Microsoft.PowerShell.Utility.psd1') -Force
Import-Module (Join-Path $PSHOME 'Modules\Microsoft.PowerShell.Management\Microsoft.PowerShell.Management.psd1') -Force
Import-Module (Join-Path $PSHOME 'Modules\CimCmdlets\CimCmdlets.psd1') -Force
$serviceId = 'CodexMobileBff'
$serviceRoot = [IO.Path]::GetFullPath($ServiceHome).TrimEnd('\')
$wrapper = Join-Path $serviceRoot ($serviceId + '.exe')
$activeXml = Join-Path $serviceRoot ($serviceId + '.xml')
$activeManifest = Join-Path $serviceRoot 'active.json'
$candidateXml = Join-Path $serviceRoot 'candidate.xml'
$candidateManifest = Join-Path $serviceRoot 'candidate.json'
$toolLock = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'service-tools.lock.json') -Raw | ConvertFrom-Json

function Read-Manifest([string]$ManifestPath, [string]$XmlPath) {
  if ((Get-Item -LiteralPath $ManifestPath).Length -gt 4194304) { throw 'Service manifest exceeds the inspection budget.' }
  $manifest = Get-Content -LiteralPath $ManifestPath -Raw | ConvertFrom-Json
  $releaseBoundary = (Join-Path $serviceRoot 'releases') + '\'
  if ($manifest.schema -ne 1 -or $manifest.id -ne $serviceId -or
      -not ([IO.Path]::GetFullPath($manifest.release) + '\').StartsWith($releaseBoundary, [StringComparison]::OrdinalIgnoreCase) -or
      -not [IO.Path]::IsPathRooted($manifest.stateDir) -or -not [IO.Path]::IsPathRooted($manifest.codexHome) -or
      $manifest.ownerSid -notmatch '^S-1-5-[\d-]+$' -or $manifest.port -lt 1024 -or $manifest.port -gt 65535) { throw 'Invalid service manifest; no service was changed.' }
  if ((Get-FileHash -LiteralPath $wrapper -Algorithm SHA256).Hash.ToLowerInvariant() -ne $toolLock.windows.sha256) { throw 'Service wrapper checksum mismatch.' }
  if ((Get-FileHash -LiteralPath $XmlPath -Algorithm SHA256).Hash.ToLowerInvariant() -ne $manifest.xmlSha256) { throw 'Service XML differs from its prepared manifest.' }
  $settings = New-Object System.Xml.XmlReaderSettings
  $settings.DtdProcessing = [System.Xml.DtdProcessing]::Prohibit
  $settings.XmlResolver = $null
  $settings.MaxCharactersInDocument = 131072
  $reader = [System.Xml.XmlReader]::Create($XmlPath, $settings)
  $xml = New-Object System.Xml.XmlDocument
  $xml.XmlResolver = $null
  try { $xml.Load($reader) } finally { $reader.Dispose() }
  if ($xml.service.serviceaccount.password -or $xml.service.interactive) { throw 'Unexpected credentials or interactive service configuration.' }
  $accountName = [string]$xml.service.serviceaccount.domain + '\' + [string]$xml.service.serviceaccount.user
  $sid = (New-Object System.Security.Principal.NTAccount($accountName)).Translate([System.Security.Principal.SecurityIdentifier]).Value
  if ($sid -ne $manifest.ownerSid) { throw 'Service account differs from the prepared Windows profile.' }
  $files = @($manifest.files)
  if ($files.Count -eq 0 -or $files.Count -gt 10000) { throw 'Invalid service file inventory.' }
  $inventory = [System.Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
  foreach ($entry in $files) {
    $full = [IO.Path]::GetFullPath((Join-Path $manifest.release $entry.path))
    if (-not $inventory.Add($full) -or -not $full.StartsWith($manifest.release.TrimEnd('\') + '\', [StringComparison]::OrdinalIgnoreCase) -or
        (Get-Item -LiteralPath $full).Attributes.HasFlag([IO.FileAttributes]::ReparsePoint) -or
        (Get-FileHash -LiteralPath $full -Algorithm SHA256).Hash.ToLowerInvariant() -ne $entry.sha256) { throw 'Prepared runtime integrity check failed.' }
  }
  $actualFiles = @(Get-ChildItem -LiteralPath $manifest.release -File -Recurse -Force)
  if ($actualFiles.Count -ne $files.Count -or @($actualFiles | Where-Object { -not $inventory.Contains($_.FullName) }).Count -ne 0 -or
      @(Get-ChildItem -LiteralPath $manifest.release -Recurse -Force | Where-Object { $_.Attributes.HasFlag([IO.FileAttributes]::ReparsePoint) }).Count -ne 0) { throw 'Service runtime inventory has changed.' }
  return $manifest
}

function Resolve-AccountSid([string]$Name) {
  if ($Name.StartsWith('.\', [StringComparison]::Ordinal)) { $Name = [Environment]::MachineName + '\' + $Name.Substring(2) }
  return ([System.Security.Principal.NTAccount]::new($Name)).Translate([System.Security.Principal.SecurityIdentifier]).Value
}

function Owned-Service($manifest) {
  $service = Get-CimInstance Win32_Service -Filter "Name='$serviceId'"
  if (-not $service) { throw 'Service is not installed. Run service install first.' }
  if ($service.PathName.Trim('"') -ne $wrapper) { throw 'A different installation owns this service name.' }
  $sid = Resolve-AccountSid $service.StartName
  if ($sid -ne $manifest.ownerSid) {
    $failure = New-Object System.InvalidOperationException('The installed service uses a different account. Configure the intended account through Windows Services before starting.')
    $failure.Data['ConfirmedDifferentAccount'] = $true
    throw $failure
  }
  return $service
}

function Publish-File([string]$Source, [string]$Destination) {
  $temporary = $Destination + '.swap-' + [guid]::NewGuid().ToString('N')
  try {
    $bytes = [IO.File]::ReadAllBytes($Source)
    $stream = [IO.File]::Open($temporary, [IO.FileMode]::CreateNew, [IO.FileAccess]::Write, [IO.FileShare]::None)
    try { $stream.Write($bytes, 0, $bytes.Length); $stream.Flush($true) } finally { $stream.Dispose() }
    if (Test-Path -LiteralPath $Destination) { [IO.File]::Replace($temporary, $Destination, [System.Management.Automation.Language.NullString]::Value) }
    else { [IO.File]::Move($temporary, $Destination) }
  } finally { if (Test-Path -LiteralPath $temporary) { Remove-Item -LiteralPath $temporary } }
}

function Read-Active {
  $hash = (Get-FileHash -LiteralPath $activeXml -Algorithm SHA256).Hash.ToLowerInvariant()
  foreach ($manifestPath in @($activeManifest, (Join-Path $serviceRoot ('manifests\' + $hash + '.json')))) {
    if (-not (Test-Path -LiteralPath $manifestPath)) { continue }
    if ((Get-Item -LiteralPath $manifestPath).Length -gt 4194304) { throw 'Service manifest exceeds the inspection budget.' }
    try { $value = Get-Content -LiteralPath $manifestPath -Raw | ConvertFrom-Json } catch { continue }
    if ($value.xmlSha256 -ne $hash) { continue }
    return [pscustomobject]@{ Manifest=(Read-Manifest $manifestPath $activeXml); File=$manifestPath }
  }
  throw 'No verified deployment receipt matches the active service configuration.'
}

function Invoke-Wrapper([string]$Operation) {
  & $wrapper $Operation
  if ($LASTEXITCODE -ne 0) { throw "WinSW $Operation failed ($LASTEXITCODE)." }
}

function Stop-Owned {
  $controller = Get-Service -Name $serviceId
  if ($controller.Status -ne 'Stopped') { Invoke-Wrapper 'stop'; $controller.WaitForStatus('Stopped', [TimeSpan]::FromSeconds(95)) }
}

if ($Action -eq 'validate') {
  $candidate = Read-Manifest $candidateManifest $candidateXml
  [pscustomobject]@{ validated=$true; runtimeFiles=@($candidate.files).Count; wrapperVersion=$toolLock.windows.version } | ConvertTo-Json -Compress
  exit 0
}
if ($Action -eq 'status') {
  $current = Get-CimInstance Win32_Service -Filter "Name='$serviceId'"
  if (-not $current) { Write-Output '{"installed":false}'; exit 0 }
  $resolved = Read-Active
  $manifest = $resolved.Manifest
  $current = Owned-Service $manifest
  [pscustomobject]@{ installed=$true; state=$current.State; startMode=$current.StartMode; processId=$current.ProcessId; accountMatches=$true } | ConvertTo-Json -Compress
  exit 0
}
$principal = New-Object System.Security.Principal.WindowsPrincipal([System.Security.Principal.WindowsIdentity]::GetCurrent())
if (-not $principal.IsInRole([System.Security.Principal.WindowsBuiltInRole]::Administrator)) { throw 'Run this service-management command in an elevated PowerShell. No Windows configuration was changed.' }


$resolved = Read-Active
$active = $resolved.Manifest
$null = Owned-Service $active
if ($resolved.File -ne $activeManifest) { Publish-File $resolved.File $activeManifest }
switch ($Action) {
  'stop' { Stop-Owned }
  'uninstall' { Stop-Owned; Invoke-Wrapper 'uninstall'; Write-Output 'Service removed. Runtime packages, settings, queue, pairings and logs were retained.' }
}
