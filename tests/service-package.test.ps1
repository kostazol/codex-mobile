$ErrorActionPreference = 'Stop'
Import-Module (Join-Path $PSHOME 'Modules\Microsoft.PowerShell.Utility\Microsoft.PowerShell.Utility.psd1') -Force
Import-Module (Join-Path $PSHOME 'Modules\Microsoft.PowerShell.Management\Microsoft.PowerShell.Management.psd1') -Force
$source = Join-Path (Split-Path -Parent $PSScriptRoot) 'scripts/windows-service.ps1'
$tokens=$null; $errors=$null
$ast = [Management.Automation.Language.Parser]::ParseFile($source, [ref]$tokens, [ref]$errors)
if ($errors.Count) { throw 'Windows service script failed parsing.' }
foreach ($name in @('Read-Manifest','Read-Active','Publish-File','Resolve-AccountSid','Owned-Service')) {
  $function = $ast.FindAll({ param($node) $node -is [Management.Automation.Language.FunctionDefinitionAst] }, $true) | Where-Object Name -eq $name
  if (@($function).Count -ne 1) { throw 'Expected production service function is missing.' }
  . ([scriptblock]::Create($function.Extent.Text))
}
$prefix = [IO.Path]::GetFullPath((Join-Path ([IO.Path]::GetTempPath()) 'codex-service-receipt-'))
$serviceRoot = $prefix + [guid]::NewGuid().ToString('N')
$serviceId = 'CodexMobileBff'
$wrapper = Join-Path $serviceRoot 'wrapper.exe'
$release = Join-Path $serviceRoot 'releases\synthetic'
$activeXml = Join-Path $serviceRoot 'active.xml'
$activeManifest = Join-Path $serviceRoot 'active.json'
function Assert([bool]$Condition, [string]$Message) { if (-not $Condition) { throw $Message } }
function Hash([string]$File) { (Get-FileHash -LiteralPath $File -Algorithm SHA256).Hash.ToLowerInvariant() }
try {
  New-Item -ItemType Directory -Path $release -Force | Out-Null
  New-Item -ItemType Directory -Path (Join-Path $serviceRoot 'manifests') | Out-Null
  [IO.File]::WriteAllText($wrapper, 'synthetic wrapper, never executed')
  $runtime = Join-Path $release 'runtime.js'; [IO.File]::WriteAllText($runtime, 'synthetic runtime, never executed')
  $owner = [Security.Principal.WindowsIdentity]::GetCurrent()
  $account = $owner.Name.Split('\', 2)
  Assert ((Resolve-AccountSid $owner.Name) -eq $owner.User.Value) 'Qualified service account was not recognized.'
  Assert ((Resolve-AccountSid ('.\' + $account[1])) -eq $owner.User.Value) 'SCM local-account alias was not normalized.'
  $xml = '<service><serviceaccount><domain>' + [Security.SecurityElement]::Escape($account[0]) + '</domain><user>' + [Security.SecurityElement]::Escape($account[1]) + '</user></serviceaccount></service>'
  [IO.File]::WriteAllText($activeXml, $xml)
  $toolLock = @{ windows=@{sha256=(Hash $wrapper)} }
  $manifest = @{schema=1;id=$serviceId;release=$release;stateDir=(Join-Path $serviceRoot 'state');codexHome=(Join-Path $serviceRoot 'codex');ownerSid=$owner.User.Value;port=8787;xmlSha256=(Hash $activeXml);files=@(@{path='runtime.js';sha256=(Hash $runtime)})}
  $fakeService = [pscustomobject]@{PathName=('"' + $wrapper + '"');StartName=('.\' + $account[1])}
  function Get-CimInstance { return $fakeService }
  Assert ((Owned-Service $manifest).StartName -eq $fakeService.StartName) 'SCM alias failed the actual ownership guard.'
  $fakeService.StartName = 'NT AUTHORITY\SYSTEM'
  $rejected=$false; try { $null=Owned-Service $manifest } catch { $rejected=[bool]$_.Exception.Data['ConfirmedDifferentAccount'] }
  Assert $rejected 'A confirmed different service account was not rejected.'
  $fakeService.StartName = '.\' + $account[1]
  $registry = Join-Path $serviceRoot ('manifests\' + $manifest.xmlSha256 + '.json')
  [IO.File]::WriteAllText($registry, ($manifest | ConvertTo-Json -Depth 6))
  [IO.File]::WriteAllText($activeManifest, '{"xmlSha256":"stale"}')
  $resolved = Read-Active
  Assert ($resolved.File -eq $registry) 'Interrupted metadata was not recovered from the exact XML digest.'
  [IO.File]::WriteAllText((Join-Path $serviceRoot 'candidate.json'), '{"xmlSha256":"unrelated"}')
  Assert ((Read-Active).File -eq $registry) 'Preparing another candidate erased active recovery.'
  Publish-File $resolved.File $activeManifest
  Assert ((Read-Active).File -eq $activeManifest) 'Atomic receipt publication failed.'
  $originalHash = Hash $activeXml
  $failed=$false
  try { Publish-File (Join-Path $serviceRoot 'absent') $activeXml } catch { $failed=$true }
  Assert ($failed -and (Hash $activeXml) -eq $originalHash) 'Failed publication changed the existing active XML.'
  $replacement=Join-Path $serviceRoot 'replacement.xml'; [IO.File]::WriteAllText($replacement, 'synthetic replacement')
  Publish-File $replacement $activeXml
  Assert ((Hash $activeXml) -eq (Hash $replacement)) 'Atomic XML replacement failed.'
  Assert (@(Get-ChildItem -LiteralPath $serviceRoot -Filter '*.swap-*').Count -eq 0) 'Temporary publication files leaked.'
  $failed=$false; try { $null=Read-Active } catch { $failed=$true }
  Assert $failed 'Unreceipted active XML was accepted.'
  Write-Output '{"passed":true,"atomicReplacement":true,"interruptedReceiptRecovery":true,"candidateReplacementSafe":true,"unknownXmlRejected":true,"serviceModified":false}'
} finally {
  $resolvedRoot = [IO.Path]::GetFullPath($serviceRoot)
  if (-not $resolvedRoot.StartsWith($prefix, [StringComparison]::OrdinalIgnoreCase)) { throw 'Unsafe synthetic cleanup target.' }
  Remove-Item -LiteralPath $resolvedRoot -Recurse -Force
}
