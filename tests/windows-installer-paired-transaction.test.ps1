$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot '..\scripts\windows-installer\install.ps1')
. (Join-Path $PSScriptRoot '..\scripts\windows-installer\desktop.ps1')
. (Join-Path $PSScriptRoot '..\scripts\windows-installer\update.ps1')

function Require($Condition, [string]$Message) { if (-not $Condition) { throw $Message } }
function Refuses([scriptblock]$Work, [string]$Expected) {
    try { & $Work | Out-Null }
    catch {
        Require ($_.Exception.Message -like "*$Expected*") "Unexpected refusal: $($_.Exception.Message)"
        return
    }
    throw "Expected refusal: $Expected"
}

$repo = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..')).Path
$local = Join-Path $repo '.local'
$area = Join-Path $local ('fixture-paired-transaction-' + [guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($area)
try {
    $base = Join-Path $area 'installed'
    $installPath = Join-Path $base 'Windows'
    $originalState = Join-Path $installPath 'existing-private-state'
    $codexHome = Join-Path $area 'codex-home'
    $package = Join-Path $codexHome 'packages\app-server-daemon'
    $selectedRelease = Join-Path $package 'releases\0.175.0-x86_64-pc-windows-msvc'
    $selectedBinary = Join-Path $selectedRelease 'bin\codex.exe'
    $selectionPath = Join-Path $package 'current'
    foreach ($directory in $originalState, (Split-Path -Parent $selectedBinary)) { [void][IO.Directory]::CreateDirectory($directory) }
    [IO.File]::WriteAllText($selectedBinary, 'fixture managed App Server')
    [void](New-Item -Path $selectionPath -ItemType Junction -Target $selectedRelease)
    $originalDigest = Get-UpdateHash $selectedBinary
    $updatePolicy = Join-Path $package 'auto-update-version'
    [IO.File]::WriteAllText($updatePolicy, '0.175.0-x86_64-pc-windows-msvc')
    $payload = Join-Path $area 'payload'
    [void][IO.Directory]::CreateDirectory((Join-Path $payload 'app'))
    $pin = @{ schema = 1; version = '0.177.4'; sha256 = 'a' * 64 }
    Write-NewJson (Join-Path $payload 'app\app-server-compatibility.json') $pin

    $fixture = @{ bridgeUpdates = 0; preparations = 0; installs = 0; locked = $false }
    function Open-SetupLock {
        Require (-not $fixture.locked) 'Setup tried to reopen its update lock.'
        $fixture.locked = $true
        $result = [pscustomobject]@{}
        $result | Add-Member -MemberType ScriptMethod -Name Dispose -Value { $fixture.locked = $false }
        return $result
    }
    function Read-InstalledSetupProfile([switch]$ResolveStateDirectory) {
        Require ($ResolveStateDirectory -and $fixture.locked) 'Setup did not bind the installed State directory under the setup lock.'
        return @{ stateDirectory = $originalState }
    }
    function Invoke-SetupBridgeUpdate {
        Require ($fixture.locked -and $state -ceq $originalState) 'The ordinary Bridge update lost its installed profile or lock.'
        $fixture.bridgeUpdates++
    }

    $checked = @(Invoke-RequestedSetupUpdate -ExistingBridge -PayloadDirectory $payload 3>&1 6>&1)
    Require ($checked.Count -eq 2 -and "$($checked[0])" -ceq 'App Server 0.175.0 is managed by Codex.' -and
        $checked[1] -is [Management.Automation.WarningRecord] -and $checked[1].Message -like '*tested version is 0.177.4*') `
        'The legacy native-only command did not report the managed selection and its compatibility warning.'
    Require (-not $fixture.locked -and $fixture.bridgeUpdates -eq 0) 'A legacy native-only command mutated an existing Bridge.'
    Invoke-RequestedSetupUpdate -ExistingBridge -Bridge -PreparedDirectory (Join-Path $area 'missing-legacy-cache')
    Require (-not $fixture.locked -and $fixture.bridgeUpdates -eq 1) 'A legacy combined command did not dispatch the ordinary Bridge update once.'
    Require ((Get-UpdateHash $selectedBinary) -ceq $originalDigest -and
        (Get-Item -LiteralPath $selectionPath).Target[0] -ieq $selectedRelease -and
        [IO.File]::ReadAllText($updatePolicy) -ceq '0.175.0-x86_64-pc-windows-msvc') 'Setup changed the App Server binary, selection, or update policy.'

    Refuses { Invoke-SetupAppServerInstall -Pin $pin } 'first-time Bridge installation'
    $base = Join-Path $area 'fresh'
    $installPath = Join-Path $base 'Windows'
    $reused = Invoke-SetupAppServerInstall -Pin $pin 6>&1
    Require ("$reused" -like '*App Server 0.175.0 is already installed*' -and -not (Test-Path -LiteralPath $base)) `
        'Fresh Bridge Setup did not reuse the existing managed App Server.'

    $codexHome = Join-Path $area 'fresh-home'
    $fixture.current = $null
    $fixture.racing = $false
    function Read-SetupAppServerSelection { return $fixture.current }
    function Read-ManagedAppServerSelection { return $fixture.current }
    function Get-SharedDesktopRegistration {}
    function Assert-AppServerOwnerAbsent {}
    function Prepare-AppServerUpdateInputs {
        $fixture.preparations++
    }
    function Close-SetupUpdateBlockers([switch]$AppServerUpdate, [switch]$AppServerStopped, [switch]$FreshInstall) {
        Require ($AppServerUpdate -and $AppServerStopped -and $FreshInstall) 'First install skipped its required Desktop and App Server boundary.'
    }
    function Open-UpdateLauncherLease([switch]$AppServerUpdate) {
        Require $AppServerUpdate 'First install did not acquire the App Server installation lease.'
        if ($fixture.racing) { $fixture.current = @{ version = '0.175.0'; sha256 = 'b' * 64 } }
        $fixture.lease = [Threading.Mutex]::new()
        return $fixture.lease
    }
    function Invoke-QualifiedAppServerInstall([string]$Installer, [string]$ProfileHome, [string]$Version, [string]$ProcessRecord) {
        Require ($ProfileHome -ceq $codexHome -and $Version -ceq $pin.version -and
            -not $fixture.lease.SafeWaitHandle.IsClosed -and (Test-Path -LiteralPath (Join-Path (Split-Path -Parent $ProcessRecord) 'pending.json'))) `
            'First install did not run the pinned installer under the lease with a durable transition record.'
        $fixture.current = $pin
        $fixture.installs++
    }

    $fixture.racing = $true
    Refuses { Invoke-SetupAppServerInstall -Pin $pin } 'selection changed before installation'
    Require ($fixture.installs -eq 0 -and $fixture.current.version -ceq '0.175.0' -and $fixture.lease.SafeWaitHandle.IsClosed) `
        'Setup attempted to replace the App Server selected by another owner while the installation was starting.'

    $fixture.racing = $false
    $fixture.current = $null
    Invoke-SetupAppServerInstall -Pin $pin
    $completed = @(Get-ChildItem -LiteralPath $base -Filter 'completed.json' -Recurse)
    Require ($fixture.preparations -eq 2 -and $fixture.installs -eq 1 -and $fixture.lease.SafeWaitHandle.IsClosed -and
        $completed.Count -eq 1 -and (Read-UpdateJson $completed[0].FullName 32768).version -ceq $pin.version) `
        'Fresh Setup did not finish and read back the initial managed package.'
    Write-Host 'Legacy paired and native-only dispatch preserve the managed App Server, and fresh Setup installs only an absent package.'
}
finally {
    if ($selectionPath -and (Test-Path -LiteralPath $selectionPath)) { [IO.Directory]::Delete($selectionPath) }
    $resolved = (Resolve-Path -LiteralPath $area).Path
    if ((Split-Path -Parent $resolved) -cne ((Resolve-Path -LiteralPath $local).Path) -or
        (Split-Path -Leaf $resolved) -cnotmatch '^fixture-paired-transaction-[a-f0-9]{32}$') { throw 'Fixture cleanup escaped its owned area.' }
    Remove-Item -LiteralPath $resolved -Recurse -Force
}
