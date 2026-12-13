$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot '..\scripts\windows-installer\install.ps1')
. (Join-Path $PSScriptRoot '..\scripts\windows-installer\desktop.ps1')
. (Join-Path $PSScriptRoot '..\scripts\windows-installer\update.ps1')

function Require($Condition, [string]$Message) { if (-not $Condition) { throw $Message } }
function Assert-UpdateKnownControllers($Status, $Startup) {
    Require ($Status.hostInstance -ceq $fixtureState.controller) 'Bridge owner changed.'
}
function Assert-UpdateIdle([switch]$AppServerUpdate, [string]$SelectedAppServerSha256) {
    Require $AppServerUpdate 'Expected the App Server idle boundary.'
    $expectedSha = if ($fromUntested -and $fixtureState.selection.version -ceq $previous.version) { $previous.sha256 } else { '' }
    Require ([string]$SelectedAppServerSha256 -ceq [string]$expectedSha) "Wrong native idle digest in $scenario for $($fixtureState.selection.version). Expected '$expectedSha', got '$SelectedAppServerSha256'."
}
function Assert-OwnedBridge($Status) { Assert-UpdateKnownControllers $Status $null }
function Find-UpdateUnexpectedProcesses { Assert-UpdateControllersAbsent }
function Test-UpdateProcessExited([int]$ProcessId) {
    Require ($ProcessId -eq 1200 -and $fixtureState.controller) 'Setup checked a PID outside the original Bridge fixture.'
    return $false
}
function Assert-UpdateControllersAbsent { Require (-not $fixtureState.controller) 'A Bridge process is still running.' }
function Assert-AppServerOwnerAbsent { Require (-not $fixtureState.running) 'An App Server is still running.' }
function Get-UpdateDaemon($Qualification, [switch]$AllowStopped) {
    if ($AllowStopped -and -not $fixtureState.running) { return $null }
    Require ($fixtureState.running -and $fixtureState.selection.sha256 -ceq $Qualification.nativeSha256) 'Wrong daemon requested.'
    $item = [pscustomobject]@{ HasExited = $false }
    $item | Add-Member -MemberType ScriptMethod -Name Dispose -Value {}
    return $item
}
function Read-ManagedAppServerSelection([string]$ProfileHome) { return $fixtureState.selection }
function Confirm-ManagedAppServerRunning([string]$ProfileHome, $Expected) {
    Require ($fixtureState.running -and $fixtureState.selection.version -ceq $Expected.version) 'Wrong running App Server.'
    if ($Expected.version -ceq $target.version -and $fixtureState.failReadback) {
        $fixtureState.failReadback = $false
        throw 'Fixture final App Server readback failed.'
    }
}
function Read-UpdatePairing([string]$Directory) { return [IO.File]::ReadAllText((Join-Path $Directory 'devices.json')) }
function Read-UpdateStartupShortcutHash { return 'same-startup' }
function Stop-UpdateControllers($Status, $Startup, [switch]$AppServerStopped, [ref]$StopAttempted) {
    Assert-UpdateKnownControllers $Status $Startup
    if ($StopAttempted) { $StopAttempted.Value = $true }
    if ($fixtureState.stopRefused) { throw 'Fixture Bridge refused the stop.' }
    if ($fixtureState.stopUnverified) {
        $failure = [InvalidOperationException]::new('Fixture Bridge shutdown is unverified.')
        $failure.Data['bridgeShutdownUnverified'] = $true
        throw $failure
    }
    $fixtureState.stopped.Add($Status.hostInstance)
    $fixtureState.controller = $null
}
function Stop-QualifiedAppServer($Expected, $Daemon, [string]$Receipt, [string]$SelectedAppServerSha256) {
    Assert-UpdateIdle -AppServerUpdate -SelectedAppServerSha256 $SelectedAppServerSha256
    Confirm-ManagedAppServerRunning $codexHome $Expected
    $fixtureState.running = $false
}
function Backup-UpdateState {
    $backup = Join-Path $History 'backup'
    [void][IO.Directory]::CreateDirectory((Join-Path $backup 'data'))
    Copy-Item -LiteralPath (Join-Path $state 'devices.json') -Destination (Join-Path $backup 'data\devices.json')
    return $backup
}
function Invoke-QualifiedAppServerInstall([string]$Installer, [string]$ProfileHome, [string]$Version, [string]$Receipt) {
    Assert-AppServerOwnerAbsent
    $fixtureState.selection = if ($Version -ceq $target.version) { $target } else { $previous }
    Require ($fixtureState.selection.version -ceq $Version) 'Unexpected install version.'
}
function Invoke-BridgeCli([string[]]$Command, [switch]$AllowUnavailable) {
    $boundRead = $fixtureState.stopRefused -and $Command.Count -eq 3 -and $Command[0] -ceq '--expected-host' -and
        $Command[1] -ceq $fixtureState.controller -and $Command[2] -ceq 'status'
    Require ($boundRead -or ($Command[0] -ceq 'status' -and $AllowUnavailable)) 'Unexpected Bridge command.'
    if ($fixtureState.controller) {
        return @{ status = @{ hostInstance = $fixtureState.controller; backend = @{ phase = 'ready'; processId = 1200 } } }
    }
}
function Read-UpdateStartup { return @{ startup = $startup.startup; supervision = @{ state = 'notRunning' } } }
function Read-UpdateBackend([string]$Route, [int]$BackendId) {
    Require ($fixtureState.stopRefused -and $Route -ceq 'readiness' -and $BackendId -eq 1200) 'Unexpected readiness readback.'
    return @{ source = 'ready'; storage = 'ready' }
}
function Start-UpdatedBridge($Startup, [string]$PreviousHost, [ref]$StartedHost) {
    Assert-UpdateControllersAbsent
    Require (-not $Startup.startup.enabled) 'Startup policy changed.'
    $fixtureState.boots++
    $fixtureState.running = $true
    $fixtureState.controller = 'fixture-boot-' + $fixtureState.boots
    if ($StartedHost) { $StartedHost.Value = $fixtureState.controller }
    return @{ hostInstance = $fixtureState.controller }
}

$repo = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..')).Path
$local = Join-Path $repo '.local'
$area = Join-Path $local ('fixture-paired-transaction-' + [guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($area)
try {
    foreach ($scenario in 'applied', 'post-start-readback-failure', 'applied-untested', 'post-start-readback-failure-untested',
        'applied-offline', 'post-start-readback-failure-offline', 'pre-drain-command-refused', 'pre-drain-stop-unverified') {
        $fixture = Join-Path $area $scenario
        $History = Join-Path $fixture 'history'
        $state = Join-Path $fixture 'bff'
        $launcherFolder = Join-Path $fixture 'launcher'
        $codexHome = Join-Path $fixture 'codex-home'
        foreach ($directory in $History, $state, $launcherFolder, $codexHome) { [void][IO.Directory]::CreateDirectory($directory) }
        $descriptor = Join-Path $fixture 'launch.json'
        $settingsPath = Join-Path $fixture 'settings.json'
        $launcher = Join-Path $launcherFolder 'launcher.json'
        $bridge = Join-Path $fixture 'bridge-version'
        $previous = @{ schema = 1; version = '0.173.0'; sha256 = 'a' * 64; release = '0.173.0-x86_64-pc-windows-msvc' }
        $target = @{ schema = 1; version = '0.174.0'; sha256 = 'b' * 64; release = '0.174.0-x86_64-pc-windows-msvc' }
        $qualification = @{ descriptorPath = $descriptor; desktopVersion = '26.1120.6357.0'; nativeSha256 = $previous.sha256; nativeVersion = $previous.version }
        $fromUntested = $scenario.EndsWith('-untested')
        $originalConfig = $qualification.Clone()
        if ($fromUntested) {
            $legacyPin = Get-LegacyAppServerPin
            $originalConfig.nativeSha256 = $legacyPin.sha256
            $originalConfig.nativeVersion = $legacyPin.version
        }
        $startup = @{ startup = @{ enabled = $false } }
        $failureExpected = $scenario.StartsWith('post-start-readback-failure')
        $offline = $scenario.EndsWith('-offline')
        $fixtureState = @{ selection = $previous; running = -not $offline; controller = $(if (-not $offline) { 'updated-bridge' }); boots = 0;
            stopped = [Collections.Generic.List[string]]::new(); failReadback = $failureExpected; stopRefused = $scenario -ceq 'pre-drain-command-refused'
            stopUnverified = $scenario -ceq 'pre-drain-stop-unverified' }
        Write-NewJson $launcher $originalConfig
        Write-NewJson $settingsPath @{ schema = 2 }
        Write-NewJson $descriptor @{ schema = 1 }
        [IO.File]::WriteAllText((Join-Path $state 'devices.json'), 'fixture-pairing')
        [IO.File]::WriteAllText($bridge, 'already-updated-bridge')
        $previousLauncher = Get-UpdateHash $launcher
        $outcome = $null
        $warnings = [Collections.Generic.List[string]]::new()
        try {
            $controller = if ($fixtureState.controller) { @{ hostInstance = $fixtureState.controller } }
            Invoke-InstalledAppServerUpdate @{ previous = $previous; pin = $target; previousUntested = $fromUntested } $qualification `
                $controller $startup (Join-Path $fixture 'installer.ps1') $History 3>&1 | ForEach-Object {
                    if ($_ -is [Management.Automation.WarningRecord]) { $warnings.Add($_.Message) }
                    else { $_ }
                }
        }
        catch { $outcome = $_.Exception.Message }
        Require ($fixtureState.running -and $fixtureState.controller) 'Bridge and App Server are not ready after the transaction.'
        Require (([IO.File]::ReadAllText($bridge)) -ceq 'already-updated-bridge') 'Native transaction changed the Bridge package.'
        Require ((Read-UpdatePairing $state) -ceq 'fixture-pairing') 'Permanent pairing changed.'
        if ($fixtureState.stopRefused) {
            Require ($outcome -ceq 'Fixture Bridge refused the stop.') "Unexpected result: $outcome"
            Require ($fixtureState.controller -ceq 'updated-bridge' -and $fixtureState.boots -eq 0 -and $fixtureState.stopped.Count -eq 0) 'Setup changed Bridge after a refused drain.'
            Require ($fixtureState.selection.version -ceq $previous.version -and (Get-UpdateHash $launcher) -ceq $previousLauncher) 'Setup changed App Server after a refused drain.'
            Require ((Test-Path (Join-Path $History 'restored.json')) -and -not (Test-Path (Join-Path $History 'completed.json'))) 'Setup did not verify the original owner after refusal.'
        } elseif ($fixtureState.stopUnverified) {
            Require ($outcome -ceq 'Fixture Bridge shutdown is unverified.') "Unexpected result: $outcome"
            Require ($fixtureState.controller -ceq 'updated-bridge' -and $fixtureState.boots -eq 0 -and $fixtureState.stopped.Count -eq 0) 'Setup replaced an unverified Bridge owner.'
            Require ($fixtureState.selection.version -ceq $previous.version -and (Get-UpdateHash $launcher) -ceq $previousLauncher) 'Setup changed App Server after unverified shutdown.'
            Require (-not (Get-ChildItem -LiteralPath $History -File)) 'Setup wrote a transaction receipt after unverified shutdown.'
        } elseif ($failureExpected) {
            Require ($outcome -like '*Fixture final App Server readback failed*') "Unexpected result: $outcome"
            $expectedStops = if ($offline) { 'fixture-boot-1' } else { 'updated-bridge,fixture-boot-1' }
            Require (($fixtureState.stopped -join ',') -ceq $expectedStops) 'Rollback did not drain the exact replacement.'
            Require ($fixtureState.selection.version -ceq $previous.version -and $fixtureState.boots -eq 2) 'The previous App Server did not restart.'
            Require ((Get-UpdateHash $launcher) -ceq $previousLauncher) 'The previous launcher did not restore.'
            Require ((Test-Path (Join-Path $History 'restored.json')) -and -not (Test-Path (Join-Path $History 'completed.json'))) 'Rollback was reported as success.'
        } else {
            Require (-not $outcome) "Unexpected result: $outcome"
            Require ($fixtureState.selection.version -ceq $target.version -and $fixtureState.boots -eq 1) 'The requested App Server did not start.'
            Require ((Read-UpdateJson $launcher 32768).nativeVersion -ceq $target.version) 'The launcher did not bind the requested App Server.'
            Require (Test-Path (Join-Path $History 'completed.json')) 'Missing successful readback record.'
        }
        if ($fixtureState.stopUnverified) {
            Require ($warnings.Count -eq 1 -and $warnings[0] -like 'Setup stopped before switching App Server packages.*') `
                'Setup reported an attempted rollback before any App Server package had switched.'
        } else {
            Require ($warnings.Count -eq 0) "Setup reported an unverified outcome after a verified transaction in ${scenario}: $($warnings -join ', ')."
        }
    }
    Write-Host 'App Server transaction verifies readiness and restores the previous executable and launcher after failed readback.'
}
finally {
    $resolved = (Resolve-Path -LiteralPath $area).Path
    if ((Split-Path -Parent $resolved) -cne ((Resolve-Path -LiteralPath $local).Path) -or
        (Split-Path -Leaf $resolved) -cnotmatch '^fixture-paired-transaction-[a-f0-9]{32}$') { throw 'Fixture cleanup escaped its owned area.' }
    Remove-Item -LiteralPath $resolved -Recurse -Force
}
