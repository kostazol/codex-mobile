param(
    [Parameter(Mandatory=$true)][string]$StartupName,
    [ValidateSet('read','change-command','restore-command')][string]$Mode = 'read'
)
$ErrorActionPreference = 'Stop'
if ($StartupName -notmatch '^CodexMobileBridge-[a-f0-9]{64}$') { throw 'Invalid synthetic startup name.' }
$folder = [Environment]::GetFolderPath([Environment+SpecialFolder]::Startup)
$file = Join-Path $folder ($StartupName + '.lnk')
if (!(Test-Path -LiteralPath $file)) { throw 'Synthetic startup shortcut is absent.' }
$shell = New-Object -ComObject WScript.Shell
$shortcut = $shell.CreateShortcut($file)
if ($shortcut.Description -ne 'Codex Mobile Bridge with automatic process recovery') { throw 'Foreign startup shortcut.' }
if ($Mode -ne 'read') {
    if ($Mode -eq 'change-command') { $shortcut.Arguments += ' --foreign-command' }
    else { $shortcut.Arguments = $shortcut.Arguments.Replace(' --foreign-command', '') }
    $shortcut.Save()
}
$supervisors = @(Get-CimInstance Win32_Process -Filter "Name='CodexMobileBridge.exe'" | Where-Object {
    $_.ExecutablePath -eq $shortcut.TargetPath -and $_.CommandLine.Contains($shortcut.Arguments)
})
$session = [Diagnostics.Process]::GetCurrentProcess().SessionId
[pscustomobject]@{
    startupFolder = $true
    targetExists = Test-Path -LiteralPath $shortcut.TargetPath
    directoryMatches = $shortcut.WorkingDirectory -eq (Split-Path -Parent $shortcut.TargetPath)
    supervisorArguments = $shortcut.Arguments.StartsWith('--background --supervise --settings ')
    supervisors = $supervisors.Count
    currentSession = @($supervisors | Where-Object {$_.SessionId -ne $session}).Count -eq 0
} | ConvertTo-Json -Compress
