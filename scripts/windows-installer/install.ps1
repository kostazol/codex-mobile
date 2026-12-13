[CmdletBinding()]
param(
    [string]$Origin,
    [ValidateRange(1024, 65535)][int]$Port = 8787,
    [string]$MobileAddress,
    [string]$AllowedPeers,
    [switch]$ConfigureFirewall,
    [switch]$LocalCodexLb,
    [switch]$NonInteractive,
    [switch]$ValidateOnly,
    [switch]$Update,
    [switch]$UpdateAppServer,
    [switch]$PrepareAppServer,
    [string]$PreparedAppServerDirectory,
    [string]$PreparationCancelEvent,
    [string]$ExpectedAppServerVersion,
    [string]$ExpectedAppServerSha256
)

$ErrorActionPreference = 'Stop'
$portWasSpecified = $PSBoundParameters.ContainsKey('Port')
$originWasSpecified = $PSBoundParameters.ContainsKey('Origin')
$pinWasSpecified = $PSBoundParameters.ContainsKey('ExpectedAppServerVersion') -or $PSBoundParameters.ContainsKey('ExpectedAppServerSha256')
$preparationCancelWasSpecified = $PSBoundParameters.ContainsKey('PreparationCancelEvent')

function Get-PhoneOrigin([string]$Value) {
    if ([string]::IsNullOrWhiteSpace($Value)) { return '' }
    $value = $Value.Trim()
    $uri = $null
    if ($value -notmatch '^https://[^/\s?#@\\]+/?$' -or
        -not [Uri]::TryCreate($value, [UriKind]::Absolute, [ref]$uri) -or
        -not $uri.IsWellFormedOriginalString() -or -not $uri.Host -or $uri.UserInfo -or $uri.Port -eq 0) {
        throw 'Enter the HTTPS origin only, for example https://codex-pc2.example.com.'
    }
    return $uri.GetLeftPart([UriPartial]::Authority)
}

function Get-UnicastAddress([string]$Value) {
    $ip = $null
    if ($Value.Contains('%') -or -not [Net.IPAddress]::TryParse($Value, [ref]$ip)) {
        throw "Enter an explicit IP address for the Bridge and each HTTPS proxy peer."
    }
    if ($ip.IsIPv4MappedToIPv6) { $ip = $ip.MapToIPv4() }
    if ([Net.IPAddress]::IsLoopback($ip) -or $ip.Equals([Net.IPAddress]::Any) -or
        $ip.Equals([Net.IPAddress]::IPv6Any) -or $ip.IsIPv6Multicast -or
        ($ip.AddressFamily -eq [Net.Sockets.AddressFamily]::InterNetwork -and
            ($ip.GetAddressBytes()[0] -eq 0 -or $ip.GetAddressBytes()[0] -ge 224))) {
        throw 'The optional proxy listener requires unicast non-loopback addresses.'
    }
    return $ip
}

function Get-ProxyListener([string]$Address, [string]$Peers) {
    if (-not $Address -and -not $Peers) { return $null }
    if (-not $Address -or -not $Peers) { throw 'Supply both the listener IP and the HTTPS proxy peer IPs.' }
    $local = (Get-UnicastAddress $Address.Trim()).ToString()
    $parsed = @($Peers.Split(',') | ForEach-Object { (Get-UnicastAddress $_.Trim()).ToString() })
    if ($parsed.Count -gt 16 -or @($parsed | Select-Object -Unique).Count -ne $parsed.Count) {
        throw 'Enter up to 16 distinct proxy peer IP addresses.'
    }
    return @{ address = $local; allowedPeers = $parsed }
}

function Assert-SafePath([string]$Path) {
    for ($item = [IO.DirectoryInfo]::new($Path); $null -ne $item; $item = $item.Parent) {
        if (Test-Path -LiteralPath $item.FullName) {
            $existing = Get-Item -LiteralPath $item.FullName -Force
            if (-not $existing.PSIsContainer -or ($existing.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
                throw "Setup requires a normal directory at $($item.FullName)."
            }
        }
    }
}

function Assert-SafeFile([string]$Path) {
    $file = Get-Item -LiteralPath $Path -Force
    if ($file.PSIsContainer -or ($file.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
        throw "Setup requires a normal file at $Path."
    }
}

function Assert-FreePort([int]$Number, $Listener) {
    $addresses = @([Net.IPAddress]::Loopback)
    if ($Listener) { $addresses += [Net.IPAddress]::Parse($Listener.address) }
    foreach ($address in $addresses) {
        $probe = [Net.Sockets.TcpListener]::new($address, $Number)
        try { $probe.ExclusiveAddressUse = $true; $probe.Start() }
        catch [Net.Sockets.SocketException] {
            throw "Cannot bind ${address}:$Number. Check the local IP and choose a free port. Setup did not stop the current listener."
        }
        finally { $probe.Stop() }
    }
}

function Test-MatchingListener($Requested, $Saved) {
    return $null -ne $Saved -and $Requested.address -eq $Saved.address -and
        (($Requested.allowedPeers | Sort-Object) -join ',') -eq (($Saved.allowedPeers | Sort-Object) -join ',')
}

function Assert-StartupAllowed([string]$StateDirectory) {
    $sha = [Security.Cryptography.SHA256]::Create()
    try { $scope = [BitConverter]::ToString($sha.ComputeHash([Text.Encoding]::UTF8.GetBytes($StateDirectory.ToUpperInvariant()))).Replace('-', '').ToLowerInvariant() }
    finally { $sha.Dispose() }
    $key = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\StartupFolder'
    $name = "CodexMobileBridge-$scope.lnk"
    $entry = (Get-ItemProperty -LiteralPath $key -Name $name -ErrorAction SilentlyContinue)
    if ($entry -and $entry.$name -is [byte[]] -and $entry.$name[0] -in 3, 7) {
        throw "Windows logon disabled $name. Enable it in Windows Settings > Apps > Startup, then rerun Setup."
    }
}

function Set-ProxyFirewall($Listener, [int]$Number) {
    $plan = @{
        program = (Join-Path $installPath 'runtime\CodexMobile.Server.exe')
        port = $Number
        address = $Listener.address
        peers = @($Listener.allowedPeers)
    }
    $planBytes = [Text.Encoding]::UTF8.GetBytes(($plan | ConvertTo-Json -Compress))
    $data = [Convert]::ToBase64String($planBytes)
    $source = Get-Content -Raw -LiteralPath (Join-Path $PSScriptRoot 'firewall.ps1')
    $command = @'
$plan = [Text.Encoding]::UTF8.GetString([Convert]::FromBase64String('__SETUP_PLAN__')) | ConvertFrom-Json
& {
__SETUP_SCRIPT__
} -Program $plan.program -Port $plan.port -Address $plan.address -Peer $plan.peers
'@
    $command = $command.Replace('__SETUP_PLAN__', $data).Replace('__SETUP_SCRIPT__', $source)
    $encoded = [Convert]::ToBase64String([Text.Encoding]::Unicode.GetBytes($command))
    $arguments = '-NoProfile -NonInteractive -EncodedCommand ' + $encoded
    try {
        $firewall = Start-Process -FilePath (Join-Path $PSHOME 'powershell.exe') -Verb RunAs -WindowStyle Hidden -Wait -PassThru -ArgumentList $arguments
        if ($firewall.ExitCode -eq 0) { return }
    }
    catch [System.ComponentModel.Win32Exception] {}
    finally { if ($firewall) { $firewall.Dispose() } }
    throw 'Bridge and shortcuts are installed. Firewall configuration did not complete. Rerun this Setup with -ConfigureFirewall.'
}

function Write-NewJson([string]$Path, $Value) {
    $encoded = [Text.UTF8Encoding]::new($false)
    $stream = [IO.File]::Open($Path, [IO.FileMode]::CreateNew, [IO.FileAccess]::Write, [IO.FileShare]::None)
    try {
        $bytes = $encoded.GetBytes(($Value | ConvertTo-Json -Depth 8) + "`r`n")
        $stream.Write($bytes, 0, $bytes.Length)
    }
    finally { $stream.Dispose() }
}

function Assert-SetupPayload {
    foreach ($relative in 'app\CodexMobileBridge.exe', 'app\CodexMobileBridge.Cli.exe',
        'runtime\CodexMobile.Server.exe', 'shared-launcher\SharedDesktopLauncher.exe',
        'desktop.ps1', 'app-server-cache.ps1', 'firewall.ps1', 'prerequisites.ps1', 'shutdown.ps1', 'update.ps1', 'push-public.json') {
        Assert-SafeFile (Join-Path $PSScriptRoot $relative)
    }
    if (-not (Test-NativePairingSupport $PSScriptRoot)) { throw 'Setup is missing its Add phone feature marker.' }
    . (Join-Path $PSScriptRoot 'update.ps1')
    Read-BridgeRelease (Join-Path $PSScriptRoot 'app') | Out-Null
}

function Invoke-BridgeCli([string[]]$Command, [switch]$AllowUnavailable, [switch]$AllowClosing, [switch]$AllowUnconfirmed) {
    $response = & $cli --settings $settingsPath @Command
    $exitCode = $LASTEXITCODE
    $result = $response | ConvertFrom-Json
    if ($exitCode -eq 0 -and $result -and -not $result.error) { return $result }
    if ($AllowUnavailable -and $exitCode -eq 3 -and $result.error -ceq 'bridge_unavailable') { return $null }
    if ($AllowClosing -and $exitCode -eq 4 -and $result.error -ceq 'bridge_closing') { return $result }
    if ($AllowUnconfirmed -and $exitCode -eq 3 -and $Command.Count -eq 5 -and $Command[0] -ceq '--expected-host' -and
        $Command[2] -ceq '--operation' -and $Command[4] -cin 'stop', 'quit' -and $result.operationId -ceq $Command[3] -and
        $result.error -cin 'control_timeout_or_cancelled', 'bridge_unavailable') { return $result }
    throw "Bridge command '$($Command -join ' ')' failed ($($result.error))."
}

function Assert-OwnedBridge($Status) {
    if (-not $Status -or $Status.schema -ne 1 -or $Status.preview -or $Status.profileId -ne 'windows-install' -or
        -not $Status.hostInstance -or $Status.address -ne "http://127.0.0.1:$Port") {
        throw 'Setup could not confirm the installed Bridge profile.'
    }
    $process = Get-Process -Id $Status.hostPid
    if ($process.Path -ne (Join-Path $installPath 'app\CodexMobileBridge.exe')) {
        throw 'Another process owns this Bridge profile.'
    }
}

function Wait-Bridge {
    $last = Invoke-BridgeCli @('bootstrap')
    Assert-OwnedBridge $last.status
    $deadline = [DateTime]::UtcNow.AddSeconds(50)
    do {
        $last = Invoke-BridgeCli @('status')
        Assert-OwnedBridge $last.status
        $phase = $last.status.backend.phase
        if ($phase -in 'error', 'conflict') { throw "The Bridge backend reported $phase. Check its host logs." }
        if ($phase -in 'ready', 'waitingForCodex') {
            $startup = Invoke-BridgeCli @('startup', 'status')
            if ($startup.startup.enabled -and $startup.supervision.state -eq 'protected' -and
                $startup.supervision.hostInstance -eq $last.status.hostInstance -and
                $startup.supervision.hostPid -eq $last.status.hostPid) { return $last.status }
        }
        Start-Sleep -Milliseconds 500
    } while ([DateTime]::UtcNow -lt $deadline)
    throw 'Bridge backend and logon supervision did not both reach readiness. Check its host logs.'
}

function Test-NativePairingSupport([string]$Root) {
    $marker = Join-Path $Root 'app\add-phone.version'
    if (-not (Test-Path -LiteralPath $marker)) { return $false }
    Assert-SafeFile $marker
    if ((Get-Item -LiteralPath $marker -Force).Length -gt 4 -or
        [IO.File]::ReadAllText($marker) -cnotmatch '\A1(?:\r?\n)?\z') {
        throw 'The installed Bridge has an unsupported Add phone feature marker.'
    }
    Assert-SafeFile (Join-Path $Root 'app\CodexMobileBridge.exe')
    return $true
}

function Get-LegacyPairingShortcutArguments([string]$Address) {
    $pairScript = Join-Path $installPath 'pair.ps1'
    $arguments = '-NoProfile -STA -WindowStyle Hidden -ExecutionPolicy Bypass -File "{0}" -Cli "{1}" -Settings "{2}"' -f $pairScript, $cli, $settingsPath
    if ($Address) { $arguments += ' -Origin "' + $Address + '"' }
    return $arguments
}

function Set-PairingShortcut([switch]$CheckOnly, [switch]$NativePairing, [string]$PreviousOrigin) {
    $legacyTarget = Join-Path $PSHOME 'powershell.exe'
    $bridgeGui = Join-Path $installPath 'app\CodexMobileBridge.exe'
    $target = if ($NativePairing) { $bridgeGui } else { $legacyTarget }
    $arguments = if ($NativePairing) { '--add-phone --settings "{0}"' -f $settingsPath }
        else { Get-LegacyPairingShortcutArguments $phoneOrigin }
    $link = Join-Path $desktopFolder 'Pair Codex Mobile.lnk'
    $shell = New-Object -ComObject WScript.Shell
    $expectedHash = $null
    if (Test-Path -LiteralPath $link) {
        Assert-SafeFile $link
        $expectedHash = (Get-FileHash -LiteralPath $link).Hash
        $current = $shell.CreateShortcut($link)
        if ($current.WorkingDirectory -ne $installPath) {
            throw "Another shortcut already exists at $link."
        }
        if ($current.TargetPath -eq $target -and $current.Arguments -ceq $arguments) { return }
        if (-not $PSBoundParameters.ContainsKey('PreviousOrigin') -or $current.TargetPath -ne $legacyTarget -or
            $current.Arguments -cne (Get-LegacyPairingShortcutArguments $PreviousOrigin)) {
            throw "Another shortcut already exists at $link."
        }
    }
    if ($CheckOnly) { return }
    [IO.Directory]::CreateDirectory($desktopFolder) | Out-Null
    $temporary = Join-Path $desktopFolder ('.CodexMobile-' + [guid]::NewGuid().ToString('N') + '.lnk')
    $backup = $null
    try {
        $shortcut = $shell.CreateShortcut($temporary)
        $shortcut.TargetPath = $target
        $shortcut.Arguments = $arguments
        $shortcut.WorkingDirectory = $installPath
        $shortcut.Description = if ($NativePairing) { 'Add a phone to Codex Mobile Bridge' }
            else { 'Generate a one-time pairing code for Codex Mobile' }
        $shortcut.IconLocation = $bridgeGui + ',0'
        $shortcut.Save()
        $hash = (Get-FileHash -LiteralPath $temporary).Hash
        if ($expectedHash) {
            if ((Get-FileHash -LiteralPath $link).Hash -ne $expectedHash) { throw 'The pairing shortcut changed during Setup.' }
            $backup = $temporary + '.bak'
            [IO.File]::Replace($temporary, $link, $backup)
        } else {
            [IO.File]::Move($temporary, $link)
        }
        return @{ path = $link; hash = $hash; backup = $backup }
    }
    finally { [IO.File]::Delete($temporary) }
}

function Restore-PairingShortcut($Change) {
    Assert-SafeFile $Change.path
    if ((Get-FileHash -LiteralPath $Change.path).Hash -ne $Change.hash) { throw 'The pairing shortcut changed.' }
    if ($Change.backup) {
        [IO.File]::Replace($Change.backup, $Change.path, [NullString]::Value)
    } else {
        [IO.File]::Delete($Change.path)
    }
}

function Update-PairingOrigin($Saved, [string]$NewOrigin) {
    $phoneOrigin = Get-PhoneOrigin $NewOrigin
    if (-not $phoneOrigin) { throw 'Provide the new phone HTTPS address.' }
    $previousOrigin = [string]$Saved.origin
    $nativePairing = Test-NativePairingSupport $installPath
    $stage = $descriptor + '.' + [guid]::NewGuid().ToString('N') + '.tmp'
    $shortcutChange = $null
    try {
        if ($phoneOrigin -cne $previousOrigin) {
            $updated = $Saved.PSObject.Copy()
            $updated | Add-Member -NotePropertyName 'origin' -NotePropertyValue $phoneOrigin -Force
            Write-NewJson $stage $updated
        }
        $shortcutChange = Set-PairingShortcut -NativePairing:$nativePairing -PreviousOrigin $previousOrigin
        if ([IO.File]::Exists($stage)) { [IO.File]::Replace($stage, $descriptor, [NullString]::Value) }
    } catch {
        if ($shortcutChange) {
            try { Restore-PairingShortcut $shortcutChange }
            catch { Write-Warning 'Setup could not restore the previous shortcut. Retry the same HTTPS address to reconcile it.' }
        }
        throw
    }
    finally { [IO.File]::Delete($stage) }
    if ($shortcutChange.backup) {
        try { [IO.File]::Delete($shortcutChange.backup) }
        catch { Write-Warning "Setup could not remove the temporary backup at $($shortcutChange.backup)." }
    }
    return $phoneOrigin
}

function Open-SetupLock {
    $lockPath = Join-Path $base 'WindowsSetup.lock'
    if (Test-Path -LiteralPath $lockPath) { Assert-SafeFile $lockPath }
    try { return [IO.File]::Open($lockPath, [IO.FileMode]::OpenOrCreate, [IO.FileAccess]::ReadWrite, [IO.FileShare]::None) }
    catch [IO.IOException] { throw 'Another Codex Mobile Setup is running.' }
}

function Read-InstalledSetupProfile([switch]$ResolveStateDirectory) {
    Assert-SafePath $installPath
    foreach ($path in $settingsPath, $descriptor) { Assert-SafeFile $path }
    $saved = Get-Content -Raw -LiteralPath $descriptor | ConvertFrom-Json
    $settings = Get-Content -Raw -LiteralPath $settingsPath | ConvertFrom-Json
    $installedState = Join-Path $installPath 'bff'
    $adoption = $saved.PSObject.Properties['adoptedState']
    if ($adoption -and $adoption.Value -isnot [bool]) { throw 'The installed state adoption marker is invalid.' }
    if ($adoption -and $adoption.Value) {
        $declared = $saved.stateDirectory
        if ($declared -isnot [string] -or $declared -notmatch '\A[A-Za-z]:\\(?:[^<>:"/\\|?*\x00-\x1f]+\\)*\.local\\bff\z' -or
            $declared -match '[. ]\\') {
            throw 'Adopted Bridge state must use a normalized local .local\bff path.'
        }
        $installedState = [IO.Path]::GetFullPath($declared)
        $installedRoot = [IO.Path]::GetFullPath($installPath).TrimEnd('\')
        $drive = [IO.DriveInfo]::new([IO.Path]::GetPathRoot($installedState))
        if ($installedState -cne $declared -or $drive.DriveType -notin 'Fixed', 'Removable', 'Ram' -or
            $installedState -ieq $installedRoot -or $installedState.StartsWith($installedRoot + '\', [StringComparison]::OrdinalIgnoreCase) -or
            $installedRoot.StartsWith($installedState + '\', [StringComparison]::OrdinalIgnoreCase) -or
            -not [IO.Directory]::Exists($installedState) -or $saved.schema -isnot [int] -or
            $settings.schema -isnot [int] -or $settings.schema -ne 2 -or $settings.preview -isnot [bool] -or
            $settings.stateDirectory -isnot [string] -or $settings.protectedStateDirectory -isnot [string] -or
            $settings.stateDirectory -cne $installedState -or $settings.protectedStateDirectory -cne $installedState) {
            throw 'The installed Bridge did not verify its adopted state directory.'
        }
    }
    Assert-SafePath $installedState
    if ($saved.schema -ne 1 -or $cli -ne $saved.cli -or $settingsPath -ne $saved.settings -or
        $installedState -ne $saved.stateDirectory -or $installedState -ne $settings.stateDirectory -or
        (-not $ResolveStateDirectory -and $installedState -ne $state) -or $settings.preview -or
        (Join-Path $installPath 'runtime') -ne $settings.runtimeDirectory -or
        $nativeExecutable -ne $settings.codexExecutable -or $codexHome -ne $settings.codexHome -or
        'windows-install' -ne $settings.profileId) {
        throw 'An unknown installation occupies the target directory.'
    }
    return @{ launch = $saved; settings = $settings; stateDirectory = $installedState }
}

function Read-InstalledSetup {
    foreach ($path in (Join-Path $installPath 'app'), (Join-Path $installPath 'runtime')) { Assert-SafePath $path }
    Assert-SafeFile $cli
    $profile = Read-InstalledSetupProfile
    $profile.nativePairing = Test-NativePairingSupport $installPath
    if (-not $profile.nativePairing) { Assert-SafeFile (Join-Path $installPath 'pair.ps1') }
    return $profile
}

function Assert-InstalledRepairCompatibility($Settings, $Qualification) {
    if ($Settings.schema -ne 2 -or $Settings.protectedStateDirectory -ne $state -or
        $Settings.port -lt 1024 -or $Settings.port -gt 65535 -or $Settings.protectedPort -ne $Settings.port -or
        $Settings.nativeObservationMode -cne 'shared' -or $Settings.nativeEnabled -ne $true -or $Settings.startDaemon -ne $true) {
        throw 'The installed settings do not support this shared Desktop and Bridge repair.'
    }
    Assert-SafePath $launcherFolder
    $launcherConfig = Join-Path $launcherFolder 'launcher.json'
    Assert-SafeFile $launcherConfig
    $launcher = Get-Content -Raw -LiteralPath $launcherConfig | ConvertFrom-Json
    if ($launcher.descriptorPath -ne $descriptor -or $launcher.desktopVersion -isnot [string] -or
        $launcher.desktopVersion -cnotmatch '\A[0-9]{1,5}(\.[0-9]{1,5}){3}\z' -or
        $launcher.nativeSha256 -ne $Qualification.nativeSha256) {
        throw 'The installed shared Desktop launcher has an invalid Desktop baseline or does not match this profile and App Server.'
    }

    # Repair keeps the installed payload and uses its own runtime and CLI contract.
    foreach ($entry in 'app\CodexMobileBridge', 'app\CodexMobileBridge.Cli', 'runtime\CodexMobile.Server',
        'shared-launcher\SharedDesktopLauncher') {
        foreach ($extension in '.exe', '.dll', '.runtimeconfig.json') {
            Assert-SafeFile (Join-Path $installPath ($entry + $extension))
        }
    }
    Assert-WindowsRuntimePrerequisites -PayloadDirectory $installPath -AllowInstalledStandaloneRuntime
}

function Assert-CompatibleStartupReply($Reply) {
    $enabled = $Reply.startup.enabled
    $mode = if ($enabled) { 'startup-folder' } else { 'disabled' }
    if ($enabled -isnot [bool] -or $Reply.startup.mode -cne $mode -or
        $Reply.startup.autoRecovery -isnot [bool] -or $Reply.startup.autoRecovery -ne $enabled -or
        $Reply.supervision.state -cnotin 'notRunning', 'waiting', 'protected', 'stale', 'unverified') {
        throw 'The installed Bridge CLI did not report the supported Startup folder and supervisor status.'
    }
}

function Set-SetupLaunchShortcuts([switch]$CheckOnly) {
    Install-BridgeStartMenuShortcut -InstallDirectory $installPath -ProgramsFolder $programsFolder `
        -DesktopFolder $desktopFolder -StartupFolder $startupFolder -CheckOnly:$CheckOnly
}

function Invoke-SetupBridgeUpdate {
    . (Join-Path $PSScriptRoot 'desktop.ps1')
    . (Join-Path $PSScriptRoot 'update.ps1')
    Set-SetupLaunchShortcuts -CheckOnly
    $pin = Read-SetupAppServerPin $PSScriptRoot -Optional
    Assert-NoInterruptedAppServerUpdate $base
    if (Restore-InterruptedBridgeUpdate $pin) { Write-Host 'Recovered the previous Bridge. Continuing with the requested update.' }
    Invoke-InstalledBridgeUpdate (Read-InstalledSetup) -NativePin $pin
    Set-SetupLaunchShortcuts
}

function Assert-ExpectedAppServerPin($Pin) {
    if ($pinWasSpecified) {
        if ((-not $UpdateAppServer -and -not $PrepareAppServer) -or
            $ExpectedAppServerVersion -cne $Pin.version -or $ExpectedAppServerSha256 -cne $Pin.sha256) {
            throw 'The packaged App Server pin differs from the release you selected.'
        }
    }
}

function Write-ManagedAppServerCompatibility($Current, $Pin) {
    if ($Pin -and $Current.version -ceq $Pin.version -and $Current.sha256 -cne $Pin.sha256) {
        throw 'The selected App Server executable differs from the tested release.'
    }
    Write-Host "App Server $($Current.version) is managed by Codex."
    if ($Pin -and $Current.version -cne $Pin.version) {
        Write-Warning "App Server $($Current.version) has not been tested with this Bridge. The tested version is $($Pin.version)."
    }
}

function Invoke-RequestedSetupUpdate([switch]$ExistingBridge, [switch]$Bridge, [string]$PreparedDirectory, [string]$PayloadDirectory = $PSScriptRoot) {
    if ($Bridge -and -not $ExistingBridge) { throw 'Bridge Setup must already be installed for this Windows user.' }
    if (-not $Bridge) {
        . (Join-Path $PSScriptRoot 'desktop.ps1')
        . (Join-Path $PSScriptRoot 'update.ps1')
        if ($ExistingBridge) {
            $current = Read-SetupAppServerSelection $codexHome
            if (-not $current) { throw 'Managed App Server is missing. Install it through Codex before updating this Bridge.' }
            Write-ManagedAppServerCompatibility $current (Read-SetupAppServerPin $PayloadDirectory -Optional)
            return
        }
        $pin = Read-SetupAppServerPin $PayloadDirectory
        Assert-ExpectedAppServerPin $pin
        Assert-WindowsRuntimePrerequisites -PayloadDirectory $PayloadDirectory
        if ($PreparedDirectory) { $PreparedDirectory = Resolve-PreparedAppServerDirectory $PreparedDirectory }
    }

    [void][IO.Directory]::CreateDirectory($base)
    $lock = Open-SetupLock
    try {
        if ((Test-Path -LiteralPath $installPath) -ne $ExistingBridge.IsPresent) {
            throw 'The installed profile changed while Setup was open. Run Setup again.'
        }
        if ($Bridge) {
            $state = (Read-InstalledSetupProfile -ResolveStateDirectory).stateDirectory
            Invoke-SetupBridgeUpdate
        } else { Invoke-SetupAppServerInstall -Pin $pin -PayloadDirectory $PayloadDirectory -PreparedDirectory $PreparedDirectory }
    }
    finally { $lock.Dispose() }
}

function Invoke-ExistingPairingChoice {
    $lock = Open-SetupLock
    try {
        $profile = Read-InstalledSetupProfile -ResolveStateDirectory
        $state = $profile.stateDirectory
        $newOrigin = $Origin
        if (-not $originWasSpecified) {
            $current = Get-PhoneOrigin $profile.launch.origin
            if (-not $current) { $current = '(asked during pairing)' }
            Write-Host "Current phone HTTPS address: $current"
            $choice = Read-Host '[1] Repair shortcuts and startup (default)  [2] Change phone HTTPS address  [3] Update Bridge'
            if ($choice -in '', '1') { return $false }
            if ($choice -eq '3') {
                Invoke-SetupBridgeUpdate
                return $true
            }
            if ($choice -ne '2') { throw 'Choose 1 to repair, 2 to change the phone HTTPS address, or 3 to update Bridge.' }
            $newOrigin = Read-Host 'New phone HTTPS address (Enter to cancel)'
            if ([string]::IsNullOrWhiteSpace($newOrigin)) { return $true }
        }
        $installed = Read-InstalledSetup
        $address = Update-PairingOrigin $installed.launch $newOrigin
        Write-Host "Phone HTTPS address saved: $address"
        return $true
    }
    finally { $lock.Dispose() }
}

function Test-LocalCodexLbRuntime([string]$Root) {
    $configPath = Join-Path $Root 'runtime\appsettings.json'
    try {
        Assert-SafeFile $configPath
        $configuration = Get-Content -Raw -LiteralPath $configPath | ConvertFrom-Json
        return $configuration.Bff.Native.AccountMode -ceq 'local-codex-lb'
    }
    catch { return $false }
}

function Install-WindowsBridge {
    Assert-SetupPayload
    . (Join-Path $PSScriptRoot 'prerequisites.ps1')
    if (($Update -or $UpdateAppServer) -and $ValidateOnly) { throw 'Payload validation does not apply updates.' }
    if ($pinWasSpecified -and -not $UpdateAppServer -and -not $PrepareAppServer) {
        throw 'The expected pin requires an App Server operation.'
    }
    if ($PrepareAppServer -and (-not $NonInteractive -or -not $PreparedAppServerDirectory -or -not $pinWasSpecified -or
            $Update -or $UpdateAppServer -or $ValidateOnly -or $originWasSpecified -or $portWasSpecified -or
            $MobileAddress -or $AllowedPeers -or $ConfigureFirewall -or $LocalCodexLb)) {
        throw 'App Server preparation accepts only the verified cache directory and the expected release pin.'
    }
    if ($PreparedAppServerDirectory -and -not $UpdateAppServer -and -not $PrepareAppServer) {
        throw 'The prepared directory requires an App Server operation.'
    }
    if ($preparationCancelWasSpecified -and (-not $PrepareAppServer -or
            $PreparationCancelEvent -cnotmatch '\ALocal\\CodexMobile\.AppServerPrepare\.[a-f0-9]{32}\z')) {
        throw 'A valid local cancellation event requires App Server preparation.'
    }
    if ($ValidateOnly) {
        Assert-WindowsRuntimePrerequisites -PayloadDirectory $PSScriptRoot
        & (Join-Path $PSScriptRoot 'app\CodexMobileBridge.Cli.exe') --help | Out-Null
        if ($LASTEXITCODE -ne 0) { throw 'The Bridge CLI did not run with the installed .NET 10 runtimes.' }
        Write-Host 'Codex Mobile Setup payload validated.'
        return
    }
    if (-not [Environment]::Is64BitProcess -or [Environment]::OSVersion.Platform -ne [PlatformID]::Win32NT) {
        throw 'Run Setup on Windows x64.'
    }
    $identity = [Security.Principal.WindowsIdentity]::GetCurrent()
    try {
        $principal = [Security.Principal.WindowsPrincipal]::new($identity)
        if ($principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
            throw 'Run Setup as your normal signed-in Windows user. Setup requests elevation separately for the optional firewall rule.'
        }
    }
    finally { $identity.Dispose() }

    $codexHome = Join-Path ([Environment]::GetFolderPath('UserProfile')) '.codex'
    if ($PrepareAppServer) {
        . (Join-Path $PSScriptRoot 'desktop.ps1')
        . (Join-Path $PSScriptRoot 'update.ps1')
        $preparationPin = Read-SetupAppServerPin $PSScriptRoot
        Assert-ExpectedAppServerPin $preparationPin
        $current = Read-SetupAppServerSelection $codexHome
        if ($current) {
            Write-ManagedAppServerCompatibility $current $preparationPin
            return
        }
        $preparedDirectory = Resolve-PreparedAppServerDirectory $PreparedAppServerDirectory
        $cancel = $null
        try {
            if ($preparationCancelWasSpecified) {
                $cancel = [Threading.EventWaitHandle]::OpenExisting($PreparationCancelEvent, [Security.AccessControl.EventWaitHandleRights]::Synchronize)
            }
            Prepare-SetupAppServer $preparedDirectory $preparationPin $cancel
        }
        finally { if ($cancel) { $cancel.Dispose() } }
        return
    }

    $localAppData = [Environment]::GetFolderPath('LocalApplicationData')
    $desktopFolder = [Environment]::GetFolderPath('DesktopDirectory')
    $startupFolder = [Environment]::GetFolderPath('Startup')
    $programsFolder = [Environment]::GetFolderPath('Programs', 'DoNotVerify')
    $nativeExecutable = Join-Path $codexHome 'packages\app-server-daemon\current\bin\codex.exe'
    $base = Join-Path $localAppData 'CodexMobile'
    $installPath = Join-Path $base 'Windows'
    $state = Join-Path $installPath 'bff'
    $settingsPath = Join-Path $installPath 'bridge.settings.json'
    $descriptor = Join-Path $installPath 'launch.json'
    $launcherFolder = Join-Path $installPath 'shared-launcher'
    $cli = Join-Path $installPath 'app\CodexMobileBridge.Cli.exe'
    Assert-SafePath $installPath

    $existingAtStart = Test-Path -LiteralPath $installPath
    $operation = if ($Update) { 'Bridge update' }
        elseif ($UpdateAppServer -and $existingAtStart) { 'App Server check' }
        elseif ($UpdateAppServer) { 'Bridge installation with App Server prerequisite' }
        elseif ($existingAtStart) { 'repair' }
        else { 'installation' }
    Write-Host "Setup operation: $operation. Existing Bridge: $existingAtStart. Windows: $([Environment]::OSVersion.Version). PowerShell: $($PSVersionTable.PSVersion)."
    if (($Update -or ($UpdateAppServer -and $existingAtStart)) -and
        ($originWasSpecified -or $portWasSpecified -or $MobileAddress -or $AllowedPeers -or $ConfigureFirewall -or $LocalCodexLb)) {
        throw 'Use the installed update flags separately from installation and address options.'
    }
    if ($Update -or $UpdateAppServer) {
        Invoke-RequestedSetupUpdate -ExistingBridge:$existingAtStart -Bridge:$Update -PreparedDirectory $PreparedAppServerDirectory
        if ($existingAtStart) { return }
    }
    if ($existingAtStart -and $LocalCodexLb -and -not (Test-LocalCodexLbRuntime $installPath)) {
        throw 'Use the local codex-lb runtime update to enable this mode on an existing installation.'
    }
    $repairOptions = $portWasSpecified -or $MobileAddress -or $AllowedPeers -or $ConfigureFirewall
    if ($existingAtStart -and -not $repairOptions -and ($originWasSpecified -or -not $NonInteractive)) {
        if (Invoke-ExistingPairingChoice) { return }
    }

    if (-not $existingAtStart) { Assert-WindowsRuntimePrerequisites -PayloadDirectory $PSScriptRoot }
    . (Join-Path $PSScriptRoot 'desktop.ps1')
    $previousPin = if ($existingAtStart) { Read-InstalledAppServerPin $installPath $descriptor } else { $null }
    $qualification = Get-SharedDesktopQualification -DescriptorPath $descriptor -NativeExecutable $nativeExecutable `
        -NativePin (Read-SetupAppServerPin $PSScriptRoot -Optional) -PreviousNativePin $previousPin -CodexProfileDirectory $codexHome
    if (-not $NonInteractive -and -not (Test-Path -LiteralPath $settingsPath)) {
        if (-not $Origin) { $Origin = Read-Host 'Phone HTTPS origin for this PC (Enter to ask when pairing)' }
        if (-not $MobileAddress -and -not $AllowedPeers) {
            $MobileAddress = Read-Host 'This PC IP for an existing HTTPS router/proxy (Enter for loopback only)'
            if ($MobileAddress) {
                $AllowedPeers = Read-Host 'HTTPS router/proxy IPs allowed to reach this PC (comma-separated)'
                $ConfigureFirewall = (Read-Host 'Add the matching Windows Firewall rule? (y/N)') -match '^(y|yes)$'
            }
        }
    }
    $phoneOrigin = Get-PhoneOrigin $Origin
    $listener = Get-ProxyListener $MobileAddress $AllowedPeers
    if ($ConfigureFirewall -and -not $listener -and -not (Test-Path -LiteralPath $settingsPath)) {
        throw 'Firewall setup requires the explicit Bridge listener and HTTPS proxy IPs.'
    }

    [IO.Directory]::CreateDirectory($base) | Out-Null
    $lock = Open-SetupLock
    try {
        $existing = Test-Path -LiteralPath $installPath
        if ($existingAtStart -and -not $existing) { throw 'The installed profile moved while Setup was open. Run Setup again.' }
        if ($existing) { $state = (Read-InstalledSetupProfile -ResolveStateDirectory).stateDirectory }
        Assert-StartupAllowed $state
        if ($existing -and $LocalCodexLb -and -not (Test-LocalCodexLbRuntime $installPath)) {
            throw 'Use the local codex-lb runtime update to enable this mode on an existing installation.'
        }
        if ($existing) {
            $installed = Read-InstalledSetup
            $saved = $installed.launch
            $settings = $installed.settings
            Assert-InstalledRepairCompatibility $settings @{ nativeSha256 = $previousPin.sha256 }
            if (($Origin -and $phoneOrigin -ne $saved.origin) -or ($portWasSpecified -and $Port -ne $settings.port) -or
                ($listener -and -not (Test-MatchingListener $listener $settings.mobileListener))) {
                throw 'Setup repairs the original profile. Use its pairing shortcut and Bridge settings for an existing installation.'
            }
            $Port = $settings.port
            $phoneOrigin = $saved.origin
            $listener = $settings.mobileListener
            $pairingShortcutOptions = @{ NativePairing = $installed.nativePairing; PreviousOrigin = $phoneOrigin }
        } else {
            Assert-FreePort $Port $listener
            $pairingShortcutOptions = @{ NativePairing = $true }
        }

        Set-SetupLaunchShortcuts -CheckOnly
        Set-PairingShortcut -CheckOnly @pairingShortcutOptions
        if (-not $existing) {
            $stage = Join-Path $base ('Windows-stage-' + [guid]::NewGuid().ToString('N'))
            [IO.Directory]::CreateDirectory($stage) | Out-Null
            foreach ($relative in 'app', 'runtime', 'shared-launcher') {
                Copy-Item -LiteralPath (Join-Path $PSScriptRoot $relative) -Destination $stage -Recurse
            }
            if ($LocalCodexLb) {
                $runtimeConfigPath = Join-Path $stage 'runtime\appsettings.json'
                $runtimeConfig = Get-Content -Raw -LiteralPath $runtimeConfigPath | ConvertFrom-Json
                if ($null -eq $runtimeConfig.Bff) { Add-Member -InputObject $runtimeConfig -NotePropertyName Bff -NotePropertyValue ([pscustomobject]@{}) -Force }
                if ($null -eq $runtimeConfig.Bff.Native) { Add-Member -InputObject $runtimeConfig.Bff -NotePropertyName Native -NotePropertyValue ([pscustomobject]@{}) -Force }
                Add-Member -InputObject $runtimeConfig.Bff.Native -NotePropertyName AccountMode -NotePropertyValue 'local-codex-lb' -Force
                [IO.File]::WriteAllText($runtimeConfigPath, ($runtimeConfig | ConvertTo-Json -Depth 32))
            }
            $readme = Join-Path $PSScriptRoot 'README.md'
            if (Test-Path -LiteralPath $readme -PathType Leaf) { Copy-Item -LiteralPath $readme -Destination $stage }
            $relay = (Get-Content -Raw -LiteralPath (Join-Path $PSScriptRoot 'push-public.json') | ConvertFrom-Json).relayOrigin
            $configuration = @{
                schema = 2; preview = $false; port = $Port; protectedPort = $Port
                profileId = 'windows-install'; stateDirectory = $state; protectedStateDirectory = $state
                protectedStateDirectories = @((Join-Path $base 'legacy-bff'))
                runtimeDirectory = (Join-Path $installPath 'runtime'); codexExecutable = $nativeExecutable; codexHome = $codexHome
                nativeEnabled = $true; startDaemon = $true; nativeObservationMode = 'shared'
                pushRelay = $relay; mobileListener = $listener
            }
            Write-NewJson (Join-Path $stage 'bridge.settings.json') $configuration
            Write-NewJson (Join-Path $stage 'launch.json') @{
                schema = 1; cli = $cli; settings = $settingsPath; stateDirectory = $state; origin = $phoneOrigin
            }
            Write-NewJson (Join-Path $stage 'shared-launcher\launcher.json') @{
                descriptorPath = $qualification.descriptorPath; desktopVersion = $qualification.desktopVersion
                nativeSha256 = $qualification.testedNativePin.sha256; nativeVersion = $qualification.testedNativePin.version
            }
            [IO.Directory]::Move($stage, $installPath)
        }

        $before = Invoke-BridgeCli @('status') -AllowUnavailable
        if ($before) { Assert-OwnedBridge $before.status }
        $startup = Invoke-BridgeCli @('startup', 'status')
        Assert-CompatibleStartupReply $startup
        $pairLink = $null
        try {
            $registrationResult = Invoke-BridgeCli @('startup', 'enable')
            if (-not $registrationResult.startup.enabled) { throw 'Bridge logon registration was not confirmed.' }
            if ($before -and $registrationResult.supervision.state -eq 'notRunning') {
                Start-Process -FilePath (Join-Path $installPath 'app\CodexMobileBridge.exe') -WindowStyle Hidden -ArgumentList (
                    '--background --supervise --settings "{0}"' -f $settingsPath)
            }
            $status = Wait-Bridge
            if ($status.backend.phase -eq 'ready') {
                $probeLauncher = Join-Path $launcherFolder 'SharedDesktopLauncher.exe'
                $probeArguments = '--preflight'
                if ($existing -and $selectionAhead) {
                    $probeLauncher = Join-Path $PSScriptRoot 'shared-launcher\SharedDesktopLauncher.exe'
                    $probeArguments = '--preflight "{0}"' -f (Join-Path $launcherFolder 'launcher.json')
                }
                $probe = Start-Process -FilePath $probeLauncher -ArgumentList $probeArguments -WindowStyle Hidden -Wait -PassThru
                try {
                    if ($probe.ExitCode -ne 0) { throw 'The shared Desktop launcher could not verify the managed App Server. See shared-launcher\preflight-status.json.' }
                }
                finally { $probe.Dispose() }
            }
            $pairLink = Set-PairingShortcut @pairingShortcutOptions
            Set-SetupLaunchShortcuts
        } catch {
            if ($pairLink) {
                try { Restore-PairingShortcut $pairLink }
                catch { Write-Warning 'Setup could not restore the previous pairing shortcut.' }
            }
            if (-not $startup.startup.enabled) {
                try { Invoke-BridgeCli @('startup', 'disable') | Out-Null }
                catch { Write-Warning 'Setup could not remove its incomplete Bridge logon registration.' }
            }
            if (-not $before) {
                try {
                    $started = Invoke-BridgeCli @('status') -AllowUnavailable
                    if ($started) {
                        Assert-OwnedBridge $started.status
                        Invoke-BridgeCli @('--expected-host', $started.status.hostInstance, 'quit') | Out-Null
                    }
                } catch { Write-Warning 'Setup could not confirm the new Bridge stopped. Its installed files and data were retained.' }
            }
            throw
        }
        if ($pairLink.backup) {
            try { [IO.File]::Delete($pairLink.backup) }
            catch { Write-Warning "Setup could not remove the temporary backup at $($pairLink.backup)." }
        }

        if ($ConfigureFirewall) {
            if (-not $listener) { throw 'The installed profile has no proxy listener for a firewall rule.' }
            Set-ProxyFirewall $listener $Port
        }
        $completed = if ($existing) { 'Repaired' } else { 'Installed' }
        Write-Host "$completed for this Windows user. Bridge is supervised on port $Port ($($status.backend.phase))."
        if ($status.backend.phase -eq 'waitingForCodex') {
            if (Test-LocalCodexLbRuntime $installPath) { Write-Host 'Check that codex-lb is the selected provider for the shared App Server.' }
            else { Write-Host 'Sign in to Codex Desktop to finish connecting the source.' }
        }
        Write-Host 'Select Start ChatGPT Desktop in Bridge. If Desktop is already open in ordinary mode, use Restart in shared mode in Bridge when your work is finished.'
        Write-Host 'After HTTPS is configured, open Pair Codex Mobile on the desktop to connect your phone.'
    }
    finally { $lock.Dispose() }
}

function Write-SetupFailureDetails([Management.Automation.ErrorRecord]$Failure) {
    Write-Host $Failure.Exception.Message -ForegroundColor Red
    $exception = $Failure.Exception
    for ($depth = 0; $exception -and $depth -lt 6; $depth++) {
        Write-Host ('Exception {0}: {1} (0x{2:X8}).' -f ($depth + 1), $exception.GetType().FullName, $exception.HResult)
        $exception = $exception.InnerException
    }
    if ($Failure.ScriptStackTrace) { Write-Host $Failure.ScriptStackTrace }
}

if ($MyInvocation.InvocationName -ne '.') {
    $result = 0
    try { Install-WindowsBridge }
    catch {
        if ($PrepareAppServer -or $ValidateOnly) { Write-Host $_.Exception.Message -ForegroundColor Red }
        else { Write-SetupFailureDetails $_ }
        $result = 1
    }
    if (-not $NonInteractive -and -not $ValidateOnly) { Read-Host 'Press Enter to close Setup' | Out-Null }
    exit $result
}
