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
    $release = Join-Path $package 'releases\0.173.0-x86_64-pc-windows-msvc'
    [void][IO.Directory]::CreateDirectory((Join-Path $release 'bin'))
    $binary = Join-Path $release 'bin\codex.exe'
    [IO.File]::WriteAllText($binary, 'native ownership fixture')
    [void](New-Item -Path (Join-Path $package 'current') -ItemType Junction -Target $release)
    $selection = Read-ManagedAppServerSelection $homeDir
    Require ($selection.version -ceq '0.173.0' -and $selection.binary -ieq $binary -and $selection.sha256 -ceq (Get-UpdateHash $binary).ToLowerInvariant()) 'Junction selection did not bind the exact release and bytes.'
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
    function Restore-InterruptedBridgeUpdate { return $false }
    function Confirm-ManagedAppServerRunning {
        if (-not $script:fixtureVerifiedDaemon) { throw 'Fixture unmanaged socket' }
    }
    Refuses { Invoke-SetupAppServerUpdate -Pin $pin } 'launcher qualification'
    function Read-InstalledSetup { return $fixtureInstalled }
    function Invoke-InstalledBridgeUpdate($Installed, [string]$PayloadDirectory, $NativePin, [Threading.Mutex]$ExistingLauncherLease) {
        Require ($Installed -eq $fixtureInstalled -and $NativePin -eq $pin) 'The exact packaged pin was not passed to the guarded Bridge transaction.'
        if ($fixtureSelection -eq $pin) {
            Require (-not $ExistingLauncherLease) 'The already selected release should acquire its own Bridge update lease.'
            $script:fixtureReconciliationInvoked = $true
        } else {
            Require ([object]::ReferenceEquals($ExistingLauncherLease, $script:fixtureLauncherLease) -and
                -not $ExistingLauncherLease.SafeWaitHandle.IsClosed) 'The paired Bridge advance did not receive the actual live App Server update lease.'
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
    function Invoke-BridgeCli { return @{ status = @{ backend = @{ phase = 'ready' } } } }
    function Assert-OwnedBridge {}
    function Read-UpdateStartup { return @{} }
    function Assert-UpdateStartup {}
    function Assert-UpdateSettled {}
    function Assert-UpdateIdle([switch]$AppServerUpdate) { Require $AppServerUpdate 'The App Server idle guard was not applied.' }
    function Save-QualifiedAppServerInstaller {}
    function Invoke-InstalledAppServerUpdate {
        Require ($script:fixtureBridgeAdvanceInvoked -and -not $script:fixtureLauncherLease.SafeWaitHandle.IsClosed) 'App Server advance lost the paired Bridge or the launcher lease.'
        $script:fixtureAppServerAdvanceInvoked = $true
    }
    $script:fixtureVerifiedDaemon = $true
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
    Refuses { Invoke-SetupAppServerUpdate -Pin $pin } 'unmanaged socket'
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
