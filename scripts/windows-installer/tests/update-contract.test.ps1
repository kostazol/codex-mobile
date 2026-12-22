$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot '..\install.ps1')
. (Join-Path $PSScriptRoot '..\desktop.ps1')
. (Join-Path $PSScriptRoot '..\update.ps1')
$installedStopUpdateControllers = ${function:Stop-UpdateControllers}
$installedInvokeBridgeCli = ${function:Invoke-BridgeCli}

function Require($Condition, [string]$Message) { if (-not $Condition) { throw $Message } }
function Save-FixtureFile([string]$File, [string]$Contents) {
    [void][IO.Directory]::CreateDirectory((Split-Path -Parent $File))
    [IO.File]::WriteAllText($File, $Contents)
}

function Assert-FixtureLauncherEvidence([string]$File, [string]$Hash, [datetime]$Written) {
    Require ((Get-UpdateHash $File) -ceq $Hash -and [IO.File]::GetLastWriteTimeUtc($File) -eq $Written) `
        "Launcher evidence $(Split-Path -Leaf $File) did not retain its bytes and timestamp."
}

function Get-SharedDesktopQualification {
    $current = if ($untested) { $untested } elseif ($reconciliation -or $splitSelection) { $newPin } else { $oldPin }
    return @{ desktopVersion = $fixtureQualifiedVersion; nativeVersion = $current.version; nativeSha256 = $current.sha256
        untestedSelection = $untested; testedNativePin = $current }
}
function Read-ManagedAppServerSelection { return $mock.selected }
function Confirm-ManagedAppServerRunning($ProfileDirectory, $Selected) {
    Require ($mock.launcherLease -and $Selected.sha256 -ceq $newPin.sha256) 'The running App Server was verified outside the lease or against the wrong pin.'
    $mock.nativeChecks++
    if ($mock.runningMismatch) { throw 'Fixture running App Server did not match.' }
}
function Assert-WindowsRuntimePrerequisites {}
function Assert-OwnedBridge {}
function Assert-FreePort {
    Require (-not $mock.foreignListener) 'A different process owns the Bridge listener.'
}
function Read-InstalledSetupProfile { return $fixtureProfile }

function New-FixtureProcess([int]$Id, [string]$Path) {
    $result = [pscustomobject]@{ Id = $Id; Path = $Path; SessionId = 1; HasExited = $false }
    $result | Add-Member -MemberType ScriptMethod -Name Dispose -Value {}
    return $result
}

function Get-Process {
    [CmdletBinding()]
    param([int]$Id, [string[]]$Name)
    if ($Id -eq $PID) { return @{ SessionId = 1 } }
    Require ($Name.Count -eq 2) 'Unexpected process inventory in the isolated update.'
    if ($mock.controller) {
        New-FixtureProcess $mock.hostPid $bridgeImage
        if ($mock.backendPid) { New-FixtureProcess $mock.backendPid (Join-Path $runtime 'CodexMobile.Server.exe') }
    }
    if ($mock.supervisorAlive) { New-FixtureProcess $mock.supervisorPid $bridgeImage }
    if ($mock.replacementPid) { New-FixtureProcess $mock.replacementPid $bridgeImage }
    New-FixtureProcess 13003 (Join-Path $fixture 'other-profile\CodexMobileBridge.exe')
    if ($mock.extraWindow) { New-FixtureProcess 13004 $bridgeImage }
}

function Get-UpdateProcess([int]$ProcessId, [string]$Image) {
    $report = if ($ProcessId -in $mock.hostPid, $mock.supervisorPid) { $bridgeImage }
    elseif ($ProcessId -eq $mock.backendPid) { Join-Path $runtime 'CodexMobile.Server.exe' }
    Require ($report -and $Image -ceq $report) 'Setup opened an obsolete or unverified process.'
    $mock.inspected.Add($ProcessId)
    $result = New-FixtureProcess $ProcessId $Image
    $result | Add-Member -Force -MemberType ScriptProperty -Name HasExited -Value {
        if ($this.Id -eq $mock.hostPid) { return -not $mock.controller }
        if ($this.Id -eq $mock.supervisorPid) { return -not $mock.supervisorAlive }
        return $this.Id -ne $mock.backendPid
    }
    $result | Add-Member -MemberType ScriptProperty -Name ExitCode -Value { return $mock.stopExitCode }
    $result | Add-Member -MemberType ScriptMethod -Name WaitForExit -Value {
        return $this.HasExited
    }
    $result | Add-Member -MemberType ScriptMethod -Name Kill -Value {
        Require (($mock.closing -or $mock.staleBackendPid) -and -not $mock.backendPid -and -not $mock.replacementPid) 'Setup terminated a process before the exact Bridge was drained.'
        if ($mock.staleBackendPid) {
            Require (Test-Path -LiteralPath (Join-Path $state '.instance-recovery')) 'Setup terminated a stale controller without fencing backend acquisition.'
        }
        if ($this.Id -eq $mock.supervisorPid) { $mock.supervisorAlive = $false }
        elseif ($this.Id -eq $mock.hostPid) {
            Require (-not $mock.supervisorAlive) 'Setup left the supervisor able to relaunch the terminated tray.'
            $mock.controller = $null
            $mock.staleBackendPid = $null
        }
        else { throw 'Setup terminated a process outside the verified controller set.' }
        $mock.terminated.Add($this.Id)
    }
    return $result
}

function Test-UpdateProcessExited([int]$ProcessId) { return $ProcessId -ne $mock.backendPid }

function Invoke-BridgeCli([string[]]$Command, [switch]$AllowUnavailable, [switch]$AllowClosing, [switch]$AllowUnconfirmed) {
    if ($Command[0] -ceq '--expected-host') {
        Require ($Command[1] -ceq $mock.controller) 'Setup targeted an obsolete controller.'
    }
    switch ($Command[-1]) {
        'stop' {
            Require ($Command.Count -eq 5 -and $Command[0] -ceq '--expected-host') 'Setup did not bind the stop to the verified host.'
            if ($mock.failStop) { throw 'Fixture owner refused the stop.' }
            $mock.stop++
            if ($mock.closing) {
                Require $AllowClosing 'Setup did not allow a closing reply after finding a stopped backend.'
                return @{ error = 'bridge_closing' }
            }
            if ($mock.stopTimeout) {
                if ($scenario -cne 'bridge-stop-timeout-live') {
                    $mock.staleBackendPid = $mock.backendPid
                    $mock.backendPid = $null
                    [IO.File]::Delete((Join-Path $state 'instance.lock'))
                    [IO.File]::Delete((Join-Path $state 'admin.json'))
                    if ($scenario -ceq 'bridge-stop-timeout-replacement') { $mock.replacementPid = 13008 }
                    if ($scenario -ceq 'bridge-stop-timeout-listener') { $mock.foreignListener = $true }
                    if ($scenario -ceq 'bridge-stop-timeout-owner') {
                        Save-FixtureFile (Join-Path $state 'instance.lock') 'fixture foreign lease acquired during stop'
                    }
                }
                if ($AllowUnconfirmed) { return @{ operationId = $Command[3]; error = 'control_timeout_or_cancelled' } }
                throw "Bridge command '$($Command -join ' ')' failed (control_timeout_or_cancelled)."
            }
            $mock.backendPid = $null
            return
        }
        'quit' {
            Require ($Command.Count -eq 5 -and $Command[0] -ceq '--expected-host' -and -not $mock.backendPid) 'Setup quit without confirming backend shutdown.'
            $mock.quit++
            if ($mock.staleBackendPid) {
                $mock.closing = $true
                if ($AllowUnconfirmed) { return @{ operationId = $Command[3]; error = 'control_timeout_or_cancelled' } }
                throw "Bridge command '$($Command -join ' ')' failed (control_timeout_or_cancelled)."
            }
            if ($mock.closing) {
                Require $AllowClosing 'Setup did not allow the closing response from the exact drained tray.'
                return @{ error = 'bridge_closing' }
            }
            if ($mock.stallQuit) {
                $mock.closing = $true
                if ($scenario -ceq 'bridge-quit-replacement') { $mock.replacementPid = 13008 }
                return @{ status = @{ hostPid = $mock.hostPid; hostInstance = $mock.controller; backend = @{ phase = 'stopped'; processId = $null } } }
            }
            $mock.controller = $null
            $mock.supervisorAlive = $false
            return
        }
        'status' {}
        default { throw 'Unexpected installed command in isolated update.' }
    }
    if ($mock.controllerAppears) {
        if ($mock.unavailableReads -gt 0) {
            Require $AllowUnavailable 'The initial controller read did not allow Bridge to be offline.'
            $mock.unavailableReads--
            return
        }
        $mock.controllerAppears = $false
        $mock.controller = 'fixture-original'
    }
    if ($mock.controller) {
        if ($mock.recoverReads -gt 0) {
            $mock.recoverReads--
            return @{ status = @{ hostPid = $mock.hostPid; hostInstance = $mock.controller; backend = @{ phase = 'recovering'; processId = $null } } }
        }
        $reportedPid = if ($mock.backendPid) { $mock.backendPid } else { $mock.staleBackendPid }
        $phase = if (-not $reportedPid) { 'stopped' } elseif ($mock.waiting) { 'waitingForCodex' } else { 'ready' }
        if ($mock.staleBackendPid -and $scenario -ceq 'applied-stop-timeout-settles') { $mock.staleBackendPid = $null }
        return @{ status = @{ hostPid = $mock.hostPid; hostInstance = $mock.controller; backend = @{ phase = $phase; processId = $reportedPid } } }
    }
    if (-not $AllowUnavailable) { throw 'Fixture owner unavailable.' }
}

function Read-UpdateStartup {
    if ($mock.supervisorPid) {
        $supervision = if ($mock.supervisorAlive) {
            @{ state = 'protected'; supervisorPid = $mock.supervisorPid; hostPid = $mock.hostPid; hostInstance = $mock.controller }
        } else { @{ state = 'notRunning' } }
        return @{ startup = @{ enabled = $true; mode = 'logon'; autoRecovery = $true }; supervision = $supervision }
    }
    return @{ startup = @{ enabled = $false; mode = 'disabled'; autoRecovery = $false }; supervision = @{ state = 'notRunning' } }
}

function Read-UpdateBackend([string]$Route, [int]$BackendId) {
    $mock.storageChecks++
    if ($BackendId -eq $mock.staleBackendPid) {
        $mock.staleStorageReads++
        $null = Get-UpdateHash (Join-Path $state 'instance.lock')
    }
    Require ($Route -ceq 'storage' -and $BackendId -eq $mock.backendPid) 'An obsolete fixture backend was inspected.'
    if ($mock.failNewStorage -and $BackendId -eq 13005) { throw 'Fixture recovered backend storage was not verified.' }
    $unknown = if ($mock.waiting) { 3 } else { 0 }
    return @{ storage = @{
        journals = @{
            operations = @{ available = $true; counts = @{ hotUnknownRecords = $unknown } }
            branches = @{ available = $true; counts = @{ hotUnknownRecords = $unknown } }
        }
        queueClaims = @{ available = $true; counts = @{ originals = 1 } }
        uploads = @{ available = $true; counts = @{ incompleteTransfers = 1 } }
    } }
}

function Test-SetupAppServerStopped { return $mock.daemonStopped }

function Get-UpdateDaemon($Qualification, $PriorPin, [switch]$AllowStopped) {
    if ($mock.daemonStopped) {
        Require $AllowStopped 'The offline fixture demanded a running managed App Server.'
        return $null
    }
    if ($untested) {
        Require ($Qualification.nativeSha256 -ceq $untested.sha256) 'Bridge only checked the tested pin when identifying the running App Server.'
        Require ($PriorPin.sha256 -ceq $oldPin.sha256) 'Bridge did not account for the previously tested daemon remaining in use.'
        $mock.daemonChecks++
    }
    if ($splitSelection -and -not $PriorPin) { throw 'Fixture requires an exact running and selected match.' }
    $runningPin = if ($splitSelection) { $oldPin } elseif ($reconciliation) { $newPin } else { $oldPin }
    $result = [pscustomobject]@{ HasExited = $false; Id = 13000; StartTime = [datetime]'2026-12-03T00:00:00'
        Path = Get-TestedAppServerExecutable $runningPin }
    $result | Add-Member -MemberType ScriptMethod -Name Dispose -Value {}
    return $result
}

function Open-UpdateLauncherLease([switch]$KeepExisting) {
    if ($mock.launcherActive -and -not $KeepExisting) { throw 'Fixture launcher owns the active gateway.' }
    if ($KeepExisting) { Require ($retainFixture -and $launcherLock.CanRead) 'Setup retained an unverified launcher.' }
    $mock.launcherKept = [bool]$KeepExisting
    $mock.launcherLease = $true
    $result = [pscustomobject]@{}
    $result | Add-Member -MemberType ScriptMethod -Name Dispose -Value {}
    return $result
}

function Close-SetupPairingWindows {
    if ($mock.extraWindow -and $scenario -ceq 'pairing-window') {
        $mock.extraWindow = $false
        $mock.pairingWindowClosed = $true
    }
}

function Close-SetupUpdateBlockers([switch]$AppServerStopped) {
    Require ($AppServerStopped.IsPresent -eq $mock.daemonStopped) 'Setup reported the wrong managed daemon state before closing a launcher.'
    $mock.launcherChecks++
    if ($mock.launcherActive -and $scenario -in 'launcher-active', 'applied-launcher-updated-qualification') {
        $mock.launcherActive = $false
        $mock.launcherClosed = $true
    }
}

function Assert-UpdateIdle([string]$PackagedAppServerSha256, [string]$PayloadDirectory) {
    $mock.idleChecks++
    Require ($PayloadDirectory -ceq $payload) 'The idle check did not use the candidate Setup payload.'
    Require ([bool]$PackagedAppServerSha256 -eq $reconciliation) 'The idle check used the wrong App Server qualification.'
    if ($reconciliation) { Require ($PackagedAppServerSha256 -ceq $newPin.sha256) 'The idle preflight did not bind the exact packaged pin.' }
    Require ((Get-UpdateHash $launcherConfig) -ceq $priorLauncherHash) 'The idle check ran after modifying the live launcher qualification.'
    if ($reconciliation) { Require ($mock.nativeChecks -eq 1) 'The selected running App Server was not verified before the idle check.' }
    if ($untested) { Require ($mock.daemonChecks -eq 2) 'The untested running App Server was not verified before the idle check.' }
    if ($mock.busy) { throw 'Fixture native owner is active.' }
}

function Assert-RetainedUpdateBoundary($RetainedRuntime, [string]$PayloadDirectory, [switch]$IdentityOnly) {
    Require ($PayloadDirectory -ceq $payload -and $mock.launcherKept -and $mock.launcherActive) 'Setup checked a retained boundary without the exact candidate and launcher lease.'
    $expectedBoundPin = if ($reconciliation) { $newPin } else { $oldPin }
    Require ($RetainedRuntime.Daemon.Id -eq 13000 -and -not $RetainedRuntime.Daemon.HasExited -and
        $RetainedRuntime.Daemon.Path -ceq (Get-TestedAppServerExecutable $expectedBoundPin) -and
        $RetainedRuntime.Selection.sha256 -ceq $expectedBoundPin.sha256 -and
        $RetainedRuntime.Selection.version -ceq $expectedBoundPin.version) 'Setup did not bind the exact running App Server and its selection.'
    Require ($RetainedRuntime.LauncherInventory -ceq (Get-UpdateInventory $launcherFolder -Launcher) -and
        ($reconciliation -or (Get-UpdateHash $launcherConfig) -ceq $priorLauncherHash)) 'Setup did not bind the installed launcher inventory and qualification.'
    if ($IdentityOnly) {
        Require ($mock.stop -gt 0) 'Setup omitted the work check before draining the Bridge.'
        $mock.retainedIdentityChecks++
        return
    }
    $mock.retainedWorkChecks++
    if ($scenario -ceq 'bridge-retained-launcher-drift' -and $mock.retainedWorkChecks -eq 2) {
        throw 'Fixture retained App Server changed.'
    }
}

function Stop-UpdateControllers($Status, $Startup, [switch]$AppServerStopped, [string]$PackagedAppServerSha256,
    [ref]$StopAttempted, [ref]$QuitRequested, [string]$PayloadDirectory, $RetainedRuntime) {
    if ($mock.stallQuit -or $mock.stopTimeout -or $scenario -ceq 'applied-stale-backend-at-start') {
        & $installedStopUpdateControllers @PSBoundParameters
        return
    }
    if ($scenario -in 'applied-controller-appears', 'applied-stale-owner-with-idle-tray', 'applied-backend-recovered',
        'applied-backend-stopped', 'applied-retained-launcher-busy', 'applied-retained-launcher-reconcile-busy', 'bridge-retained-launcher-drift', 'rollback-retained-launcher', 'rollback-retained-launcher-reconcile',
        'bridge-tray-changed', 'bridge-storage-refused', 'bridge-stop-refused') {
        if ($scenario -ceq 'bridge-tray-changed') {
            $mock.controller = 'fixture-other-controller'
            $mock.hostPid = 13006
        } elseif ($scenario -ceq 'applied-backend-stopped') { $mock.backendPid = $null }
        elseif ($scenario -in 'applied-backend-recovered', 'bridge-storage-refused', 'bridge-stop-refused') {
            $mock.backendPid = 13005
            $mock.recoverReads = 1
        }
        & $installedStopUpdateControllers @PSBoundParameters
        return
    }
    Require ($Status.hostInstance -ceq $mock.controller) 'Stopping a different fixture controller.'
    if ($StopAttempted) { $StopAttempted.Value = $true }
    if ($mock.boot -eq 0) {
        if ($RetainedRuntime) {
            Assert-RetainedUpdateBoundary $RetainedRuntime -PayloadDirectory $PayloadDirectory
        } elseif ($Status.backend.processId -and -not $AppServerStopped) {
            Assert-UpdateIdle -PackagedAppServerSha256 $PackagedAppServerSha256 -PayloadDirectory $PayloadDirectory
        }
    } elseif ($reconciliation) {
        $stagedPin = Read-UpdateJson $launcherConfig 32768
        Require (-not $PackagedAppServerSha256 -and $stagedPin.nativeSha256 -ceq $newPin.sha256) 'Rollback did not use the installed qualified candidate for its idle check.'
    }
    $mock.stop++
    $mock.controller = $null
}

function Backup-UpdateState {
    if ($mock.stopTimeout -or $scenario -ceq 'applied-stale-backend-at-start') {
        Require (-not $mock.controller -and -not $mock.backendPid) 'Setup backed up the profile before verifying that Bridge exited.'
    }
    $directory = Join-Path $state '.backups\923731fc-84ce-4637-81c3-74d54cea46fe'
    [void][IO.Directory]::CreateDirectory((Join-Path $directory 'data'))
    Copy-Item -LiteralPath (Join-Path $state 'devices.json') -Destination (Join-Path $directory 'data\devices.json')
    return $directory
}

function Start-UpdatedBridge($Startup, [string]$PreviousHost, [ref]$StartedHost, [switch]$AllowWaitingForAppServer) {
    if ($mock.stopTimeout -or $scenario -ceq 'applied-stale-backend-at-start') {
        Require (-not $mock.controller -and -not (Test-Path -LiteralPath (Join-Path $state '.instance-recovery'))) 'Setup started the candidate before releasing the stale controller and its recovery fence.'
    }
    $mock.boot++
    $mock.controller = 'fixture-boot-' + $mock.boot
    $mock.supervisorAlive = [bool]$Startup.startup.enabled
    if ($StartedHost) { $StartedHost.Value = $mock.controller }
    if ($mock.fail -and $mock.boot -eq 1) {
        if ($scenario -ceq 'rollback-retained-launcher') { $mock.backendPid = 13005 }
        throw 'Fixture candidate readiness failed.'
    }
    if ($mock.waiting) { Require $AllowWaitingForAppServer 'A Bridge-only update required a ready App Server after verifying it was stopped.' }
    else { $mock.daemonStopped = $false }
    $phase = if ($mock.waiting) { 'waitingForCodex' } else { 'ready' }
    return @{ hostInstance = $mock.controller; backend = @{ phase = $phase } }
}

$repo = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..\..\..')).Path
$area = Join-Path $repo ('.local\installer-update-test-' + [guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($area)

try {
    foreach ($scenario in 'applied-retained-launcher', 'applied-launcher-updated-qualification', 'rollback-retained-launcher',
        'applied-retained-launcher-busy', 'applied-retained-launcher-reconcile-busy', 'rollback-retained-launcher-reconcile', 'bridge-retained-launcher-drift', 'recovery-retained-launcher', 'recovery-retained-launcher-offline',
        'recovery-retained-launcher-untested', 'recovery-retained-launcher-drift',
        'applied', 'applied-stop-timeout-settles', 'applied-stop-timeout-stale', 'applied-stale-backend-at-start',
        'bridge-stop-timeout-live', 'bridge-stop-timeout-exit-error', 'bridge-stop-timeout-replacement',
        'bridge-stop-timeout-owner', 'bridge-stop-timeout-listener',
        'applied-newer-baseline', 'applied-reconciled', 'applied-reconciled-same-release', 'applied-untested', 'applied-older-untested', 'applied-tested-selection-split',
        'applied-offline', 'applied-waiting-source', 'applied-controller-appears', 'applied-stale-owner-records',
        'applied-stale-owner-with-idle-tray', 'applied-reused-owner-pid',
        'applied-quit-stalled', 'applied-quit-already-closing', 'bridge-quit-replacement',
        'applied-backend-recovered', 'applied-backend-stopped', 'bridge-tray-changed', 'bridge-storage-refused', 'bridge-stop-refused',
        'bridge-snapshot-owner', 'bridge-live-owner-record', 'bridge-mixed-owner-pid', 'bridge-recovery-guard-present', 'bridge-invalid-admin-token',
        'busy', 'rollback', 'downgrade', 'pairing-window', 'unknown-bridge-window', 'launcher-active', 'unknown-launcher', 'launcher-status-oversized',
        'reconcile-busy', 'reconcile-running-mismatch', 'reconcile-selection-changed', 'reconcile-rollback',
        'recovery-app-moved', 'recovery-runtime-moved', 'recovery-candidate-partial', 'recovery-candidate-complete',
        'recovery-launcher-moved', 'recovery-launcher-candidate', 'recovery-launcher-reconciled', 'recovery-launcher-untested',
        'recovery-launcher-offline', 'recovery-launcher-deferred',
        'recovery-active-owner', 'recovery-inventory-drift') {
        $retainFixture = $scenario -like '*-retained-launcher*'
        $fixture = Join-Path $area $scenario
        $installPath = Join-Path $fixture 'Windows'
        $payload = Join-Path $fixture 'payload'
        $state = Join-Path $installPath 'bff'
        $codexHome = Join-Path $fixture 'codex-home'
        $settingsPath = Join-Path $installPath 'bridge.settings.json'
        $descriptor = Join-Path $installPath 'launch.json'
        $launcherFolder = Join-Path $installPath 'shared-launcher'
        $startupFolder = Join-Path $fixture 'Startup'
        [void][IO.Directory]::CreateDirectory($startupFolder)
        $nativeExecutable = Join-Path $fixture 'codex.exe'
        $oldApp = Join-Path $installPath 'app\CodexMobileBridge.exe'
        $oldServer = Join-Path $installPath 'runtime\CodexMobile.Server.exe'
        $oldLauncher = Join-Path $launcherFolder 'SharedDesktopLauncher.exe'
        $launcherConfig = Join-Path $launcherFolder 'launcher.json'
        $oldConfig = Join-Path $installPath 'runtime\appsettings.json'
        $phone = Join-Path $state 'devices.json'
        Save-FixtureFile $oldApp 'fixture old app'
        $cli = Join-Path $installPath 'app\CodexMobileBridge.Cli.exe'
        Save-FixtureFile $cli 'fixture old CLI'
        Save-FixtureFile $oldServer 'fixture old runtime'
        Save-FixtureFile $oldConfig '{"Bff":{"Native":{"AccountMode":"local-codex-lb"}}}'
        Save-FixtureFile $settingsPath 'fixture saved settings'
        Save-FixtureFile $descriptor 'fixture saved launch'
        Save-FixtureFile $oldLauncher 'fixture old launcher'
        foreach ($component in $oldApp, $cli, $oldServer, $oldLauncher) {
            Save-FixtureFile ([IO.Path]::ChangeExtension($component, '.dll')) 'fixture assembly'
            Save-FixtureFile ([IO.Path]::ChangeExtension($component, '.runtimeconfig.json')) '{}'
        }
        $fixtureQualifiedVersion = '26.1204.1000.0'
        $priorDesktopVersion = if ($retainFixture) { $fixtureQualifiedVersion }
            elseif ($scenario -ceq 'applied-newer-baseline') { '26.1205.1000.0' }
            else { '26.1203.1000.0' }
        $reconciliation = $scenario.StartsWith('applied-reconciled') -or $scenario.StartsWith('reconcile-') -or $scenario -ceq 'recovery-launcher-reconciled' -or $scenario -like '*-retained-launcher-reconcile*'
        $splitSelection = $scenario.EndsWith('-split')
        $sameRelease = $scenario -ceq 'applied-reconciled-same-release'
        $oldPin = @{ schema = 1; version = '0.173.0'; sha256 = 'a' * 64 }
        $untested = if ($scenario.EndsWith('-untested')) {
            @{ version = $(if ($scenario -ceq 'applied-older-untested') { '0.172.1' } else { '0.175.0' }); sha256 = 'c' * 64; binary = $nativeExecutable }
        }
        $newPin = if ($reconciliation -or $untested -or $splitSelection) { @{ schema = 1; version = '0.174.0'; sha256 = 'b' * 64 } }
        $installedPackagePin = if ($sameRelease) { $newPin } else { $oldPin }
        Save-FixtureFile (Join-Path $installPath 'app\app-server-compatibility.json') ($installedPackagePin | ConvertTo-Json -Compress)
        $fixtureLauncher = [ordered]@{
            descriptorPath = $descriptor; desktopVersion = $priorDesktopVersion; nativeSha256 = $oldPin.sha256
            nativeVersion = $oldPin.version; additionalSetting = @{ retained = $true }
        }
        if ($scenario -ceq 'recovery-launcher-reconciled') { $fixtureLauncher.Remove('nativeVersion') }
        Save-FixtureFile $launcherConfig ($fixtureLauncher | ConvertTo-Json -Compress)
        $priorLauncherHash = Get-UpdateHash $launcherConfig
        $legacyStatus = Join-Path $launcherFolder 'status.json'
        $desktopOwner = Join-Path $installPath 'desktop-owner.json'
        $statusContents = if ($scenario -ceq 'launcher-status-oversized') { 'x' * 32769 }
            else { '{"time":"2026-12-03T00:05:00Z","status":{"phase":"connected","desktopPid":14001}}' }
        Save-FixtureFile $legacyStatus $statusContents
        Save-FixtureFile $desktopOwner '{"time":"2026-12-03T00:05:00Z","status":{"desktopPid":14001,"startedAtUtc":"2026-12-03T00:04:00Z","sessionId":1}}'
        $evidenceWritten = [datetime]::SpecifyKind([datetime]'2026-12-03T00:05:00', [DateTimeKind]::Utc)
        [IO.File]::SetLastWriteTimeUtc($legacyStatus, $evidenceWritten)
        [IO.File]::SetLastWriteTimeUtc($desktopOwner, $evidenceWritten)
        $statusHash = Get-UpdateHash $legacyStatus
        $ownerHash = Get-UpdateHash $desktopOwner
        Save-FixtureFile $phone '{"serverId":"test-server","accountEpoch":"test-epoch","devices":[{"id":"test-device","refreshHash":"fixture-hash","revoked":false}]}'
        Save-FixtureFile (Join-Path $payload 'app\CodexMobileBridge.exe') 'fixture new app'
        Save-FixtureFile (Join-Path $payload 'app\CodexMobileBridge.Cli.exe') 'fixture new CLI'
        Save-FixtureFile (Join-Path $payload 'runtime\CodexMobile.Server.exe') 'fixture new runtime'
        Save-FixtureFile (Join-Path $payload 'runtime\appsettings.json') '{}'
        $payloadLauncher = if ($retainFixture -or $scenario -ceq 'applied-launcher-updated-qualification') { 'fixture old launcher' } else { 'fixture new launcher' }
        $candidateLauncher = Join-Path $payload 'shared-launcher\SharedDesktopLauncher.exe'
        Save-FixtureFile $candidateLauncher $payloadLauncher
        if ($payloadLauncher -ceq 'fixture old launcher') {
            foreach ($extension in '.dll', '.runtimeconfig.json') {
                Copy-Item -LiteralPath ([IO.Path]::ChangeExtension($oldLauncher, $extension)) -Destination ([IO.Path]::ChangeExtension($candidateLauncher, $extension))
            }
        }
        $candidatePackagePin = if ($newPin) { $newPin } else { $oldPin }
        Save-FixtureFile (Join-Path $payload 'app\app-server-compatibility.json') ($candidatePackagePin | ConvertTo-Json -Compress)
        Save-FixtureFile (Join-Path $payload 'app\bridge-release.version') '0.12.0-preview.2'
        if ($scenario -like 'applied*') { Save-FixtureFile (Join-Path $installPath 'app\bridge-release.version') '0.12.0-preview.1' }
        if ($sameRelease) {
            Save-FixtureFile (Join-Path $installPath 'app\bridge-release.version') '0.12.0-preview.2'
            foreach ($component in 'app', 'runtime', 'shared-launcher') {
                foreach ($file in Get-ChildItem -LiteralPath (Join-Path $installPath $component) -File) {
                    if ($file.Name -cnotin 'launcher.json', 'status.json', 'appsettings.json') {
                        Copy-Item -LiteralPath $file.FullName -Destination (Join-Path $payload $component) -Force
                    }
                }
            }
        }
        if ($scenario -eq 'downgrade') { Save-FixtureFile (Join-Path $installPath 'app\bridge-release.version') '0.12.0' }
        $saved = @($oldConfig, $settingsPath, $descriptor, $phone)
        $savedHashes = @($saved | ForEach-Object { Get-UpdateHash $_ }) -join ';'
        $idleTray = $scenario -ceq 'applied-stale-owner-with-idle-tray'
        $reusedPid = $scenario -ceq 'applied-reused-owner-pid'
        $mixedOwner = $scenario -ceq 'bridge-mixed-owner-pid'
        $withOwnerRecords = $idleTray -or $reusedPid -or $mixedOwner -or $scenario -in 'applied-stale-owner-records',
            'bridge-snapshot-owner', 'bridge-live-owner-record', 'bridge-recovery-guard-present', 'bridge-invalid-admin-token'
        $offline = ($withOwnerRecords -and -not $idleTray) -or $scenario -in 'applied-offline', 'recovery-launcher-offline',
            'recovery-launcher-deferred', 'recovery-retained-launcher-offline'
        if ($withOwnerRecords) {
            $recordedPid = if ($scenario -ceq 'bridge-live-owner-record' -or $reusedPid -or $mixedOwner) { $PID } else { [int]::MaxValue }
            $leaseRecord = if ($scenario -ceq 'bridge-snapshot-owner') {
                @{ pid = $recordedPid; kind = 'snapshot'; snapshotId = 'c88bee88-d248-4ab1-9895-9773ebefd417' }
            } else { @{ pid = $recordedPid; port = 18731; leaseId = '22396936-71c3-4ba2-96aa-70a474e62ccb' } }
            $adminRecord = @{ pid = $recordedPid; port = 18731; token = ('c' * 64) }
            if ($scenario -ceq 'bridge-invalid-admin-token') { $adminRecord.token = @($adminRecord.token) }
            $ownerFiles = [ordered]@{
                'instance.lock' = $leaseRecord | ConvertTo-Json -Compress
                'admin.json' = $adminRecord | ConvertTo-Json -Compress
            }
            if ($scenario -ceq 'bridge-recovery-guard-present') { $ownerFiles['.instance-recovery\fixture'] = 'another recovery is in progress' }
            $recordedBeforeProcess = $null
            if ($reusedPid -or $mixedOwner) {
                $currentProcess = [Diagnostics.Process]::GetCurrentProcess()
                try { $recordedBeforeProcess = $currentProcess.StartTime.ToUniversalTime().AddDays(-1) }
                finally { $currentProcess.Dispose() }
            }
            $ownerHashes = @{}
            foreach ($entry in $ownerFiles.GetEnumerator()) {
                $ownerFile = Join-Path $state $entry.Key
                Save-FixtureFile $ownerFile $entry.Value
                if ($reusedPid -or ($mixedOwner -and $entry.Key -ceq 'admin.json')) {
                    [IO.File]::SetCreationTimeUtc($ownerFile, $recordedBeforeProcess)
                    [IO.File]::SetLastWriteTimeUtc($ownerFile, $recordedBeforeProcess)
                }
                $ownerHashes[$entry.Key] = Get-UpdateHash $ownerFile
            }
        }
        $deferred = $scenario -ceq 'recovery-launcher-deferred'
        $controllerAppears = $scenario -ceq 'applied-controller-appears'
        $stallQuit = $scenario -in 'applied-quit-stalled', 'applied-quit-already-closing', 'bridge-quit-replacement'
        $alreadyClosing = $scenario -ceq 'applied-quit-already-closing'
        $supervisorPid = if ($scenario -in 'applied-quit-stalled', 'applied-stop-timeout-stale',
            'applied-stale-backend-at-start', 'applied-retained-launcher-busy', 'applied-retained-launcher-reconcile-busy', 'bridge-retained-launcher-drift') { 13007 }
        if ($supervisorPid) {
            $scope = (Get-UpdateTextDigest ([IO.Path]::GetFullPath($state).TrimEnd('\').ToUpperInvariant())).ToLowerInvariant()
            $startupShortcut = Join-Path $startupFolder "CodexMobileBridge-$scope.lnk"
            Save-FixtureFile $startupShortcut 'fixture startup registration'
            $saved += $startupShortcut
            $savedHashes = @($saved | ForEach-Object { Get-UpdateHash $_ }) -join ';'
        }
        $staleAtStart = $scenario -ceq 'applied-stale-backend-at-start'
        $stopTimeout = $scenario -match '^(applied|bridge)-stop-timeout-'
        if ($stopTimeout) {
            Save-FixtureFile (Join-Path $state 'instance.lock') 'fixture owned lease'
            Save-FixtureFile (Join-Path $state 'admin.json') 'fixture owned admin record'
        }
        $mock = @{ controller = $(if (-not $offline -and -not $controllerAppears) { 'fixture-original' }); hostPid = 13001
            backendPid = $(if (-not $idleTray -and -not $alreadyClosing -and -not $staleAtStart) { 13002 }); stop = 0; quit = 0; boot = 0
            staleBackendPid = $(if ($staleAtStart) { 13002 }); stopTimeout = $stopTimeout; staleStorageReads = 0
            stopExitCode = [int]($scenario -ceq 'bridge-stop-timeout-exit-error')
            stallQuit = $stallQuit; closing = $alreadyClosing; supervisorPid = $supervisorPid; supervisorAlive = [bool]$supervisorPid
            terminated = [Collections.Generic.List[int]]::new()
            controllerAppears = $controllerAppears; unavailableReads = [int]$controllerAppears
            inspected = [Collections.Generic.List[int]]::new(); recoverReads = 0
            failNewStorage = $scenario -ceq 'bridge-storage-refused'; failStop = $scenario -ceq 'bridge-stop-refused'
            busy = $scenario -in 'busy', 'reconcile-busy', 'applied-retained-launcher-busy', 'applied-retained-launcher-reconcile-busy', 'bridge-retained-launcher-drift', 'rollback-retained-launcher', 'rollback-retained-launcher-reconcile'
            fail = $scenario -in 'rollback', 'reconcile-rollback', 'rollback-retained-launcher', 'rollback-retained-launcher-reconcile'
            extraWindow = $scenario -in 'pairing-window', 'unknown-bridge-window'
            launcherActive = $retainFixture -or $scenario -in 'launcher-active', 'unknown-launcher', 'applied-launcher-updated-qualification'
            launcherLease = $false; launcherChecks = 0; launcherKept = $false
            daemonStopped = $offline -or $scenario -eq 'applied-waiting-source'; waiting = $scenario -eq 'applied-waiting-source'
            runningMismatch = $scenario -eq 'reconcile-running-mismatch'; nativeChecks = 0; daemonChecks = 0; idleChecks = 0; storageChecks = 0
            retainedWorkChecks = 0; retainedIdentityChecks = 0
            selected = $(if ($untested) { $untested } elseif (-not $newPin -or $scenario -eq 'reconcile-selection-changed') {
                $oldPin + @{ binary = Get-TestedAppServerExecutable $oldPin }
            } else { $newPin }) }
        $installed = @{ nativePairing = $true; settings = @{
            schema = 2; protectedStateDirectory = $state; port = 18731; protectedPort = 18731; mobileListener = $null
            nativeObservationMode = 'shared'; nativeEnabled = $true; startDaemon = $true
        } }
        $fixtureProfile = $installed
        if ($scenario.StartsWith('recovery-')) {
            $history = Join-Path $installPath ('update-' + [guid]::NewGuid().ToString('N'))
            $next = Join-Path $history 'candidate'
            $prior = Join-Path $history 'previous'
            [void][IO.Directory]::CreateDirectory($next)
            [void][IO.Directory]::CreateDirectory($prior)
            Copy-Item -LiteralPath (Join-Path $payload 'app') -Destination $next -Recurse
            Copy-Item -LiteralPath (Join-Path $payload 'runtime') -Destination $next -Recurse
            Copy-Item -LiteralPath $oldConfig -Destination (Join-Path $next 'runtime\appsettings.json') -Force
            $backup = Backup-UpdateState
            $expectedOld = Read-UpdatePairing $state
            $transition = @{
                schema = 2; release = '0.12.0-preview.2'; oldHost = '85057fb8-bc60-4107-8f78-96d2b71aa7ff'; backup = Split-Path -Leaf $backup
                settingsHash = Get-UpdateHash $settingsPath; descriptorHash = Get-UpdateHash $descriptor
                startup = (Read-UpdateStartup).startup; startupShortcutHash = $null; pairingDigest = Get-UpdateTextDigest $expectedOld
                app = @{
                    previous = Get-UpdateTextDigest (Get-UpdateInventory (Join-Path $installPath 'app'))
                    candidate = Get-UpdateTextDigest (Get-UpdateInventory (Join-Path $next 'app'))
                }
                runtime = @{
                    previous = Get-UpdateTextDigest (Get-UpdateInventory (Join-Path $installPath 'runtime'))
                    candidate = Get-UpdateTextDigest (Get-UpdateInventory (Join-Path $next 'runtime'))
                }
            }
            if ($scenario.StartsWith('recovery-launcher-')) {
                Copy-Item -LiteralPath (Join-Path $payload 'shared-launcher') -Destination $next -Recurse
                $candidateQualification = Read-UpdateJson $launcherConfig 32768
                $candidateQualification.desktopVersion = $fixtureQualifiedVersion
                if ($reconciliation) {
                    $candidateQualification.nativeSha256 = $newPin.sha256
                    $candidateQualification | Add-Member -NotePropertyName nativeVersion -NotePropertyValue $newPin.version -Force
                }
                Save-FixtureFile (Join-Path $next 'shared-launcher\launcher.json') ($candidateQualification | ConvertTo-Json -Compress)
                $transition.schema = if ($offline) { 4 } else { 3 }
                if ($offline) { $transition.oldHost = $null }
                $transition.deferredStart = $deferred
                $transition.launcher = @{
                    previous = Get-UpdateTextDigest (Get-UpdateInventory $launcherFolder -Launcher)
                    candidate = Get-UpdateTextDigest (Get-UpdateInventory (Join-Path $next 'shared-launcher') -Launcher)
                }
            }
            if ($retainFixture) {
                $transition.schema = 5
                if ($offline) { $transition.oldHost = $null }
                $transition.launcher = @{ retained = Get-UpdateTextDigest (Get-UpdateInventory $launcherFolder -Launcher) }
            }
            Write-UpdateTransition $history $transition
            [IO.Directory]::Move((Join-Path $installPath 'app'), (Join-Path $prior 'app'))
            if ($scenario -ne 'recovery-app-moved') { [IO.Directory]::Move((Join-Path $installPath 'runtime'), (Join-Path $prior 'runtime')) }
            if ($transition.schema -eq 3) { [IO.Directory]::Move($launcherFolder, (Join-Path $prior 'shared-launcher')) }
            if ($scenario -in 'recovery-candidate-partial', 'recovery-candidate-complete', 'recovery-active-owner', 'recovery-launcher-candidate', 'recovery-launcher-reconciled', 'recovery-launcher-untested') {
                [IO.Directory]::Move((Join-Path $next 'app'), (Join-Path $installPath 'app'))
            }
            if ($scenario -in 'recovery-candidate-complete', 'recovery-active-owner', 'recovery-launcher-candidate', 'recovery-launcher-reconciled', 'recovery-launcher-untested') {
                [IO.Directory]::Move((Join-Path $next 'runtime'), (Join-Path $installPath 'runtime'))
            }
            if ($scenario -in 'recovery-launcher-candidate', 'recovery-launcher-reconciled', 'recovery-launcher-untested') {
                [IO.Directory]::Move((Join-Path $next 'shared-launcher'), $launcherFolder)
                Save-FixtureFile (Join-Path $launcherFolder 'preflight-status.json') 'fixture preflight after interruption'
                Save-FixtureFile $legacyStatus '{"time":"2026-12-03T00:06:00Z","status":{"phase":"connected","desktopPid":14002}}'
            }
            if ($scenario -ne 'recovery-active-owner') { $mock.controller = $null }
            if ($scenario -eq 'recovery-inventory-drift') { Save-FixtureFile (Join-Path $prior 'runtime\CodexMobile.Server.exe') 'fixture different runtime' }
            if ($scenario -ceq 'recovery-retained-launcher-drift') {
                Save-FixtureFile $oldLauncher 'fixture different launcher'
            }
            $failure = $null
            $launcherLock = if ($retainFixture) { [IO.File]::OpenRead($oldLauncher) }
            try { $recovered = Restore-InterruptedBridgeUpdate $newPin }
            catch { $failure = $_.Exception.Message }
            finally { if ($launcherLock) { $launcherLock.Dispose() } }
            Assert-FixtureLauncherEvidence $desktopOwner $ownerHash $evidenceWritten
            if ($retainFixture) {
                Require ($mock.launcherActive -and $mock.launcherChecks -eq 0) 'Recovery disturbed the retained launcher.'
            }
            if ($scenario -in 'recovery-active-owner', 'recovery-inventory-drift', 'recovery-retained-launcher-drift') {
                Require ($failure -and $mock.boot -eq 0 -and $mock.stop -eq 0) 'Recovery mutated an unmatched or active fixture.'
                if ($scenario -in 'recovery-inventory-drift', 'recovery-retained-launcher-drift') {
                    Require (-not (Test-Path -LiteralPath $oldApp) -and -not (Test-Path -LiteralPath $oldServer)) 'Recovery moved files after a digest mismatch.'
                } else {
                    Require ([IO.File]::ReadAllText($oldApp) -ceq 'fixture new app') 'Recovery replaced a running candidate.'
                }
            } else {
                Require ($recovered -and -not $failure -and $mock.boot -eq [int](-not $deferred) -and $mock.stop -eq 0) "Interrupted package did not recover: $failure"
                if ($retainFixture) { Require $mock.launcherKept 'Recovery did not take the retained launcher lease.' }
                Require (([IO.File]::ReadAllText($oldApp) -ceq 'fixture old app') -and ([IO.File]::ReadAllText($oldServer) -ceq 'fixture old runtime')) 'Recovery did not restore both old components.'
                Require ([IO.File]::ReadAllText($oldLauncher) -ceq 'fixture old launcher') 'Recovery did not preserve the old launcher.'
                Require ((Get-UpdateHash $launcherConfig) -ceq $priorLauncherHash) 'Recovery changed the previous Desktop qualification or launcher configuration.'
                Assert-FixtureLauncherEvidence $legacyStatus $statusHash $evidenceWritten
                Require ((@($saved | ForEach-Object { Get-UpdateHash $_ }) -join ';') -ceq $savedHashes) 'Recovery changed the device or saved settings.'
                if ($reconciliation) { Require ($mock.nativeChecks -eq 2) 'Recovery did not verify the already selected App Server before and after restoring the old Bridge.' }
                if ($untested) { Require ($mock.daemonChecks -eq 3) 'Recovery did not verify the untested App Server before and after restoring the old Bridge.' }
                Require (-not (Restore-InterruptedBridgeUpdate)) 'Recovery replayed a completed transition.'
            }
            Write-Host "PASS isolated update $scenario"
            continue
        }
        $failure = $null
        $warnings = @()
        $launcherLock = if ($retainFixture) { [IO.File]::OpenRead($oldLauncher) }
        try {
            Invoke-InstalledBridgeUpdate $installed $payload -NativePin $newPin `
                3>&1 | ForEach-Object { if ($_ -is [Management.Automation.WarningRecord]) { $warnings += $_.Message } else { $_ } }
        }
        catch { $failure = $_.Exception.Message }
        finally { if ($launcherLock) { $launcherLock.Dispose() } }
        if ($retainFixture) {
            Require ($mock.launcherActive -and $mock.launcherChecks -eq 0) 'Bridge Setup disturbed a running launcher whose package and configuration matched.'
        }
        Require ((@($saved | ForEach-Object { Get-UpdateHash $_ }) -join ';') -ceq $savedHashes) "Preservation failed in $scenario."
        Assert-FixtureLauncherEvidence $legacyStatus $statusHash $evidenceWritten
        Assert-FixtureLauncherEvidence $desktopOwner $ownerHash $evidenceWritten
        Require (-not (Test-Path -LiteralPath (Join-Path $launcherFolder 'desktop-owner.json'))) 'The stable owner receipt moved into the launcher package.'
        if ($scenario -like 'applied*' -or $scenario -in 'pairing-window', 'launcher-active') {
            Require (-not $failure -and $mock.stop -eq [int](-not $offline -and -not $staleAtStart) -and $mock.boot -eq 1) "Apply did not complete: $failure"
            if ($stopTimeout -or $staleAtStart) {
                Require ($mock.staleStorageReads -eq 0 -and $warnings.Count -eq 0) 'Setup diagnosed an exited backend or reported an unverified rollback.'
                Require ($mock.quit -le 1) 'Setup issued duplicate quit commands.'
                $expectedTermination = if ($scenario -cne 'applied-stop-timeout-settles') { '13007,13001' } else { '' }
                Require (($mock.terminated -join ',') -ceq $expectedTermination) 'Setup terminated a process outside the verified drained controller sequence.'
                Require (-not (Test-Path -LiteralPath (Join-Path $state '.instance-recovery'))) 'Setup left its fallback fence behind.'
            }
            if ($controllerAppears) {
                Require (($mock.inspected -join ',') -ceq '13001,13002') 'Setup did not drain the verified Bridge that appeared after the first status read.'
            }
            if ($withOwnerRecords) {
                if ($idleTray) { Require (($mock.inspected -join ',') -ceq '13001') 'Setup did not stop the verified idle tray before archiving.' }
                $archives = @(Get-ChildItem -LiteralPath (Join-Path $state '.backups') -Filter 'setup-owner-*' -Directory)
                Require ($archives.Count -eq 1) 'Setup did not keep a single archive for the verified stale Bridge records.'
                foreach ($entry in $ownerFiles.GetEnumerator()) {
                    Require (-not (Test-Path -LiteralPath (Join-Path $state $entry.Key))) "The old $($entry.Key) still blocks Bridge startup."
                    Require ((Get-UpdateHash (Join-Path $archives[0].FullName $entry.Key)) -ceq $ownerHashes[$entry.Key]) "Setup did not preserve the old $($entry.Key) in the archive."
                }
            }
            if ($scenario -ceq 'applied-backend-recovered') {
                Require (($mock.inspected -join ',') -ceq '13001,13005') 'Setup did not stop the freshly verified replacement backend.'
            }
            if ($scenario -ceq 'applied-backend-stopped') {
                Require (($mock.inspected -join ',') -ceq '13001') 'Setup opened an exited backend while draining its tray.'
            }
            if ($scenario -in 'applied-retained-launcher-busy', 'applied-retained-launcher-reconcile-busy') {
                Require ($mock.idleChecks -eq 0 -and $mock.storageChecks -ge 2 -and $mock.retainedWorkChecks -ge 2 -and
                    $mock.retainedIdentityChecks -ge 2) 'The retained update must verify Bridge storage and keep the verified native owner running.'
                Require ($mock.busy -and $mock.quit -eq 1 -and $mock.supervisorAlive -and $mock.terminated.Count -eq 0) 'Setup did not drain and restart the supervised Bridge while native work continued.'
            }
            if ($stallQuit) {
                $expectedTermination = if ($supervisorPid) { '13007,13001' } else { '13001' }
                Require (($mock.terminated -join ',') -ceq $expectedTermination) 'Setup did not limit fallback to the verified closing controllers in safe order.'
            }
            if ($scenario -ceq 'pairing-window') { Require $mock.pairingWindowClosed 'The owned Add phone window was not closed.' }
            if ($scenario -in 'launcher-active', 'applied-launcher-updated-qualification') {
                Require $mock.launcherClosed 'The changed shared launcher was not closed.'
            }
            $packageLabel = if ($sameRelease) { 'old' } else { 'new' }
            Require (([IO.File]::ReadAllText($oldApp) -ceq "fixture $packageLabel app") -and
                ([IO.File]::ReadAllText($oldServer) -ceq "fixture $packageLabel runtime")) 'The new package did not install the verified Bridge components.'
            $expectedLauncher = if ($sameRelease) { 'fixture old launcher' } else { $payloadLauncher }
            Require ([IO.File]::ReadAllText($oldLauncher) -ceq $expectedLauncher) 'The updated Bridge has the wrong launcher package.'
            $installedQualification = Read-UpdateJson $launcherConfig 32768
            $expectedDesktopVersion = if ($scenario -ceq 'applied-newer-baseline') { $priorDesktopVersion } else { $fixtureQualifiedVersion }
            $expectedPin = if ($reconciliation) { $newPin } else { $oldPin }
            Require ($installedQualification.desktopVersion -ceq $expectedDesktopVersion -and
                $installedQualification.descriptorPath -ceq $fixtureLauncher.descriptorPath -and
                $installedQualification.nativeSha256 -ceq $expectedPin.sha256 -and
                $installedQualification.nativeVersion -ceq $expectedPin.version -and
                $installedQualification.additionalSetting.retained -eq $true) 'The update changed an unqualified launcher setting or did not advance its tested versions.'
            if ($reconciliation) {
                $expectedChecks = if ($retainFixture) { $mock.nativeChecks -ge 1 -and $mock.retainedIdentityChecks -ge 2 } else { $mock.nativeChecks -eq 2 }
                Require $expectedChecks 'The running App Server did not receive verified preflight and installed readback.'
            }
            if ($untested) { Require ($mock.daemonChecks -eq 3) 'The untested App Server did not receive verified preflight and installed readback.' }
            if ($scenario -ceq 'applied-newer-baseline') {
                Require ((Get-UpdateHash $launcherConfig) -ceq $priorLauncherHash) 'The update rewrote a newer existing Desktop baseline.'
            }
            $receipt = @(Get-ChildItem -LiteralPath $installPath -Filter 'completed.json' -Recurse)
            Require ($receipt.Count -eq 1) 'The verified update did not persist its completion receipt.'
            $completion = Read-UpdateJson $receipt[0].FullName 32768
            Require ($completion.ready -eq (-not $mock.waiting) -and -not $completion.deferredStart) 'Wrong readiness in the package replacement receipt.'
            if ($retainFixture) {
                $transition = Read-UpdateJson (Join-Path $receipt[0].DirectoryName 'transition.json') 32768
                Require ($transition.schema -eq 5 -and $mock.launcherKept -and
                    ($reconciliation -or $transition.launcher.retained -ceq (Get-UpdateTextDigest (Get-UpdateInventory $launcherFolder -Launcher)))) 'The transition did not bind the retained launcher.'
                foreach ($directory in 'candidate', 'previous') {
                    Require (-not (Test-Path -LiteralPath (Join-Path (Join-Path $receipt[0].DirectoryName $directory) 'shared-launcher'))) 'Setup staged or moved the retained launcher.'
                }
            } else {
                $rollbackConfig = Join-Path $receipt[0].DirectoryName 'previous\shared-launcher\launcher.json'
                Require ((Get-UpdateHash $rollbackConfig) -ceq $priorLauncherHash) 'The update did not retain the exact launcher configuration for rollback.'
                Assert-FixtureLauncherEvidence (Join-Path (Split-Path -Parent $rollbackConfig) 'status.json') $statusHash $evidenceWritten
            }
        } else {
            Require (([IO.File]::ReadAllText($oldApp) -ceq 'fixture old app') -and ([IO.File]::ReadAllText($oldServer) -ceq 'fixture old runtime')) 'The previous package changed after refusal or rollback.'
            Require ([IO.File]::ReadAllText($oldLauncher) -ceq 'fixture old launcher') 'The previous launcher changed after refusal or rollback.'
            Require ((Get-UpdateHash $launcherConfig) -ceq $priorLauncherHash) 'Refusal or rollback changed the previous Desktop qualification or launcher configuration.'
            if ($scenario -in 'rollback', 'reconcile-rollback', 'rollback-retained-launcher', 'rollback-retained-launcher-reconcile') {
                Require ($failure -ceq 'Fixture candidate readiness failed.' -and $mock.stop -eq 2 -and $mock.boot -eq 2) 'Rollback did not restore and read back the exact previous package.'
                if ($scenario -in 'rollback-retained-launcher', 'rollback-retained-launcher-reconcile') {
                    Require ($mock.idleChecks -eq 0 -and $mock.retainedWorkChecks -ge 3 -and $mock.quit -eq 2) 'Rollback did not drain both Bridge owners while preserving active native work.'
                }
            } elseif ($stopTimeout) {
                Require ($failure -and $mock.stop -eq 1 -and $mock.quit -eq 0 -and $mock.boot -eq 0 -and $mock.terminated.Count -eq 0) "Setup mutated an unconfirmed controller after the stop timeout: $failure"
                Require ($mock.staleStorageReads -eq 0) 'Setup attempted authenticated storage readback for an exited backend.'
                Require (-not (Get-ChildItem -LiteralPath $installPath -Filter 'transition.json' -Recurse)) 'Setup started moving packages without verifying the stopped backend.'
                if ($scenario -ceq 'bridge-stop-timeout-owner') {
                    Require ([IO.File]::ReadAllText((Join-Path $state 'instance.lock')) -ceq 'fixture foreign lease acquired during stop') 'Setup changed the newly acquired ownership record.'
                } elseif ($scenario -ceq 'bridge-stop-timeout-live') {
                    Require ($mock.backendPid -eq 13002 -and (Test-Path -LiteralPath (Join-Path $state 'admin.json'))) 'Setup disturbed the still-running backend.'
                }
            } elseif ($scenario -ceq 'bridge-quit-replacement') {
                Require ($failure -and $mock.replacementPid -eq 13008 -and $mock.boot -eq 0 -and $mock.terminated.Count -eq 0) 'Setup terminated or booted a process after a replacement appeared during quit.'
                Require (-not (Get-ChildItem -LiteralPath $installPath -Filter 'transition.json' -Recurse)) 'Setup started moving packages after a replacement appeared during quit.'
            } elseif ($withOwnerRecords) {
                $reason = switch ($scenario) {
                    'bridge-snapshot-owner' { 'could not verify an ordinary Bridge ownership record' }
                    'bridge-live-owner-record' { "names a running PID $PID" }
                    'bridge-mixed-owner-pid' { "Bridge ownership record instance.lock names a running PID $PID" }
                    'bridge-recovery-guard-present' { 'state recovery guard is present' }
                    'bridge-invalid-admin-token' { 'could not verify an ordinary Bridge ownership record' }
                }
                Require ($failure -like "*$reason*" -and $mock.stop -eq 0 -and $mock.boot -eq 0) "The $scenario guard did not refuse before mutation: $failure"
                foreach ($entry in $ownerFiles.GetEnumerator()) {
                    Require ((Get-UpdateHash (Join-Path $state $entry.Key)) -ceq $ownerHashes[$entry.Key]) "Setup changed $($entry.Key) without proving that the owner was stale."
                }
                Require ($warnings.Count -eq 0) "The $scenario refusal reported unverified rollback without a failed recovery."
            } else {
                $message = switch ($scenario) {
                    { $_ -in 'busy', 'reconcile-busy' } { 'Fixture native owner is active.' }
                    'bridge-retained-launcher-drift' { 'Fixture retained App Server changed.' }
                    'reconcile-running-mismatch' { 'Fixture running App Server did not match.' }
                    'reconcile-selection-changed' { 'The managed App Server selection changed or did not match the requested release.' }
                    'unknown-launcher' { 'Fixture launcher owns the active gateway.' }
                    'launcher-status-oversized' { 'The installed launcher status is too large to preserve.' }
                    'unknown-bridge-window' { 'Additional installed Bridge processes or inaccessible process paths (PIDs 13004).' }
                    'bridge-tray-changed' { 'The installed Bridge tray changed before Setup could stop it. Retry Setup.' }
                    'bridge-storage-refused' { 'Fixture recovered backend storage was not verified.' }
                    'bridge-stop-refused' { 'Fixture owner refused the stop.' }
                    default { 'This Setup is older than the installed Bridge.' }
                }
                Require ($failure -ceq $message -and $mock.stop -eq 0 -and $mock.boot -eq 0) "The $scenario guard did not refuse before mutation."
                $expectedController = if ($scenario -ceq 'bridge-tray-changed') { 'fixture-other-controller' } else { 'fixture-original' }
                Require ($mock.controller -ceq $expectedController) "The $scenario refusal changed the ready controller."
                if ($scenario -ceq 'bridge-retained-launcher-drift') {
                    Require ($mock.idleChecks -eq 0 -and $mock.retainedWorkChecks -eq 2 -and $mock.supervisorAlive -and
                        $mock.quit -eq 0 -and $mock.terminated.Count -eq 0) 'Setup stopped the Bridge after the retained owner changed.'
                    Require (@(Get-ChildItem -LiteralPath $installPath -Filter 'transition.json' -Recurse).Count -eq 0) 'Setup recorded a package switch after verifying a changed retained owner.'
                }
                if ($scenario -in 'busy', 'reconcile-busy') {
                    Require ($mock.idleChecks -eq 1 -and $mock.quit -eq 0 -and $mock.terminated.Count -eq 0) 'The idle gate did not protect active native work.'
                    $staged = @(Get-ChildItem -LiteralPath $installPath -Filter 'update-*' -Directory)
                    Require ($staged.Count -eq 0) 'Setup staged a package that would displace active native work.'
                }
                Require ($warnings.Count -eq 0) "The $scenario refusal reported unverified rollback without a failed recovery."
            }
        }
        Write-Host "PASS isolated update $scenario"
    }

    function Open-SetupLock {
        $result = [pscustomobject]@{}
        $result | Add-Member -MemberType ScriptMethod -Name Dispose -Value {}
        return $result
    }
    function Read-Host { return '3' }
    function Read-InstalledSetup { throw 'Interactive recovery must run before requiring the installed binaries.' }
    function Invoke-SetupBridgeUpdate { $script:interactiveUpdateInvoked = $true }
    $script:interactiveUpdateInvoked = $false
    $originWasSpecified = $false
    Require (-not (Test-Path -LiteralPath $oldApp) -and -not (Test-Path -LiteralPath $oldServer)) 'The interactive fixture must have interrupted paths.'
    Require ((Invoke-ExistingPairingChoice) -and $script:interactiveUpdateInvoked) 'The interactive Update choice did not reach guarded recovery.'
    Write-Host 'PASS isolated interactive recovery dispatch with absent installed binaries'

    function Invoke-FixtureBridgeCommand {
        $global:LASTEXITCODE = $fixtureExitCode
        return ($fixtureReply | ConvertTo-Json -Compress)
    }
    $cli = 'Invoke-FixtureBridgeCommand'
    $operation = [guid]::NewGuid().ToString()
    $command = @('--expected-host', [guid]::NewGuid().ToString(), '--operation', $operation, 'stop')
    $fixtureExitCode = 3
    foreach ($errorCode in 'control_timeout_or_cancelled', 'bridge_unavailable') {
        $fixtureReply = @{ operationId = $operation; error = $errorCode }
        $unconfirmed = & $installedInvokeBridgeCli $command -AllowUnconfirmed
        Require ($unconfirmed.operationId -ceq $operation -and $unconfirmed.error -ceq $errorCode) 'Setup lost the matching unconfirmed control response.'
    }
    $fixtureReply.operationId = [guid]::NewGuid().ToString()
    $mismatch = $null
    try { & $installedInvokeBridgeCli $command -AllowUnconfirmed | Out-Null }
    catch { $mismatch = $_.Exception.Message }
    Require ($mismatch -like '*failed (bridge_unavailable)*') 'Setup accepted an unconfirmed response for another operation.'
    Write-Host 'PASS isolated Bridge CLI unconfirmed response qualification'
}
finally {
    $resolved = (Resolve-Path -LiteralPath $area).Path
    if ((Split-Path -Parent $resolved) -ine (Join-Path $repo '.local') -or (Split-Path -Leaf $resolved) -notmatch '^installer-update-test-[a-f0-9]{32}$') {
        throw 'Unexpected isolated update fixture path.'
    }
    Remove-Item -LiteralPath $resolved -Recurse -Force
}
