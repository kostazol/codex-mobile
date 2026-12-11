$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot '..\install.ps1')
. (Join-Path $PSScriptRoot '..\desktop.ps1')
. (Join-Path $PSScriptRoot '..\update.ps1')

function Require($Condition, [string]$Message) { if (-not $Condition) { throw $Message } }
function Refuses([scriptblock]$Work, [string]$Expected) {
    try { & $Work | Out-Null }
    catch {
        Require ($_.Exception.Message -like "*$Expected*") "Unexpected refusal: $($_.Exception.Message)"
        return
    }
    throw "Expected refusal: $Expected"
}

function Test-ManagedDaemonSplit([string]$CodexHome, $Qualification) {
    $previousBinary = Join-Path $CodexHome 'packages\app-server-daemon\releases\0.173.0-x86_64-pc-windows-msvc\bin\codex.exe'
    [void][IO.Directory]::CreateDirectory((Split-Path -Parent $previousBinary))
    [IO.File]::WriteAllText($previousBinary, 'fixture still-running tested binary')
    $priorPin = @{ version = '0.173.0'; sha256 = (Get-UpdateHash $previousBinary).ToLowerInvariant() }
    $created = [datetime]::SpecifyKind([datetime]'2026-12-10', [DateTimeKind]::Utc)
    $ownerDirectory = Join-Path $CodexHome 'app-server-daemon'
    [void][IO.Directory]::CreateDirectory($ownerDirectory)
    $record = Join-Path $ownerDirectory 'daemon.pid'
    Write-NewJson $record @{ pid = 123456; processStartTime = $created.ToFileTimeUtc().ToString() }
    function Get-Process {
        param([int]$Id, $ErrorAction)
        if ($Id -eq $PID) { return @{ SessionId = 1 } }
        Require ($Id -eq 123456) 'Setup read a different daemon PID.'
        $process = [pscustomobject]@{ Id = $Id; Path = $previousBinary; SessionId = 1; StartTime = $created; Handle = 1 }
        $process | Add-Member -MemberType ScriptMethod -Name Dispose -Value {}
        return $process
    }
    try {
        $running = Get-UpdateDaemon $Qualification $priorPin
        try { Require ($running.Path -ieq $previousBinary) 'Bridge did not recognize the still-running tested App Server.' }
        finally { $running.Dispose() }
        Refuses { Get-UpdateDaemon $Qualification } 'running managed App Server could not be verified'
        Refuses { Get-UpdateDaemon $Qualification @{ version = '0.174.0'; sha256 = $priorPin.sha256 } } 'running managed App Server could not be verified'
    }
    finally { [IO.File]::Delete($record) }
}

$repo = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..\..\..')).Path
$area = Join-Path $repo ('.local\fixture-app-server-' + [guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory((Join-Path $area 'app'))
try {
    $previous = @{ schema = 1; version = '0.173.0'; sha256 = ('a' * 64); release = '0.173.0-x86_64-pc-windows-msvc' }
    $pin = @{ schema = 1; version = '0.174.0'; sha256 = ('b' * 64); release = '0.174.0-x86_64-pc-windows-msvc' }
    $descriptor = Join-Path $area 'launch.json'
    $pinFile = Join-Path $area 'app\app-server-compatibility.json'
    $launcherFolder = Join-Path $area 'shared-launcher'
    [void][IO.Directory]::CreateDirectory($launcherFolder)
    Write-NewJson $pinFile @{ schema = 1; version = $previous.version; sha256 = $previous.sha256 }
    Write-NewJson (Join-Path $launcherFolder 'launcher.json') @{
        descriptorPath = $descriptor; desktopVersion = '26.1120.6357.0'; nativeSha256 = $previous.sha256; nativeVersion = $previous.version
    }
    $installedPin = Read-InstalledAppServerPin $area $descriptor
    Require ($installedPin.version -ceq $previous.version -and $installedPin.sha256 -ceq $previous.sha256) 'Installed release pin was not verified.'
    Refuses { Read-InstalledAppServerPin $area (Join-Path $area 'wrong.json') } 'identity'

    $pinWasSpecified = $true
    $UpdateAppServer = $true
    $ExpectedAppServerVersion = $pin.version
    $ExpectedAppServerSha256 = $pin.sha256
    Assert-ExpectedAppServerPin $pin
    $ExpectedAppServerSha256 = 'f' * 64
    Refuses { Assert-ExpectedAppServerPin $pin } 'differs'
    $ExpectedAppServerSha256 = ''
    Refuses { Assert-ExpectedAppServerPin $pin } 'differs'

    $homeDir = Join-Path $area 'home'
    $package = Join-Path $homeDir 'packages\app-server-daemon'
    $release = Join-Path $package 'releases\0.175.0-x86_64-pc-windows-msvc'
    [void][IO.Directory]::CreateDirectory((Join-Path $release 'bin'))
    $binary = Join-Path $release 'bin\codex.exe'
    [IO.File]::WriteAllText($binary, 'native ownership fixture')
    [void](New-Item -Path (Join-Path $package 'current') -ItemType Junction -Target $release)
    $selection = Read-ManagedAppServerSelection $homeDir
    Require ($selection.version -ceq '0.175.0' -and $selection.binary -ieq $binary -and $selection.sha256 -ceq (Get-UpdateHash $binary).ToLowerInvariant()) 'Junction selection did not bind the exact release and bytes.'
    function Get-SharedDesktopRegistration {
        return @{ testedDesktopVersion = '26.1120.6357.0'; desktopExecutable = 'fixture.exe'; stockStartupEnabled = $false }
    }
    $currentBinary = Join-Path $package 'current\bin\codex.exe'
    $qualificationArgs = @{ DescriptorPath = $descriptor; NativeExecutable = $currentBinary; CodexProfileDirectory = $homeDir }
    $observed = @(Get-SharedDesktopQualification @qualificationArgs -NativePin $pin -PreviousNativePin $installedPin 3>&1)
    Require ($observed.Count -eq 2 -and $observed[0] -is [Management.Automation.WarningRecord] -and
        $observed[0].Message -like '*0.175.0 has not been tested*') 'The newer managed App Server did not produce the compatibility warning.'
    Require ($observed[1].nativeVersion -ceq $selection.version -and $observed[1].nativeSha256 -ceq $selection.sha256 -and
        $observed[1].untestedSelection.binary -ieq $binary) 'The warning path did not retain the actual managed App Server identity.'
    Require ($observed[1].testedNativePin.sha256 -ceq $installedPin.sha256) 'Repair qualified an App Server without release evidence.'
    Test-ManagedDaemonSplit $homeDir $observed[1]
    $fresh = Get-SharedDesktopQualification @qualificationArgs -NativePin $pin 3>$null
    Require ($fresh.testedNativePin.sha256 -ceq $pin.sha256) 'Fresh Setup did not retain its bundled tested pin.'
    $known = @(Get-SharedDesktopQualification @qualificationArgs -NativePin $selection 3>&1)
    Require ($known.Count -eq 1 -and $known[0].testedNativePin.sha256 -ceq $selection.sha256 -and
        -not $known[0].untestedSelection) 'An exact packaged pin stopped qualifying silently.'
    $sameVersionWrongHash = @{ version = $selection.version; sha256 = 'c' * 64 }
    Refuses { Get-SharedDesktopQualification @qualificationArgs -NativePin $sameVersionWrongHash -PreviousNativePin $installedPin } 'differs'
    Refuses { Get-SharedDesktopQualification -DescriptorPath $descriptor -NativeExecutable $currentBinary -NativePin $pin } 'differs'
    Refuses { Get-SetupAppServerUpdatePlan $homeDir $pin $installedPin } 'will not downgrade'
    $laterPin = @{ schema = 1; version = '0.176.0'; sha256 = 'f' * 64 }
    Refuses { Get-SetupAppServerUpdatePlan $homeDir $laterPin $null -AllowUntestedCurrent } 'verify the previous'
    $fromUntested = Get-SetupAppServerUpdatePlan $homeDir $laterPin $installedPin -AllowUntestedCurrent
    Require ($fromUntested.action -ceq 'advance' -and $fromUntested.previousUntested -and
        $fromUntested.previous.sha256 -ceq $selection.sha256) 'A later pinned update lost the verified prior package identity.'
    function Read-ManagedAppServerSelection { return $fixtureSelection }
    $fixtureSelection = $previous
    $plan = Get-SetupAppServerUpdatePlan $homeDir $pin $installedPin
    Require ($plan.action -ceq 'advance' -and $plan.previous.sha256 -ceq $previous.sha256) 'A verified non-legacy release did not advance.'
    Refuses { Get-SetupAppServerUpdatePlan $homeDir $pin $null } 'verify the previous'
    $fixtureSelection = $pin
    Require ((Get-SetupAppServerUpdatePlan $homeDir $pin $installedPin).action -ceq 'unchanged') 'An exact pin was not idempotent.'
    Refuses { Get-SetupAppServerUpdatePlan $homeDir $previous $installedPin } 'will not downgrade'
    $fixtureSelection = @{ version = $pin.version; sha256 = ('c' * 64) }
    Refuses { Get-SetupAppServerUpdatePlan $homeDir $pin $installedPin } 'different App Server executable'
    $fixtureSelection = $null
    Require ((Get-SetupAppServerUpdatePlan $homeDir $pin $null).action -ceq 'install') 'A missing native package did not produce an install plan.'

    $existingAtStart = $false
    $codexHome = $homeDir
    function Assert-AppServerOwnerAbsent {}
    $history = Join-Path $area 'app-server-update-test'
    [void][IO.Directory]::CreateDirectory($history)
    Write-NewJson (Join-Path $history 'pending.json') @{ schema = 1; previous = $null; target = $pin }
    Write-NewJson (Join-Path $history 'native-install.pending.json') @{ schema = 1; executable = 'fixture' }
    Write-NewJson (Join-Path $history 'native-install.process.json') @{ schema = 1; pid = 123456; created = '123' }
    Refuses { Assert-AppServerUpdateChildrenSettled $history } 'Recorded PID 123456'
    Write-NewJson (Join-Path $history 'native-install.exit.json') @{ schema = 1; started = $true; code = 1 }
    Assert-AppServerUpdateChildrenSettled $history
    Require (Confirm-InterruptedAppServerOutcome $history) 'An exact empty profile did not reconcile after a failed installer exited.'
    Require (Test-Path -LiteralPath (Join-Path $history 'restored.json')) 'A restored empty profile was not recorded.'
    $history = Join-Path $area 'app-server-update-installed-test'
    [void][IO.Directory]::CreateDirectory($history)
    Write-NewJson (Join-Path $history 'pending.json') @{ schema = 1; previous = $null; target = $pin }
    $fixtureSelection = $pin
    Require (Confirm-InterruptedAppServerOutcome $history) 'A fully read back cold install did not reconcile.'
    Require (Test-Path -LiteralPath (Join-Path $history 'completed.json')) 'A completed recovery was not recorded.'

    # Same selected bytes do not establish the running profile or launcher.
    $existingAtStart = $true
    $installPath = $area
    $base = $area
    $state = Join-Path $area 'bff'
    [void][IO.Directory]::CreateDirectory($state)
    function Restore-InterruptedBridgeUpdate { return $false }
    function Confirm-ManagedAppServerRunning {
        if (-not $script:fixtureVerifiedDaemon) { throw 'Fixture unmanaged socket' }
    }
    Refuses { Invoke-SetupAppServerUpdate -Pin $pin } 'launcher qualification'
    function Read-InstalledSetup { return $fixtureInstalled }
    function Invoke-InstalledBridgeUpdate($Installed, [string]$PayloadDirectory, $NativePin,
        [Threading.Mutex]$ExistingLauncherLease, [switch]$RequireAppServerRequalification, [switch]$DeferStart) {
        Require ($Installed -eq $fixtureInstalled -and $NativePin -eq $pin) 'The exact packaged pin was not passed to the guarded Bridge transaction.'
        if ($fixtureSelection -eq $pin) {
            Require (-not $ExistingLauncherLease -and $RequireAppServerRequalification -and -not $DeferStart) 'The already selected release should require exact requalification under its own Bridge update lease.'
            $script:fixtureReconciliationInvoked = $true
        } else {
            Require ([object]::ReferenceEquals($ExistingLauncherLease, $script:fixtureLauncherLease) -and
                -not $ExistingLauncherLease.SafeWaitHandle.IsClosed) 'The paired Bridge advance did not receive the actual live App Server update lease.'
            Require $DeferStart 'The paired update would boot the old App Server before replacing it.'
            $script:fixtureBridgeAdvanceInvoked = $true
        }
    }
    $fixtureInstalled = @{}
    $script:fixtureReconciliationInvoked = $false
    $oldLauncherHash = Get-UpdateHash (Join-Path $launcherFolder 'launcher.json')
    Invoke-SetupAppServerUpdate -Pin $pin -UpdateBridge
    Require ($script:fixtureReconciliationInvoked) 'A paired update did not reconcile an already selected qualified package.'
    Require ((Get-UpdateHash (Join-Path $launcherFolder 'launcher.json')) -ceq $oldLauncherHash) 'Paired dispatch changed the live qualification before the guarded transaction.'

    function Get-SharedDesktopRegistration { return @{ stockStartupEnabled = $false } }
    function Open-UpdateLauncherLease([switch]$AppServerUpdate) {
        Require ($AppServerUpdate -and -not $script:fixtureLauncherLease) 'The App Server update tried to acquire another launcher lease.'
        $script:fixtureLauncherLease = [Threading.Mutex]::new()
        return $script:fixtureLauncherLease
    }
    function Assert-WindowsRuntimePrerequisites {}
    function Get-SharedDesktopQualification { return @{} }
    function Assert-InstalledRepairCompatibility {}
    function Invoke-BridgeCli {
        if (-not $script:fixtureColdStart) { return @{ status = @{ backend = @{ phase = 'ready' } } } }
    }
    function Assert-OwnedBridge {}
    function Read-UpdateStartup { return @{} }
    function Assert-UpdateStartup {}
    function Find-UpdateUnexpectedProcesses {}
    function Assert-UpdateControllersAbsent {}
    function Assert-UpdateIdle([switch]$AppServerUpdate) { Require $AppServerUpdate 'The App Server idle guard was not applied.' }
    function Save-QualifiedAppServerInstaller {}
    function Close-SetupPairingWindows {}
    function Close-SetupUpdateBlockers([switch]$AppServerUpdate, [switch]$AppServerStopped) {
        Require ($AppServerUpdate -and $AppServerStopped) 'The cold paired update did not confirm both its operation and stopped App Server.'
    }
    function Test-SetupAppServerStopped { return $script:fixtureColdStart }
    function Get-UpdateDaemon([switch]$AllowStopped) {
        Require ($AllowStopped -and $script:fixtureColdStart) 'The cold paired update required the old App Server to be running.'
        return $null
    }
    function Invoke-InstalledAppServerUpdate {
        Require ($script:fixtureBridgeAdvanceInvoked -and -not $script:fixtureLauncherLease.SafeWaitHandle.IsClosed) 'App Server advance lost the paired Bridge or the launcher lease.'
        $script:fixtureAppServerAdvanceInvoked = $true
    }
    $script:fixtureVerifiedDaemon = $false
    $script:fixtureColdStart = $true
    $script:fixtureBridgeAdvanceInvoked = $false
    $script:fixtureAppServerAdvanceInvoked = $false
    $fixtureSelection = $previous
    $fixtureInstalled.settings = @{ port = 18731 }
    Invoke-SetupAppServerUpdate -Pin $pin -UpdateBridge
    Require ($script:fixtureAppServerAdvanceInvoked -and $script:fixtureLauncherLease.SafeWaitHandle.IsClosed) 'Paired Setup did not close its launcher lease after both advances.'

    $fixtureSelection = $pin
    $script:fixtureVerifiedDaemon = $false
    [IO.File]::WriteAllText($pinFile, (@{ schema = 1; version = $pin.version; sha256 = $pin.sha256 } | ConvertTo-Json))
    [IO.File]::WriteAllText((Join-Path $launcherFolder 'launcher.json'), (@{
        descriptorPath = $descriptor; desktopVersion = '26.1120.6357.0'; nativeSha256 = $pin.sha256; nativeVersion = $pin.version
    } | ConvertTo-Json))
    $script:fixtureColdStart = $false
    Refuses { Invoke-SetupAppServerUpdate -Pin $pin } 'unmanaged socket'
    function Start-UpdatedBridge($Startup, [string]$PreviousHost) {
        Require ($script:fixtureColdStart -and $PreviousHost -ceq '') 'Setup did not resume the confirmed stopped App Server without a live Bridge.'
        $script:fixtureResumed = $true
        $script:fixtureVerifiedDaemon = $true
    }
    $script:fixtureResumed = $false
    $script:fixtureColdStart = $true
    Invoke-SetupAppServerUpdate -Pin $pin
    Require $script:fixtureResumed 'Setup required an already selected App Server to have been started before updating.'

    $startupFolder = Join-Path $area 'startup'
    $settingsPath = Join-Path $area 'bridge.settings.json'
    foreach ($directory in $state, $startupFolder) { [void][IO.Directory]::CreateDirectory($directory) }
    Write-NewJson $settingsPath @{ schema = 2 }
    Write-NewJson $descriptor @{ schema = 1 }
    Write-NewJson (Join-Path $state 'devices.json') @{ serverId = 'installed'; accountEpoch = 'original'; devices = @() }
    $config = Join-Path $launcherFolder 'launcher.json'
    [IO.File]::WriteAllText($config, (@{
        descriptorPath = $descriptor; desktopVersion = '26.1120.6357.0'; nativeSha256 = $previous.sha256; nativeVersion = $previous.version
    } | ConvertTo-Json))
    $interrupted = Join-Path $area 'app-server-update-target-selected'
    [void][IO.Directory]::CreateDirectory($interrupted)
    Write-NewJson (Join-Path $interrupted 'pending.json') @{
        schema = 1; installed = $true; previous = $previous; target = $pin; oldHost = $null
        startup = @{ enabled = $false }; pairingDigest = Get-UpdateTextDigest (Read-UpdatePairing $state)
        settingsHash = Get-UpdateHash $settingsPath; descriptorHash = Get-UpdateHash $descriptor
        launcherHash = Get-UpdateHash $config; startupHash = $null
    }
    function Close-SetupUpdateBlockers([switch]$AppServerStopped) { Require $AppServerStopped 'Native recovery required a live App Server.' }
    function Open-UpdateLauncherLease { return [Threading.Mutex]::new() }
    function Start-UpdatedBridge($Startup, [string]$PreviousHost) {
        Require (-not $PreviousHost) 'Cold recovery used a made-up prior Bridge identity.'
        Require ((Read-UpdateJson $config 32768).nativeVersion -ceq $pin.version) 'Recovery booted before restoring the selected pin.'
        return @{ backend = @{ phase = 'ready'; processId = 123456 } }
    }
    function Read-UpdateBackend { return @{ source = 'ready'; storage = 'ready' } }
    function Confirm-ManagedAppServerRunning($ProfileDirectory, $Expected) {
        Require ($Expected.sha256 -ceq $pin.sha256) 'Recovery checked a different native package.'
    }
    Require (Confirm-InterruptedAppServerOutcome $interrupted -ThrowOnInspectionError) 'Setup could not reconcile the exact selected package with its previous launcher while offline.'
    Require (Test-Path -LiteralPath (Join-Path $interrupted 'completed.json')) 'Recovery did not persist verified completion.'
    Assert-NoInterruptedAppServerUpdate $area
    Write-Output 'App Server Setup pin, downgrade, current-version and interrupted outcome checks passed.'
}
finally {
    $actual = (Resolve-Path -LiteralPath $area).Path
    $parent = (Resolve-Path -LiteralPath (Join-Path $repo '.local')).Path
    if ((Split-Path -Parent $actual) -ne $parent -or (Split-Path -Leaf $actual) -notmatch '\Afixture-app-server-[a-f0-9]{32}\z') {
        throw 'Refusing to remove an unexpected installer test location.'
    }
    Remove-Item -LiteralPath $actual -Recurse -Force
}
