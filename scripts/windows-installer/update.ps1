. (Join-Path $PSScriptRoot 'shutdown.ps1')
. (Join-Path $PSScriptRoot 'app-server-cache.ps1')

function Read-BridgeRelease([string]$App, [switch]$Optional) {
    $file = Join-Path $App 'bridge-release.version'
    if ($Optional -and -not (Test-Path -LiteralPath $file)) { return $null }
    Assert-SafeFile $file
    if ((Get-Item -LiteralPath $file -Force).Length -gt 64) { throw 'The Bridge release marker is invalid.' }
    $name = [IO.File]::ReadAllText($file).Trim()
    if ($name -cnotmatch '\A(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)(?:-preview\.([1-9][0-9]*))?\z') {
        throw 'The Bridge release marker is invalid.'
    }
    $preview = if ($Matches[4]) { [int]$Matches[4] } else { $null }
    return @{ name = $name; version = [version]::new([int]$Matches[1], [int]$Matches[2], [int]$Matches[3]); preview = $preview }
}

function Test-OlderBridgeRelease($Candidate, $Installed) {
    if ($Candidate.version -ne $Installed.version) { return $Candidate.version -lt $Installed.version }
    if ($null -eq $Candidate.preview) { return $false }
    return $null -eq $Installed.preview -or $Candidate.preview -lt $Installed.preview
}

function Get-UpdateInventory([string]$Directory, [switch]$IgnoreRuntimeSettings, [switch]$Launcher, [switch]$IgnoreLauncherConfiguration) {
    Assert-SafePath $Directory
    $result = foreach ($entry in Get-ChildItem -LiteralPath $Directory -Force -Recurse) {
        if ($entry.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'A Bridge package directory contains a linked entry.' }
        if (-not $entry.PSIsContainer) {
            $relative = $entry.FullName.Substring($Directory.Length + 1)
            if ($IgnoreRuntimeSettings -and $entry.DirectoryName -ieq $Directory -and $entry.Name -like 'appsettings*.json') { continue }
            if ($Launcher -and $relative -iin 'status.json', 'preflight-status.json') { continue }
            if ($IgnoreLauncherConfiguration -and $relative -ieq 'launcher.json') { continue }
            "$(Get-UpdateHash $entry.FullName) $relative"
        }
    }
    return ($result | Sort-Object -CaseSensitive) -join "`n"
}

function Get-UpdateHash([string]$Path) { Assert-SafeFile $Path; return (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash }

function Copy-UpdateLauncherStatus([string]$Source, [string]$Destination) {
    Assert-SafePath $Source
    Assert-SafePath $Destination
    if (Get-ChildItem -LiteralPath $Destination -Filter 'status.json' -Force) {
        throw 'The Bridge package contains a mutable launcher status.'
    }
    $entry = Get-ChildItem -LiteralPath $Source -Filter 'status.json' -Force
    if (-not $entry) { return }
    Assert-SafeFile $entry.FullName
    if ($entry.Length -gt 32768) { throw 'The installed launcher status is too large to preserve.' }
    $hash = Get-UpdateHash $entry.FullName
    $written = $entry.LastWriteTimeUtc
    $target = Join-Path $Destination 'status.json'
    # A legacy shared-owner receipt uses the last-write time to reject PID reuse.
    [IO.File]::Copy($entry.FullName, $target)
    [IO.File]::SetLastWriteTimeUtc($target, $written)
    if ((Get-UpdateHash $target) -cne $hash -or [IO.File]::GetLastWriteTimeUtc($target) -ne $written) {
        throw 'The installed launcher status could not be preserved.'
    }
}

function Open-UpdateLauncherLease([switch]$AppServerUpdate) {
    $identity = [Security.Principal.WindowsIdentity]::GetCurrent()
    try { $sid = $identity.User.Value }
    finally { $identity.Dispose() }
    # Keep the same per-user object alive as the shared Desktop launcher.
    $created = $false
    $lease = [Threading.Mutex]::new($false, "Local\CodexMobile.SharedDesktop.$sid", [ref]$created)
    if (-not $created) {
        $lease.Dispose()
        if ($AppServerUpdate) { throw 'Close Codex Desktop and wait for its shared launcher to exit before updating App Server.' }
        throw 'The shared Desktop launcher is open. Exit it when its work has finished, then retry Setup.'
    }
    return $lease
}

function Get-UpdateTextDigest([string]$Text) {
    $sha = [Security.Cryptography.SHA256]::Create()
    try { return [BitConverter]::ToString($sha.ComputeHash([Text.Encoding]::UTF8.GetBytes($Text))).Replace('-', '') }
    finally { $sha.Dispose() }
}

function Read-UpdateStartupShortcutHash {
    Assert-SafePath $startupFolder
    $scope = (Get-UpdateTextDigest ([IO.Path]::GetFullPath($state).TrimEnd('\').ToUpperInvariant())).ToLowerInvariant()
    $shortcut = Join-Path $startupFolder "CodexMobileBridge-$scope.lnk"
    if (Test-Path -LiteralPath $shortcut) { return Get-UpdateHash $shortcut }
    return $null
}

function Write-UpdateTransition([string]$Directory, $Transition) {
    $pending = Join-Path $Directory 'transition.pending'
    $record = Join-Path $Directory 'transition.json'
    $bytes = [Text.Encoding]::UTF8.GetBytes(($Transition | ConvertTo-Json -Depth 6))
    $stream = [IO.FileStream]::new($pending, [IO.FileMode]::CreateNew, [IO.FileAccess]::Write, [IO.FileShare]::None, 4096,
        [IO.FileOptions]::WriteThrough)
    try { $stream.Write($bytes, 0, $bytes.Length); $stream.Flush($true) }
    finally { $stream.Dispose() }
    [IO.File]::Move($pending, $record)
}

function Get-UpdateProcess([int]$ProcessId, [string]$Image) {
    $process = Get-Process -Id $ProcessId -ErrorAction Stop
    if ($process.Path -ine $Image -or $process.SessionId -ne (Get-Process -Id $PID).SessionId) {
        $process.Dispose()
        throw 'The installed process owner could not be verified.'
    }
    $null = $process.Handle
    return $process
}

function Test-UpdateProcessExited([int]$ProcessId) {
    try { $process = [Diagnostics.Process]::GetProcessById($ProcessId) }
    catch [ArgumentException] { return $true }
    try { return $process.HasExited }
    finally { $process.Dispose() }
}

function Read-UpdateJson([string]$Path, [long]$Limit) {
    Assert-SafeFile $Path
    if ((Get-Item -LiteralPath $Path -Force).Length -gt $Limit) { throw 'An installed Bridge record is too large.' }
    try { return [IO.File]::ReadAllText($Path) | ConvertFrom-Json }
    catch { throw 'An installed Bridge record could not be decoded.' }
}

function Read-UpdatePairing([string]$StateDirectory) {
    $pairs = Read-UpdateJson (Join-Path $StateDirectory 'devices.json') (8MB)
    if (-not $pairs.serverId -or -not $pairs.accountEpoch -or $null -eq $pairs.devices) {
        throw 'The installed pairing identity could not be verified.'
    }
    $ids = @($pairs.devices | ForEach-Object {
        if (-not $_.id -or -not $_.refreshHash -or $_.revoked -isnot [bool]) { throw 'The installed pairing record is invalid.' }
        [pscustomobject]@{ id = $_.id; refreshHash = $_.refreshHash; revoked = $_.revoked }
    } | Sort-Object id)
    return [ordered]@{ serverId = $pairs.serverId; accountEpoch = $pairs.accountEpoch; devices = $ids } | ConvertTo-Json -Compress -Depth 4
}

function Read-UpdateStartup {
    $result = Invoke-BridgeCli @('startup', 'status')
    Assert-CompatibleStartupReply $result
    return $result
}

function Assert-UpdateStartup($Current, $Expected, $Status) {
    if ($Current.startup.enabled -ne $Expected.startup.enabled -or $Current.startup.mode -cne $Expected.startup.mode -or
        $Current.startup.autoRecovery -ne $Expected.startup.autoRecovery) { throw 'The installed Bridge startup setting changed.' }
    if ($Current.startup.enabled -and $Status) {
        if ($Current.supervision.state -cne 'protected' -or $Current.supervision.hostPid -ne $Status.hostPid -or
            $Current.supervision.hostInstance -cne $Status.hostInstance -or -not $Current.supervision.supervisorPid) {
            throw 'The installed Bridge supervisor could not be verified.'
        }
    } elseif ($Current.supervision.state -cne 'notRunning') { throw 'The Bridge supervisor state could not be verified.' }
}

function Read-UpdateController {
    $current = (Invoke-BridgeCli @('status') -AllowUnavailable).status
    if ($current) { Assert-OwnedBridge $current }
    return $current
}

function Resolve-UpdateControllerBoundary($Status, $Startup) {
    $current = Read-UpdateDrainController $Status -Discover
    $observedStartup = Read-UpdateStartup
    if (-not $current) {
        $current = Read-UpdateDrainController $Status -Discover
        if ($current) { $observedStartup = Read-UpdateStartup }
    }
    Assert-UpdateStartup $observedStartup $Startup $current
    if ($current) {
        if (-not $Status) { Write-Host "Bridge responded after initial discovery: $(Format-UpdateController $current)." }
        Assert-UpdateKnownControllers $current $observedStartup
        if ($current.backend.processId -and -not (Test-UpdateBackendMissing $current.backend.processId)) {
            Assert-UpdateStorage $current.backend.processId
        }
        return $current
    }
    Repair-StaleUpdateOwnership $Startup
    Assert-UpdateControllersAbsent
}

function Read-UpdateBackend([string]$Route, [int]$BackendId) {
    $leaseFile = Join-Path $state 'instance.lock'
    $adminFile = Join-Path $state 'admin.json'
    $leaseHash = Get-UpdateHash $leaseFile
    $adminHash = Get-UpdateHash $adminFile
    $lease = Read-UpdateJson $leaseFile 1024
    $admin = Read-UpdateJson $adminFile 4096
    $listeners = @(Get-NetTCPConnection -LocalAddress '127.0.0.1' -LocalPort $Port -State Listen -ErrorAction Stop)
    if ($lease.pid -ne $BackendId -or $admin.pid -ne $BackendId -or $lease.port -ne $Port -or $admin.port -ne $Port -or
        $listeners.Count -ne 1 -or $listeners[0].OwningProcess -ne $BackendId -or $admin.token -cnotmatch '\A[a-f0-9]{64}\z') {
        throw 'The Bridge loopback owner changed during the update.'
    }
    Add-Type -AssemblyName System.Net.Http
    $handler = [Net.Http.HttpClientHandler]::new()
    $handler.UseProxy = $false
    $handler.UseCookies = $false
    $handler.AllowAutoRedirect = $false
    $client = [Net.Http.HttpClient]::new($handler)
    $client.Timeout = [TimeSpan]::FromSeconds(5)
    $client.MaxResponseContentBufferSize = 32768
    try {
        $client.DefaultRequestHeaders.Add('X-PC-Admin', $admin.token)
        $response = $client.GetAsync("http://127.0.0.1:$Port/internal/$Route").GetAwaiter().GetResult()
        try {
            if (-not $response.IsSuccessStatusCode -and
                ($Route -cne 'readiness' -or $response.StatusCode -ne [System.Net.HttpStatusCode]::ServiceUnavailable)) {
                throw 'The installed Bridge refused its authenticated diagnostic request.'
            }
            $body = $response.Content.ReadAsStringAsync().GetAwaiter().GetResult()
        }
        finally { $response.Dispose() }
        $listeners = @(Get-NetTCPConnection -LocalAddress '127.0.0.1' -LocalPort $Port -State Listen -ErrorAction Stop)
        if ($listeners.Count -ne 1 -or $listeners[0].OwningProcess -ne $BackendId -or
            (Get-UpdateHash $leaseFile) -cne $leaseHash -or (Get-UpdateHash $adminFile) -cne $adminHash) {
            throw 'The Bridge loopback owner changed during the update.'
        }
        return $body | ConvertFrom-Json
    }
    catch { throw "The installed Bridge could not confirm $Route." }
    finally { $client.Dispose() }
}

function Assert-UpdateStorage([int]$BackendId) {
    $storage = (Read-UpdateBackend 'storage' $BackendId).storage
    foreach ($entry in @(
        @{ store = $storage.journals.operations; field = 'hotUnknownRecords' },
        @{ store = $storage.journals.branches; field = 'hotUnknownRecords' },
        @{ store = $storage.queueClaims; field = 'originals' },
        @{ store = $storage.uploads; field = 'incompleteTransfers' }
    )) {
        $value = $entry.store.counts.($entry.field)
        # These counts describe recovery data on disk. The hosted shutdown
        # drains live operations before the backup and retains their receipts.
        if ($entry.store.available -ne $true -or $null -eq $value -or $value -lt 0) {
            throw 'Setup could not verify the installed Bridge recovery data.'
        }
    }
}

function Assert-UpdateIdle([switch]$AppServerUpdate, [string]$PackagedAppServerSha256, [string]$SelectedAppServerSha256) {
    $launcherConfig = Join-Path $launcherFolder 'launcher.json'
    $action = if ($AppServerUpdate) { '--check-app-server-update-idle' } else { '--check-update-idle' }
    $arguments = '{0} "{1}"' -f $action, $launcherConfig
    if ($PackagedAppServerSha256) {
        if ($AppServerUpdate -or $PackagedAppServerSha256 -cnotmatch '\A[a-f0-9]{64}\z') { throw 'The packaged App Server pin is invalid.' }
        $arguments += " --packaged-app-server-sha256 $PackagedAppServerSha256"
    }
    if ($SelectedAppServerSha256) {
        if (-not $AppServerUpdate -or $SelectedAppServerSha256 -cnotmatch '\A[a-f0-9]{64}\z') { throw 'The selected App Server digest is invalid.' }
        $arguments += " --selected-app-server-sha256 $SelectedAppServerSha256"
    }
    $inspection = Invoke-SetupShutdownInspection $PayloadDirectory $arguments
    if (-not $inspection.succeeded) {
        if ($inspection.message) { throw $inspection.message }
        throw "The App Server work check exited with code $($inspection.exitCode) before Setup confirmed that affected work had finished."
    }
}

function Get-TestedAppServerExecutable($Pin) {
    return Join-Path $codexHome "packages\app-server-daemon\releases\$($Pin.version)-x86_64-pc-windows-msvc\bin\codex.exe"
}

function Get-UpdateDaemon($Qualification, $PriorPin, [string]$ExpectedBinary = $Qualification.untestedSelection.binary,
    [switch]$AllowStopped) {
    if ($AllowStopped -and (Test-SetupAppServerStopped -PayloadDirectory $PayloadDirectory)) { return $null }
    $record = Read-UpdateJson (Join-Path $codexHome 'app-server-daemon\daemon.pid') 32768
    $daemon = Get-Process -Id ([int]$record.pid) -ErrorAction Stop
    try {
        $releaseRoot = Join-Path $codexHome 'packages\app-server-daemon\releases'
        $prefix = $releaseRoot.TrimEnd('\') + '\'
        if (-not $daemon.Path -or -not $daemon.Path.StartsWith($prefix, [StringComparison]::OrdinalIgnoreCase) -or
            [IO.Path]::GetFileName($daemon.Path) -cne 'codex.exe' -or $daemon.SessionId -ne (Get-Process -Id $PID).SessionId -or
            $daemon.StartTime.ToUniversalTime().ToFileTimeUtc().ToString() -cne [string]$record.processStartTime) {
            throw 'The running managed App Server could not be verified.'
        }
        Assert-SafePath (Split-Path -Parent $daemon.Path)
        $hash = Get-UpdateHash $daemon.Path
        $matchesSelection = $hash -ieq $Qualification.nativeSha256 -and (-not $ExpectedBinary -or $daemon.Path -ieq $ExpectedBinary)
        $matchesPrior = $PriorPin -and $hash -ieq $PriorPin.sha256 -and $daemon.Path -ieq (Get-TestedAppServerExecutable $PriorPin)
        if (-not $matchesSelection -and -not $matchesPrior) { throw 'The running managed App Server could not be verified.' }
        $null = $daemon.Handle
        return $daemon
    }
    catch { $daemon.Dispose(); throw }
}

function Test-SelectedAppServerRequalification($Qualification, $InstalledPin, $PackagedPin) {
    return $PackagedPin -and $Qualification.nativeVersion -ceq $PackagedPin.version -and
        $Qualification.nativeSha256 -ceq $PackagedPin.sha256 -and [version]$InstalledPin.version -lt [version]$PackagedPin.version
}

function Confirm-UnchangedManagedAppServer($Expected, $Qualification, $OriginalDaemon, $PriorPin, [switch]$VerifyReportedVersion) {
    $selected = Assert-CurrentAppServerSelection $Expected
    $daemon = Get-UpdateDaemon $Qualification $PriorPin -ExpectedBinary $selected.binary
    try {
        if ($OriginalDaemon -and ($OriginalDaemon.HasExited -or $daemon.Id -ne $OriginalDaemon.Id -or $daemon.StartTime -ne $OriginalDaemon.StartTime)) {
            throw 'The running App Server changed during Bridge update.'
        }
        if ($VerifyReportedVersion) { Confirm-ManagedAppServerRunning $codexHome $selected }
    }
    finally { $daemon.Dispose() }
}

function Find-UpdateUnexpectedProcesses([int[]]$Expected) {
    $session = (Get-Process -Id $PID).SessionId
    $serverImage = Join-Path $runtime 'CodexMobile.Server.exe'
    foreach ($process in Get-Process -Name 'CodexMobileBridge', 'CodexMobile.Server' -ErrorAction SilentlyContinue) {
        try {
            if (-not $process.HasExited -and $process.SessionId -eq $session -and
                (-not $process.Path -or ($process.Path -iin $bridgeImage, $serverImage -and $process.Id -notin $Expected))) {
                $process.Id
            }
        }
        finally { $process.Dispose() }
    }
}

function Assert-UpdateProcessSet([int[]]$Expected) {
    $unexpected = @(Find-UpdateUnexpectedProcesses $Expected)
    if ($unexpected.Count) { throw "Additional installed Bridge processes or inaccessible process paths (PIDs $($unexpected -join ', '))." }
}

function Assert-UpdateKnownControllers($Status, $Startup) {
    $expected = @($Status.hostPid, $Status.backend.processId)
    if ($Startup.startup.enabled) { $expected += $Startup.supervision.supervisorPid }
    Assert-UpdateProcessSet $expected
}

function Assert-UpdateBackendStopped([switch]$AllowStale, [switch]$RecoveryGuardHeld) {
    if (-not $RecoveryGuardHeld -and (Test-Path -LiteralPath (Join-Path $state '.instance-recovery'))) {
        throw 'The Bridge state recovery guard is present. Setup preserved it and the ownership records.'
    }
    foreach ($name in 'admin.json', 'instance.lock') {
        if ($AllowStale) { $null = Read-StaleUpdateOwnership $name }
        elseif (Test-Path -LiteralPath (Join-Path $state $name)) {
            throw "Bridge retained $name after shutdown. Leave it in place for reconciliation."
        }
    }
    Assert-FreePort $Port $installed.settings.mobileListener
}

function Test-UpdateBackendMissing([int]$BackendId) {
    if ($BackendId -le 0 -or (Test-Path -LiteralPath (Join-Path $state 'instance.lock')) -or
        (Test-Path -LiteralPath (Join-Path $state 'admin.json')) -or -not (Test-UpdateProcessExited $BackendId)) { return $false }
    Assert-UpdateBackendStopped
    return $true
}

function Assert-UpdateControllersAbsent {
    for ($pass = 0; $pass -lt 2; $pass++) {
        Assert-UpdateProcessSet @()
        if (Invoke-BridgeCli @('status') -AllowUnavailable) { throw 'The installed Bridge started while Setup was checking that it had stopped.' }
        foreach ($name in 'instance.lock', 'admin.json', '.instance-recovery') {
            if (Test-Path -LiteralPath (Join-Path $state $name)) { throw "Bridge state is not clear for update: $name is present." }
        }
        Assert-FreePort $Port $installed.settings.mobileListener
        if ($pass -eq 0) { Start-Sleep -Milliseconds 250 }
    }
}

function Read-StaleUpdateOwnership([string]$Name) {
    $file = Join-Path $state $Name
    if (-not (Test-Path -LiteralPath $file)) { return }
    Assert-SafeFile $file
    $entry = Get-Item -LiteralPath $file -Force
    if ($entry.Length -gt 1024) { throw "Bridge ownership record $Name is too large to verify." }
    $created = $entry.CreationTimeUtc
    $written = $entry.LastWriteTimeUtc
    $hash = Get-UpdateHash $file
    $record = Read-UpdateJson $file 1024
    if ($record.pid -isnot [int] -or $record.pid -le 0 -or $record.port -isnot [int] -or $record.port -ne $Port -or
        $record.PSObject.Properties['kind'] -or ($Name -ceq 'admin.json' -and
            ($record.token -isnot [string] -or $record.token -cnotmatch '\A[a-f0-9]{64}\z'))) {
        throw "Setup could not verify an ordinary Bridge ownership record in $Name for port $Port. The record was preserved."
    }
    $process = $null
    $identity = $null
    try { $process = [Diagnostics.Process]::GetProcessById($record.pid) }
    catch [ArgumentException] { }
    if ($process) {
        try {
            if (-not $process.HasExited) {
                try {
                    $image = $process.ProcessName
                    $started = $process.StartTime.ToUniversalTime()
                }
                catch { throw "Bridge ownership record $Name names a running PID $($record.pid). Its image name or start time could not be verified. The record was preserved." }
                $identity = "PID $($record.pid) ($image), started $($started.ToString('o')); record created $($created.ToString('o')), written $($written.ToString('o'))"
                # Leave room for filesystem timestamp rounding. A known Bridge host or backend can still own the state.
                $bridgeProcess = $image -iin 'CodexMobileBridge', 'CodexMobile.Server', 'CodexMobile.AcceptanceHost', 'dotnet', 'node'
                if (-not $image -or $bridgeProcess -or ($started - $created).TotalSeconds -le 3 -or ($started - $written).TotalSeconds -le 3) {
                    throw "Bridge ownership record $Name names a running $identity. The record was preserved."
                }
            }
        }
        finally { $process.Dispose() }
    }
    $entry = Get-Item -LiteralPath $file -Force
    if ($entry.CreationTimeUtc -ne $created -or $entry.LastWriteTimeUtc -ne $written -or (Get-UpdateHash $file) -cne $hash) {
        throw "Bridge ownership record $Name changed during inspection."
    }
    if ($identity) { Write-Host "Bridge ownership record $Name refers to an earlier process. Windows reused $identity." }
    else { Write-Host "Bridge ownership record $Name names a stopped PID $($record.pid) on port $Port." }
    return @{ file = $file; name = $Name; hash = $hash; created = $created; written = $written }
}

function Repair-StaleUpdateOwnership($Startup) {
    $names = 'admin.json', 'instance.lock'
    if (-not ($names | Where-Object { Test-Path -LiteralPath (Join-Path $state $_) })) { return }
    Assert-UpdateProcessSet @()
    Assert-FreePort $Port $installed.settings.mobileListener
    Assert-SafePath $state
    $guard = Join-Path $state '.instance-recovery'
    if (Test-Path -LiteralPath $guard) { throw 'The Bridge state recovery guard is present. Setup preserved it and the ownership records.' }
    $stale = @($names | ForEach-Object { Read-StaleUpdateOwnership $_ })
    if (-not $stale.Count) { return }
    $archive = Join-Path (Join-Path $state '.backups') ('setup-owner-' + [guid]::NewGuid().ToString('N'))
    Assert-SafePath $archive
    $newGuard = Join-Path $archive 'guard'
    [void][IO.Directory]::CreateDirectory($newGuard)
    # An exclusive same-volume rename uses the same guard as the server and the snapshot command.
    [IO.Directory]::Move($newGuard, $guard)
    try {
        Assert-UpdateStartup (Read-UpdateStartup) $Startup $null
        if (Read-UpdateController) { throw 'Bridge responded while Setup was reconciling stopped ownership records.' }
        Assert-UpdateProcessSet @()
        Assert-FreePort $Port $installed.settings.mobileListener
        $confirmed = @($names | ForEach-Object { Read-StaleUpdateOwnership $_ })
        if ($confirmed.Count -ne $stale.Count) { throw 'Bridge ownership records changed before archival.' }
        for ($index = 0; $index -lt $stale.Count; $index++) {
            if ($confirmed[$index].name -cne $stale[$index].name -or $confirmed[$index].hash -cne $stale[$index].hash -or
                $confirmed[$index].created -ne $stale[$index].created -or $confirmed[$index].written -ne $stale[$index].written) {
                throw 'Bridge ownership records changed before archival.'
            }
        }
        foreach ($record in $stale) { [IO.File]::Move($record.file, (Join-Path $archive $record.name)) }
        Write-Host "Archived stopped Bridge ownership records at $archive."
    }
    finally { [IO.Directory]::Delete($guard) }
}

function Format-UpdateController($Status) {
    if (-not $Status) { return 'no tray reported' }
    $backend = if ($Status.backend.processId) { $Status.backend.processId } else { 'none' }
    return "tray PID $($Status.hostPid), backend PID $backend, phase $($Status.backend.phase)"
}

function Read-UpdateDrainController($Status, [switch]$Discover) {
    $deadline = [datetime]::UtcNow.AddSeconds(12)
    $waiting = $false
    do {
        $observed = Read-UpdateController
        if (-not $observed) {
            $unresponsive = if ($Discover) { @(Find-UpdateUnexpectedProcesses @()) }
            if (-not $unresponsive) { return $null }
            if (-not $waiting) {
                Write-Host "Waiting for the installed Bridge control channel (PIDs $($unresponsive -join ', '))."
                $waiting = $true
            }
            Start-Sleep -Milliseconds 250
            continue
        }
        $changed = $Status -and ($observed.hostInstance -cne $Status.hostInstance -or $observed.hostPid -ne $Status.hostPid)
        if ($changed -or ($Status -and -not $waiting -and
                ($observed.backend.phase -cne $Status.backend.phase -or $observed.backend.processId -ne $Status.backend.processId))) {
            Write-Host "Bridge snapshot at staging: $(Format-UpdateController $Status). Current: $(Format-UpdateController $observed)."
        }
        if ($changed) {
            throw 'The installed Bridge tray changed before Setup could stop it. Retry Setup.'
        }
        if ($observed.backend.phase -cnotin 'starting', 'recovering') {
            if ($waiting) { Write-Host "Bridge settled: $(Format-UpdateController $observed)." }
            return $observed
        }
        if (-not $waiting) {
            Write-Host "Waiting for the Bridge backend: $(Format-UpdateController $observed)."
            $waiting = $true
        }
        Start-Sleep -Milliseconds 250
    } while ([datetime]::UtcNow -lt $deadline)
    throw 'The installed Bridge control channel or backend did not settle. See the preceding process details.'
}

function Assert-UpdateDrainedControllers($Expected, $Startup, $Tray, $Supervisor, [int]$ExitedBackendId) {
    if (-not $Tray.HasExited) {
        $closing = Read-UpdateController
        if (-not $closing -or $closing.hostInstance -cne $Expected.hostInstance -or $closing.hostPid -ne $Tray.Id) {
            throw 'The closing Bridge controller could not be verified after waiting for exit.'
        }
        if ($closing.backend.processId) {
            if ($closing.backend.processId -ne $ExitedBackendId -or -not (Test-UpdateProcessExited $ExitedBackendId)) {
                throw 'The closing Bridge reports a running or changed backend.'
            }
        } elseif ($closing.backend.phase -cne 'stopped') {
            throw 'The closing Bridge did not verify a stopped backend.'
        }
        if ($Supervisor -and -not $Supervisor.HasExited) {
            $registered = Read-UpdateStartup
            Assert-UpdateStartup $registered $Startup $closing
            if ($registered.supervision.supervisorPid -ne $Supervisor.Id -or
                $registered.supervision.supervisorInstance -cne $Startup.supervision.supervisorInstance) {
                throw 'The Bridge startup supervisor changed during shutdown.'
            }
        }
    } elseif (Read-UpdateController) { throw 'A replacement Bridge appeared after the old tray exited.' }
    Assert-UpdateProcessSet @($Tray.Id, $Supervisor.Id)
}

function Complete-UpdateControllerQuit($Expected, $Startup, $Tray, $Supervisor, [int]$ExitedBackendId) {
    $trayExited = $Tray.WaitForExit($(if ($ExitedBackendId) { 0 } else { 10000 }))
    $supervisorExited = -not $Supervisor -or $Supervisor.WaitForExit($(if ($trayExited) { 10000 } else { 0 }))
    if ($trayExited -and $supervisorExited) { return }
    Write-Host "Bridge exit wait: tray PID $($Tray.Id) exited=$trayExited; supervisor PID $($Supervisor.Id) exited=$supervisorExited."

    # Keep a recovering backend from acquiring state while the drained controllers are closed.
    Assert-UpdateDrainedControllers $Expected $Startup $Tray $Supervisor $ExitedBackendId
    Assert-UpdateBackendStopped
    $guard = Join-Path $state '.instance-recovery'
    $pending = Join-Path $state ('.setup-recovery-' + [guid]::NewGuid().ToString('N'))
    Assert-SafePath $state
    [void][IO.Directory]::CreateDirectory($pending)
    $guardHeld = $false
    try {
        [IO.Directory]::Move($pending, $guard)
        $guardHeld = $true
        Assert-UpdateDrainedControllers $Expected $Startup $Tray $Supervisor $ExitedBackendId
        Assert-UpdateBackendStopped -RecoveryGuardHeld
        # Stop supervision first so it cannot interpret the fallback exit as a crash.
        foreach ($process in @($Supervisor, $Tray)) {
            if (-not $process -or $process.HasExited) { continue }
            Write-Host "Completing shutdown of drained Bridge process PID $($process.Id)."
            $process.Kill()
            if (-not $process.WaitForExit(5000)) { throw "Drained Bridge process PID $($process.Id) did not exit." }
        }
    }
    finally { [IO.Directory]::Delete($(if ($guardHeld) { $guard } else { $pending })) }
}

function Stop-UpdateControllers($Status, $Startup, [switch]$AppServerStopped,
    [string]$PackagedAppServerSha256, [ref]$StopAttempted, [ref]$QuitRequested) {
    $observed = Read-UpdateDrainController $Status
    if (-not $observed) {
        Assert-UpdateControllersAbsent
        Write-Host 'Verified that Bridge is already stopped.'
        return
    }
    Write-Host "Verifying the installed Bridge before stopping it: $(Format-UpdateController $observed)."
    $currentStartup = Read-UpdateStartup
    Assert-UpdateStartup $currentStartup $Startup $observed
    $tray = Get-UpdateProcess $observed.hostPid $bridgeImage
    $supervisor = $null
    $backend = $null
    $missingBackend = $false
    try {
        if ($currentStartup.startup.enabled) { $supervisor = Get-UpdateProcess $currentStartup.supervision.supervisorPid $bridgeImage }
        if ($observed.backend.processId) {
            $missingBackend = Test-UpdateBackendMissing $observed.backend.processId
            if (-not $missingBackend) {
                $backend = Get-UpdateProcess $observed.backend.processId (Join-Path $runtime 'CodexMobile.Server.exe')
                Assert-UpdateStorage $backend.Id
            } else { Write-Host "Bridge tray still reports exited backend PID $($observed.backend.processId)." }
        } else {
            if ($observed.backend.phase -cnotin 'stopped', 'error', 'conflict') { throw 'The running Bridge backend was not verified.' }
            Assert-UpdateBackendStopped -AllowStale
        }
        if ($AppServerStopped) { Assert-AppServerOwnerAbsent }
        else { Assert-UpdateIdle -PackagedAppServerSha256 $PackagedAppServerSha256 }
        if ($missingBackend) { Assert-UpdateProcessSet @($tray.Id, $supervisor.Id) }
        else { Assert-UpdateKnownControllers $observed $currentStartup }
        $current = Read-UpdateController
        if (-not $current -or $current.hostInstance -cne $observed.hostInstance -or $current.hostPid -ne $observed.hostPid -or
            $current.backend.processId -ne $observed.backend.processId -or
            ($backend -and $backend.HasExited) -or
            ($missingBackend -and -not (Test-UpdateBackendMissing $current.backend.processId)) -or
            (-not $backend -and -not $missingBackend -and $current.backend.phase -cnotin 'stopped', 'error', 'conflict')) {
            Write-Host "Bridge before verification: $(Format-UpdateController $observed). Current: $(Format-UpdateController $current)."
            throw 'Bridge changed while Setup verified its current processes. Retry Setup.'
        }
        if ($StopAttempted) { $StopAttempted.Value = $true }
        $stop = $null
        if (-not $missingBackend) {
            Write-Host "Requesting graceful stop for Bridge tray PID $($observed.hostPid)."
            $stop = Invoke-BridgeCli @('--expected-host', $observed.hostInstance, '--operation', [guid]::NewGuid().ToString(), 'stop') `
                -AllowClosing:(-not $observed.backend.processId) -AllowUnconfirmed
        }
        $unconfirmed = $missingBackend -or $stop.error -cin 'control_timeout_or_cancelled', 'bridge_unavailable'
        try {
            if ($unconfirmed -and -not $missingBackend) {
                Write-Host "Bridge stop acknowledgement was lost ($($stop.error)). Verifying the shutdown boundary."
            }
            if ($backend -and -not $backend.WaitForExit(10000)) { throw 'The old Bridge backend is still running.' }
            if ($unconfirmed -and $backend -and $backend.ExitCode -ne 0) { throw 'The old Bridge backend did not exit cleanly.' }
            $allowStaleRecords = -not $observed.backend.processId -and -not $unconfirmed
            Assert-UpdateBackendStopped -AllowStale:$allowStaleRecords
            $stopped = Read-UpdateController
            if ($unconfirmed) {
                for ($pass = 0; $pass -lt 4 -and $stopped.hostInstance -ceq $observed.hostInstance -and
                    $stopped.hostPid -eq $tray.Id -and $stopped.backend.processId -eq $observed.backend.processId -and
                    $stopped.backend.processId; $pass++) {
                    Start-Sleep -Milliseconds 250
                    $stopped = Read-UpdateController
                }
            }
            if (-not $stopped -and $tray.WaitForExit(0) -and (-not $supervisor -or $supervisor.WaitForExit(0))) {
                if ($allowStaleRecords) { Repair-StaleUpdateOwnership $Startup }
                Assert-UpdateControllersAbsent
                Write-Host 'Verified that the Bridge tray, backend and startup supervisor have exited.'
                return
            }
            if (-not $stopped -or $stopped.hostInstance -cne $observed.hostInstance -or $stopped.hostPid -ne $tray.Id) {
                throw 'The installed Bridge tray changed or did not respond during shutdown.'
            }
            $exitedBackendId = 0
            if ($stopped.backend.processId) {
                if ((-not $missingBackend -and $stop.error -cne 'control_timeout_or_cancelled') -or
                    $stopped.backend.processId -ne $observed.backend.processId -or
                    -not (Test-UpdateBackendMissing $stopped.backend.processId)) {
                    throw 'The Bridge controller did not confirm that its backend stopped.'
                }
                $exitedBackendId = $stopped.backend.processId
                Write-Host "Verified the old backend has exited despite stale tray status (PID $exitedBackendId)."
            } elseif ($stopped.backend.phase -cnotin 'stopped', 'error', 'conflict') {
                throw 'The Bridge controller did not confirm that its backend stopped.'
            }
            Assert-UpdateProcessSet @($tray.Id, $supervisor.Id)
            Write-Host 'Bridge backend stopped. Waiting for the tray and any startup supervisor to exit.'
            if ($QuitRequested) { $QuitRequested.Value = $true }
            if (-not $exitedBackendId -and $stop.error -cne 'bridge_closing') {
                $quit = Invoke-BridgeCli @('--expected-host', $observed.hostInstance, '--operation', [guid]::NewGuid().ToString(), 'quit') `
                    -AllowClosing -AllowUnconfirmed
                if ($quit.error -cin 'control_timeout_or_cancelled', 'bridge_unavailable') {
                    $unconfirmed = $true
                    Write-Host "Bridge quit acknowledgement was lost ($($quit.error)). Verifying controller exit."
                }
            }
            Complete-UpdateControllerQuit $stopped $currentStartup $tray $supervisor $exitedBackendId
            if ($allowStaleRecords) { Repair-StaleUpdateOwnership $Startup }
            Assert-UpdateControllersAbsent
            Write-Host 'Verified that the Bridge tray, backend and startup supervisor have exited.'
        }
        catch {
            if (-not $unconfirmed) { throw }
            $failure = [InvalidOperationException]::new("Setup could not verify Bridge shutdown without a control acknowledgement. $($_.Exception.Message)", $_.Exception)
            $failure.Data['bridgeShutdownUnverified'] = $true
            throw $failure
        }
    }
    finally {
        $tray.Dispose()
        if ($supervisor) { $supervisor.Dispose() }
        if ($backend) { $backend.Dispose() }
    }
}

function Backup-UpdateState {
    $previous = [Environment]::GetEnvironmentVariable('CODEX_MOBILE_STATE', 'Process')
    try {
        [Environment]::SetEnvironmentVariable('CODEX_MOBILE_STATE', $state, 'Process')
        $reply = & (Join-Path $runtime 'CodexMobile.Server.exe') --storage-backup | ConvertFrom-Json
        if ($LASTEXITCODE -ne 0 -or -not $reply.backupPath) { throw 'The drained Bridge state backup did not complete.' }
    }
    finally { [Environment]::SetEnvironmentVariable('CODEX_MOBILE_STATE', $previous, 'Process') }
    $backupRoot = Join-Path $state '.backups'
    $backup = [IO.Path]::GetFullPath([string]$reply.backupPath)
    if ((Split-Path -Parent $backup) -ine $backupRoot -or (Split-Path -Leaf $backup) -notmatch '\A[0-9a-f]{8}(-[0-9a-f]{4}){3}-[0-9a-f]{12}\z') {
        throw 'The Bridge state backup path could not be verified.'
    }
    Assert-SafePath $backup
    $manifest = Read-UpdateJson (Join-Path $backup 'manifest.json') (8MB)
    if ($manifest.complete -ne $true -or $manifest.sourceDirectory -ine $state -or $manifest.files.Count -ne $reply.files) {
        throw 'The Bridge state backup did not cover the installed state.'
    }
    foreach ($row in $manifest.files) {
        $relative = [string]$row.path
        if ([IO.Path]::IsPathRooted($relative) -or $relative -match '(^|[\\/])\.\.?(?:[\\/]|$)|:' -or $row.sha256 -cnotmatch '\A[a-f0-9]{64}\z') {
            throw 'The Bridge state backup contains an invalid entry.'
        }
        $file = Join-Path (Join-Path $backup 'data') $relative
        Assert-SafePath (Split-Path -Parent $file)
        if ((Get-UpdateHash $file) -ine $row.sha256 -or (Get-Item -LiteralPath $file -Force).Length -ne $row.size) {
            throw 'A Bridge state backup file failed verification.'
        }
    }
    return $backup
}

function Start-UpdatedBridge($Startup, [string]$PreviousHost, [ref]$StartedHost, [switch]$AllowWaitingForAppServer) {
    $boot = (Invoke-BridgeCli @('bootstrap')).status
    Assert-OwnedBridge $boot
    if ($boot.hostInstance -ceq $PreviousHost) { throw 'The installed Bridge controller did not change.' }
    if ($StartedHost) { $StartedHost.Value = $boot.hostInstance }
    if (($boot.backend.phase -ceq 'stopped' -and -not $Startup.startup.enabled) -or
        ($boot.backend.phase -ceq 'error' -and -not $boot.backend.processId)) {
        Invoke-BridgeCli @('--expected-host', $boot.hostInstance, 'start') | Out-Null
    }
    $limit = [DateTime]::UtcNow.AddSeconds(50)
    do {
        $status = (Invoke-BridgeCli @('--expected-host', $boot.hostInstance, 'status')).status
        Assert-OwnedBridge $status
        if ($status.backend.phase -cin 'error', 'conflict') { throw 'The updated Bridge reported a startup error.' }
        if ($status.backend.phase -ceq 'ready' -or ($AllowWaitingForAppServer -and $status.backend.phase -ceq 'waitingForCodex')) {
            Assert-UpdateStartup (Read-UpdateStartup) $Startup $status
            $backend = Get-UpdateProcess $status.backend.processId (Join-Path $runtime 'CodexMobile.Server.exe')
            try {
                $ready = Read-UpdateBackend 'readiness' $backend.Id
                if ($ready.source -ceq 'ready' -and $ready.storage -ceq 'ready') { return $status }
                if ($AllowWaitingForAppServer -and $status.backend.phase -ceq 'waitingForCodex' -and
                    $ready.apiVersion -eq 1 -and $ready.ready -eq $false -and $ready.storage -ceq 'ready' -and
                    $ready.storageScope -ceq 'metadata-indexes' -and -not $ready.migration -and $ready.source -ceq 'unavailable' -and
                    $ready.connection.error -cin 'codex_unavailable', 'codex_disconnected', 'source_unavailable' -and
                    (Test-SetupAppServerStopped -PayloadDirectory $PayloadDirectory)) {
                    Write-Host 'Bridge is running and waiting for App Server.'
                    return $status
                }
            }
            finally { $backend.Dispose() }
        }
        Start-Sleep -Milliseconds 400
    } while ([DateTime]::UtcNow -lt $limit)
    throw 'The updated Bridge did not reach verified source and storage readiness.'
}

function Read-UpdateRecoveryLocation([string]$History, [string]$Name, $Digests) {
    $live = Join-Path $installPath $Name
    $next = Join-Path (Join-Path $History 'candidate') $Name
    $prior = Join-Path (Join-Path $History 'previous') $Name
    $liveExists = Test-Path -LiteralPath $live
    $nextExists = Test-Path -LiteralPath $next
    $priorExists = Test-Path -LiteralPath $prior
    if (([int]$liveExists + [int]$nextExists + [int]$priorExists) -ne 2 -or
        $Digests.previous -cnotmatch '\A[A-F0-9]{64}\z' -or $Digests.candidate -cnotmatch '\A[A-F0-9]{64}\z') {
        throw 'An interrupted update has an unrecognized package layout.'
    }
    $old = if ($priorExists) { $prior } else { $live }
    $new = if ($nextExists) { $next } else { $live }
    $launcher = $Name -ceq 'shared-launcher'
    if ((Get-UpdateTextDigest (Get-UpdateInventory $old -Launcher:$launcher)) -cne $Digests.previous -or
        (Get-UpdateTextDigest (Get-UpdateInventory $new -Launcher:$launcher)) -cne $Digests.candidate) {
        throw 'An interrupted update package no longer matches its recorded inventory.'
    }
    return @{ live = $live; next = $next; old = $old; candidateAtLive = -not $nextExists; previousAtLive = -not $priorExists
        launcher = $launcher; previousDigest = $Digests.previous }
}

function Restore-InterruptedBridgeUpdate($NativePin) {
    $PayloadDirectory = $PSScriptRoot
    $unfinished = @(Get-ChildItem -LiteralPath $installPath -Directory -Force | Where-Object {
        $_.Name -cmatch '^update-[a-f0-9]{32}$' -and (Test-Path -LiteralPath (Join-Path $_.FullName 'transition.json')) -and
        -not (Test-Path -LiteralPath (Join-Path $_.FullName 'completed.json')) -and
        -not (Test-Path -LiteralPath (Join-Path $_.FullName 'recovered.json'))
    })
    if ($unfinished.Count -eq 0) { return $false }
    if ($unfinished.Count -ne 1) { throw 'More than one unfinished Bridge update exists. Keep the saved packages for reconciliation.' }
    $history = $unfinished[0].FullName
    Assert-SafePath $history
    $record = Read-UpdateJson (Join-Path $history 'transition.json') 32768
    $previousHost = [guid]::Empty
    if ($record.schema -notin 2, 3, 4 -or
        ($record.schema -in 2, 3 -and -not [guid]::TryParseExact($record.oldHost, 'D', [ref]$previousHost)) -or
        ($record.schema -eq 4 -and $record.oldHost) -or
        ($record.PSObject.Properties['deferredStart'] -and $record.deferredStart -isnot [bool]) -or
        $record.backup -cnotmatch '\A[a-f0-9]{8}(-[a-f0-9]{4}){3}-[a-f0-9]{12}\z' -or
        $record.startup.enabled -isnot [bool] -or $record.startup.autoRecovery -ne $record.startup.enabled -or
        $record.startup.mode -cne $(if ($record.startup.enabled) { 'startup-folder' } else { 'disabled' })) {
        throw 'The interrupted update has no supported recovery record. Keep the saved packages for reconciliation.'
    }
    $installed = Read-InstalledSetupProfile
    $Port = $installed.settings.port
    $runtime = Join-Path $installPath 'runtime'
    $bridgeImage = Join-Path $installPath 'app\CodexMobileBridge.exe'
    $backupData = Join-Path (Join-Path (Join-Path $state '.backups') $record.backup) 'data'
    Assert-SafePath $backupData
    if ((Get-UpdateHash $settingsPath) -cne $record.settingsHash -or (Get-UpdateHash $descriptor) -cne $record.descriptorHash -or
        (Get-UpdateTextDigest (Read-UpdatePairing $state)) -cne $record.pairingDigest -or
        (Get-UpdateTextDigest (Read-UpdatePairing $backupData)) -cne $record.pairingDigest -or
        [string](Read-UpdateStartupShortcutHash) -cne [string]$record.startupShortcutHash) {
        throw 'The interrupted update settings, pairing, backup, or startup policy changed.'
    }
    $appPlan = Read-UpdateRecoveryLocation $history 'app' $record.app
    $runtimePlan = Read-UpdateRecoveryLocation $history 'runtime' $record.runtime
    $plans = @($appPlan, $runtimePlan)
    $launcherConfig = Join-Path $launcherFolder 'launcher.json'
    if ($record.schema -in 3, 4) {
        $launcherPlan = Read-UpdateRecoveryLocation $history 'shared-launcher' $record.launcher
        $plans += $launcherPlan
        $launcherConfig = Join-Path $launcherPlan.old 'launcher.json'
    }
    $installedCli = $cli
    $cli = Join-Path $appPlan.old 'CodexMobileBridge.Cli.exe'
    Assert-SafeFile $cli
    if (Test-Path -LiteralPath $bridgeImage) { Close-SetupPairingWindows -PayloadDirectory $PayloadDirectory }
    Assert-UpdateControllersAbsent
    $previousPin = Read-InstalledAppServerPin (Split-Path -Parent $appPlan.old) $descriptor $launcherConfig
    $qualification = Get-SharedDesktopQualification -DescriptorPath $descriptor -NativeExecutable $nativeExecutable `
        -NativePin $NativePin -PreviousNativePin $previousPin -CodexProfileDirectory $codexHome
    $reconcile = Test-SelectedAppServerRequalification $qualification $previousPin $NativePin
    $selection = if ($reconcile) { $NativePin } else { $qualification.untestedSelection }
    $priorDaemonPin = if ($selection) { $previousPin }
    $daemon = Get-UpdateDaemon $qualification $priorDaemonPin -AllowStopped
    if ($reconcile -and $daemon -and $daemon.Path -ieq (Get-TestedAppServerExecutable $priorDaemonPin)) { $reconcile = $false }
    $launcherLease = $null
    try {
        if ($record.schema -in 3, 4 -or $selection) {
            if (Test-Path -LiteralPath (Join-Path $launcherFolder 'launcher.json')) {
                Close-SetupUpdateBlockers -PayloadDirectory $PayloadDirectory -AppServerStopped:(-not $daemon)
            }
            $launcherLease = Open-UpdateLauncherLease
        }
        if ($daemon.HasExited) { throw 'The managed App Server exited before interrupted update recovery.' }
        if ($selection) {
            if ($daemon) { Confirm-UnchangedManagedAppServer $selection $qualification $daemon $priorDaemonPin -VerifyReportedVersion:$reconcile }
            else { $null = Assert-CurrentAppServerSelection $selection }
        }
        foreach ($plan in $plans) {
            if ($plan.candidateAtLive) { [IO.Directory]::Move($plan.live, $plan.next) }
            if (-not $plan.previousAtLive) { [IO.Directory]::Move($plan.old, $plan.live) }
            if ((Get-UpdateTextDigest (Get-UpdateInventory $plan.live -Launcher:$plan.launcher)) -cne $plan.previousDigest) {
                throw 'The restored Bridge package differs from the verified previous inventory.'
            }
        }
        $cli = $installedCli
        $restoredReady = $false
        if (-not $record.deferredStart) {
            $restored = Start-UpdatedBridge @{ startup = $record.startup } $record.oldHost -AllowWaitingForAppServer:(-not $daemon)
            $restoredReady = $restored.backend.phase -cne 'waitingForCodex'
            if ($selection -and $restoredReady) { Confirm-UnchangedManagedAppServer $selection $qualification $daemon $priorDaemonPin -VerifyReportedVersion:$reconcile }
        }
        if ($daemon.HasExited -or (Get-UpdateTextDigest (Read-UpdatePairing $state)) -cne $record.pairingDigest -or
            (Get-UpdateHash $settingsPath) -cne $record.settingsHash -or (Get-UpdateHash $descriptor) -cne $record.descriptorHash -or
            [string](Read-UpdateStartupShortcutHash) -cne [string]$record.startupShortcutHash) {
            throw 'The restored Bridge settings, startup, App Server or pairing could not be verified.'
        }
        Write-NewJson (Join-Path $history 'recovered.json') @{ schema = 1; ready = $restoredReady }
        return $true
    }
    finally {
        if ($launcherLease) { $launcherLease.Dispose() }
        if ($daemon) { $daemon.Dispose() }
    }
}

function Confirm-InstalledBridgeReleaseReady($Status, $Release) {
    $ready = Read-UpdateBackend 'readiness' $Status.backend.processId
    if ($ready.source -cne 'ready' -or $ready.storage -cne 'ready') { throw 'The installed release could not confirm readiness.' }
    Write-Host "Bridge $($Release.name) is already installed."
}

function Invoke-InstalledBridgeUpdate($Installed, [string]$PayloadDirectory = $PSScriptRoot, $NativePin,
    [Threading.Mutex]$ExistingLauncherLease, [switch]$RequireAppServerRequalification, [switch]$DeferStart) {
    $previousPin = Read-InstalledAppServerPin $installPath $descriptor
    $qualification = Get-SharedDesktopQualification -DescriptorPath $descriptor -NativeExecutable $nativeExecutable `
        -NativePin $NativePin -PreviousNativePin $previousPin -CodexProfileDirectory $codexHome
    $reconcile = Test-SelectedAppServerRequalification $qualification $previousPin $NativePin
    if ($RequireAppServerRequalification -and -not $reconcile) { throw 'The selected App Server changed before requalification.' }
    $selection = if ($reconcile) { $NativePin } else { $qualification.untestedSelection }
    $priorDaemonPin = if ($selection -and -not $RequireAppServerRequalification) { $previousPin }
    $installedSha = if ($selection) { $previousPin.sha256 } else { $qualification.nativeSha256 }
    Assert-InstalledRepairCompatibility $Installed.settings @{ nativeSha256 = $installedSha }
    Assert-WindowsRuntimePrerequisites -PayloadDirectory $PayloadDirectory
    if (-not $Installed.nativePairing) { throw 'Update requires a standard Bridge installation with the native pairing shortcut.' }
    $Port = $Installed.settings.port
    $app = Join-Path $installPath 'app'
    $runtime = Join-Path $installPath 'runtime'
    $bridgeImage = Join-Path $app 'CodexMobileBridge.exe'
    $candidateApp = Join-Path $PayloadDirectory 'app'
    $candidateRuntime = Join-Path $PayloadDirectory 'runtime'
    $candidateLauncher = Join-Path $PayloadDirectory 'shared-launcher'
    $previousRelease = Read-BridgeRelease $app -Optional
    $nextRelease = Read-BridgeRelease $candidateApp
    if ($previousRelease -and (Test-OlderBridgeRelease $nextRelease $previousRelease)) {
        throw 'This Setup is older than the installed Bridge.'
    }
    $status = Read-UpdateController
    $startup = Read-UpdateStartup
    $sameRelease = $previousRelease -and $nextRelease.name -ceq $previousRelease.name
    if ($sameRelease) {
        if ((Get-UpdateInventory $app) -cne (Get-UpdateInventory $candidateApp) -or
            (Get-UpdateInventory $runtime -IgnoreRuntimeSettings) -cne (Get-UpdateInventory $candidateRuntime -IgnoreRuntimeSettings) -or
            (Get-UpdateInventory $launcherFolder -Launcher -IgnoreLauncherConfiguration) -cne (Get-UpdateInventory $candidateLauncher -Launcher)) {
            throw 'This release identifier already belongs to different Bridge package bytes.'
        }
        if (-not $reconcile) {
            $status = Resolve-UpdateControllerBoundary $status $startup
            if (-not (Test-UpdateBackendMissing $status.backend.processId)) {
                if (-not $DeferStart) {
                    if ($status.backend.phase -ceq 'ready') { Confirm-InstalledBridgeReleaseReady $status $nextRelease }
                    else {
                        $sourceStopped = Test-SetupAppServerStopped -PayloadDirectory $PayloadDirectory
                        Start-UpdatedBridge $startup '' -AllowWaitingForAppServer:$sourceStopped | Out-Null
                    }
                }
                return
            }
        }
    }
    $settingsHash = Get-UpdateHash $settingsPath
    $descriptorHash = Get-UpdateHash $descriptor
    $launcherConfig = Join-Path $launcherFolder 'launcher.json'
    $launcherConfigHash = Get-UpdateHash $launcherConfig
    $startupShortcutHash = Read-UpdateStartupShortcutHash
    if ([bool]$startupShortcutHash -ne $startup.startup.enabled) { throw 'The installed startup shortcut could not be verified.' }
    $pairing = Read-UpdatePairing $state
    $history = Join-Path $installPath ('update-' + [guid]::NewGuid().ToString('N'))
    $next = Join-Path $history 'candidate'
    $prior = Join-Path $history 'previous'
    $oldAppMoved = $oldRuntimeMoved = $oldLauncherMoved = $candidateAppMoved = $candidateRuntimeMoved = $candidateLauncherMoved = $false
    $controllerStopAttempted = $controllerQuitRequested = $bootAttempted = $false
    $backup = $null
    $candidateHost = $null
    $daemon = Get-UpdateDaemon $qualification $priorDaemonPin -AllowStopped
    $launcherLease = $null
    try {
        Close-SetupPairingWindows -PayloadDirectory $PayloadDirectory
        $status = Resolve-UpdateControllerBoundary $status $startup
        if ($reconcile -and $priorDaemonPin -and $daemon -and $daemon.Path -ieq (Get-TestedAppServerExecutable $priorDaemonPin)) { $reconcile = $false }
        if ($reconcile -and -not $daemon -and -not $RequireAppServerRequalification) { $reconcile = $false }
        $qualifiedSha = if ($reconcile) { $NativePin.sha256 }
        if (-not $ExistingLauncherLease) {
            Close-SetupUpdateBlockers -PayloadDirectory $PayloadDirectory -AppServerStopped:(-not $daemon) -PackagedAppServerSha256 $qualifiedSha
            $launcherLease = Open-UpdateLauncherLease
        }
        if ($selection) {
            if ($daemon) { Confirm-UnchangedManagedAppServer $selection $qualification $daemon $priorDaemonPin -VerifyReportedVersion:$reconcile }
            else { $null = Assert-CurrentAppServerSelection $selection }
        }
        if ($sameRelease -and -not $reconcile -and -not (Test-UpdateBackendMissing $status.backend.processId)) {
            if (-not $DeferStart) {
                if ($status.backend.phase -ceq 'ready') { Confirm-InstalledBridgeReleaseReady $status $nextRelease }
                else { Start-UpdatedBridge $startup '' -AllowWaitingForAppServer:(-not $daemon) | Out-Null }
            }
            return
        }
        if ($daemon) { Assert-UpdateIdle -PackagedAppServerSha256 $qualifiedSha }
        if ($status) {
            $currentController = Read-UpdateDrainController $status
            if ($currentController) {
                $currentStartup = Read-UpdateStartup
                Assert-UpdateStartup $currentStartup $startup $currentController
                Assert-UpdateKnownControllers $currentController $currentStartup
            }
        }
        Assert-SafePath $history
        [void][IO.Directory]::CreateDirectory($next)
        [void][IO.Directory]::CreateDirectory($prior)
        foreach ($directory in $candidateApp, $candidateRuntime, $candidateLauncher) {
            $name = Split-Path -Leaf $directory
            $launcher = $name -ceq 'shared-launcher'
            $inventory = Get-UpdateInventory $directory -Launcher:$launcher
            Copy-Item -LiteralPath $directory -Destination $next -Recurse
            if ((Get-UpdateInventory (Join-Path $next $name) -Launcher:$launcher) -cne $inventory) { throw 'The staged package bytes changed.' }
        }
        foreach ($file in Get-ChildItem -LiteralPath $runtime -Force -File -Filter 'appsettings*.json') {
            $oldHash = Get-UpdateHash $file.FullName
            $stagedSettings = Join-Path (Join-Path $next 'runtime') $file.Name
            Copy-Item -LiteralPath $file.FullName -Destination $stagedSettings -Force
            if ((Get-UpdateHash $stagedSettings) -cne $oldHash) { throw 'The installed runtime settings could not be preserved.' }
        }
        $stagedLauncherConfig = Join-Path $next 'shared-launcher\launcher.json'
        [IO.File]::Copy($launcherConfig, $stagedLauncherConfig)
        if ((Get-UpdateHash $stagedLauncherConfig) -cne $launcherConfigHash) { throw 'The installed launcher configuration could not be preserved.' }
        Copy-UpdateLauncherStatus $launcherFolder (Split-Path -Parent $stagedLauncherConfig)
        $stagedQualification = Read-UpdateJson $stagedLauncherConfig 32768
        $advanceDesktop = [version]$qualification.desktopVersion -gt [version]$stagedQualification.desktopVersion
        if ($advanceDesktop) {
            $stagedQualification.desktopVersion = $qualification.desktopVersion
        }
        if ($reconcile) {
            $stagedQualification.nativeSha256 = $NativePin.sha256
            $stagedQualification | Add-Member -NotePropertyName nativeVersion -NotePropertyValue $NativePin.version -Force
        }
        if ($advanceDesktop -or $reconcile) {
            [IO.File]::WriteAllText($stagedLauncherConfig, ($stagedQualification | ConvertTo-Json -Depth 100) + "`r`n")
        }
        $nextAppInventory = Get-UpdateInventory (Join-Path $next 'app')
        $nextRuntimeInventory = Get-UpdateInventory (Join-Path $next 'runtime')
        $nextLauncherInventory = Get-UpdateInventory (Join-Path $next 'shared-launcher') -Launcher
        $oldAppInventory = Get-UpdateInventory $app
        $oldRuntimeInventory = Get-UpdateInventory $runtime
        $oldLauncherInventory = Get-UpdateInventory $launcherFolder -Launcher
        if ((Get-UpdateHash $settingsPath) -cne $settingsHash -or (Get-UpdateHash $descriptor) -cne $descriptorHash -or
            (Get-UpdateHash $launcherConfig) -cne $launcherConfigHash -or $daemon.HasExited) {
            throw 'The installed settings or App Server changed before the update.'
        }
        Write-Host 'Draining the installed Bridge and preserving its state.'
        if (-not $status) { $status = Resolve-UpdateControllerBoundary $status $startup }
        if ($status) {
            Stop-UpdateControllers $status $startup -AppServerStopped:(-not $daemon) `
                -PackagedAppServerSha256 $qualifiedSha -StopAttempted ([ref]$controllerStopAttempted) -QuitRequested ([ref]$controllerQuitRequested)
        } else { Assert-UpdateControllersAbsent }
        if (-not $daemon) { Assert-AppServerOwnerAbsent }
        $backup = Backup-UpdateState
        if ((Read-UpdatePairing (Join-Path $backup 'data')) -cne $pairing -or (Read-UpdatePairing $state) -cne $pairing -or
            (Get-UpdateInventory $app) -cne $oldAppInventory -or (Get-UpdateInventory $runtime) -cne $oldRuntimeInventory -or
            (Get-UpdateInventory $launcherFolder -Launcher) -cne $oldLauncherInventory -or $daemon.HasExited) {
            throw 'The installed Bridge package, pairing, backup, or App Server changed during drain.'
        }
        Write-UpdateTransition $history @{
            schema = $(if ($status) { 3 } else { 4 }); release = $nextRelease.name; backup = Split-Path -Leaf $backup; oldHost = $status.hostInstance
            deferredStart = [bool]$DeferStart
            settingsHash = $settingsHash; descriptorHash = $descriptorHash; startup = $startup.startup
            startupShortcutHash = $startupShortcutHash; pairingDigest = Get-UpdateTextDigest $pairing
            app = @{ previous = Get-UpdateTextDigest $oldAppInventory; candidate = Get-UpdateTextDigest $nextAppInventory }
            runtime = @{ previous = Get-UpdateTextDigest $oldRuntimeInventory; candidate = Get-UpdateTextDigest $nextRuntimeInventory }
            launcher = @{ previous = Get-UpdateTextDigest $oldLauncherInventory; candidate = Get-UpdateTextDigest $nextLauncherInventory }
        }
        [IO.Directory]::Move($app, (Join-Path $prior 'app')); $oldAppMoved = $true
        [IO.Directory]::Move($runtime, (Join-Path $prior 'runtime')); $oldRuntimeMoved = $true
        [IO.Directory]::Move($launcherFolder, (Join-Path $prior 'shared-launcher')); $oldLauncherMoved = $true
        [IO.Directory]::Move((Join-Path $next 'app'), $app); $candidateAppMoved = $true
        [IO.Directory]::Move((Join-Path $next 'runtime'), $runtime); $candidateRuntimeMoved = $true
        [IO.Directory]::Move((Join-Path $next 'shared-launcher'), $launcherFolder); $candidateLauncherMoved = $true
        $candidateReady = $false
        if ($DeferStart) {
            Assert-UpdateControllersAbsent
            if (-not $daemon) { Assert-AppServerOwnerAbsent }
        } else {
            Write-Host "Starting Bridge $($nextRelease.name)."
            $bootAttempted = $true
            $candidate = Start-UpdatedBridge $startup $status.hostInstance ([ref]$candidateHost) `
                -AllowWaitingForAppServer:(-not $daemon -and -not $RequireAppServerRequalification)
            $candidateReady = $candidate.backend.phase -cne 'waitingForCodex'
            if ($selection -and $candidateReady) { Confirm-UnchangedManagedAppServer $selection $qualification $daemon $priorDaemonPin -VerifyReportedVersion:$reconcile }
            elseif (-not $daemon -and $candidateReady) {
                $startedDaemon = Get-UpdateDaemon $qualification
                $startedDaemon.Dispose()
            }
        }
        if ((Get-UpdateInventory $app) -cne $nextAppInventory -or (Get-UpdateInventory $runtime) -cne $nextRuntimeInventory -or
            (Get-UpdateInventory $launcherFolder -Launcher) -cne $nextLauncherInventory -or
            (Read-UpdatePairing $state) -cne $pairing -or (Get-UpdateHash $settingsPath) -cne $settingsHash -or
            (Get-UpdateHash $descriptor) -cne $descriptorHash -or
            [string](Read-UpdateStartupShortcutHash) -cne [string]$startupShortcutHash -or $daemon.HasExited) {
            throw 'The updated Bridge did not preserve the verified package, settings, pairing, or App Server.'
        }
        Write-NewJson (Join-Path $history 'completed.json') @{
            schema = 1; release = $nextRelease.name; ready = $candidateReady; deferredStart = [bool]$DeferStart
        }
        if ($DeferStart) { Write-Host "Bridge $($nextRelease.name) files are in place. Continuing with App Server." }
        elseif (-not $candidateReady) { Write-Host "Bridge $($nextRelease.name) updated. Pairing and startup were preserved." }
        else { Write-Host "Bridge $($nextRelease.name) is ready. Pairing and startup were preserved. Previous files are retained." }
    }
    catch {
        $failure = $_
        if (-not $controllerStopAttempted -and -not $oldAppMoved -and -not $oldRuntimeMoved -and -not $oldLauncherMoved) { throw }
        if ($failure.Exception.Data['bridgeShutdownUnverified']) {
            Write-Warning "Setup stopped before switching packages. Preserve the update directory at $history."
            throw
        }
        try {
            if ($bootAttempted) {
                $replacement = Invoke-BridgeCli @('status') -AllowUnavailable
                if ($replacement) {
                    if (-not $candidateHost -or $replacement.status.hostInstance -cne $candidateHost) { throw 'The controller outcome is ambiguous.' }
                    $rollbackDaemon = Get-UpdateDaemon $qualification $priorDaemonPin -AllowStopped
                    try { Stop-UpdateControllers $replacement.status $startup -AppServerStopped:(-not $rollbackDaemon) }
                    finally { if ($rollbackDaemon) { $rollbackDaemon.Dispose() } }
                } else { Assert-UpdateControllersAbsent }
            } elseif (-not $oldAppMoved -and -not $oldRuntimeMoved) {
                $original = Invoke-BridgeCli @('status') -AllowUnavailable
                if ($original) {
                    Assert-OwnedBridge $original.status
                    if ($original.status.hostInstance -cne $status.hostInstance -or $original.status.hostPid -ne $status.hostPid -or
                        ($original.status.backend.phase -cnotin 'stopped', 'ready' -and
                            ($daemon -or $original.status.backend.phase -cne 'waitingForCodex'))) {
                        throw 'The original controller outcome is ambiguous.'
                    }
                    Assert-UpdateStartup (Read-UpdateStartup) $startup $original.status
                    if ($original.status.backend.processId) {
                        if (Test-UpdateBackendMissing $original.status.backend.processId) {
                            throw 'The original Bridge tray only reports an exited backend. Retry with this Setup to reconcile it.'
                        }
                        Assert-UpdateStorage $original.status.backend.processId
                    }
                    if ($original.status.backend.phase -ceq 'stopped') {
                        if ($controllerQuitRequested) { throw 'The original Bridge is still closing. Setup preserved the installed package.' }
                        Invoke-BridgeCli @('--expected-host', $status.hostInstance, 'start') | Out-Null
                    }
                    throw $failure
                }
                Assert-UpdateControllersAbsent
            }
            if ($candidateAppMoved) { [IO.Directory]::Move($app, (Join-Path $next 'app')) }
            if ($candidateRuntimeMoved) { [IO.Directory]::Move($runtime, (Join-Path $next 'runtime')) }
            if ($candidateLauncherMoved) { [IO.Directory]::Move($launcherFolder, (Join-Path $next 'shared-launcher')) }
            if ($oldAppMoved) { [IO.Directory]::Move((Join-Path $prior 'app'), $app) }
            if ($oldRuntimeMoved) { [IO.Directory]::Move((Join-Path $prior 'runtime'), $runtime) }
            if ($oldLauncherMoved) { [IO.Directory]::Move((Join-Path $prior 'shared-launcher'), $launcherFolder) }
            $restored = Start-UpdatedBridge $startup $status.hostInstance -AllowWaitingForAppServer:(-not $daemon)
            if ((Read-UpdatePairing $state) -cne $pairing -or
                (Get-UpdateInventory $launcherFolder -Launcher) -cne $oldLauncherInventory) {
                throw 'The restored Bridge pairing or launcher could not be verified.'
            }
            if (Test-Path -LiteralPath (Join-Path $history 'transition.json')) {
                Write-NewJson (Join-Path $history 'recovered.json') @{ schema = 1; ready = $restored.backend.phase -cne 'waitingForCodex' }
            }
            Write-Host 'The previous Bridge was restored.'
        }
        catch {
            if (-not [object]::ReferenceEquals($_.Exception, $failure.Exception)) {
                Write-Warning "Update stopped before rollback could be verified. Preserve the update directory at $history."
                Write-Warning "Rollback failed: $($_.Exception.Message)"
            }
        }
        throw $failure
    }
    finally {
        if ($launcherLease) { $launcherLease.Dispose() }
        if ($daemon) { $daemon.Dispose() }
    }
}

function Assert-AppServerOwnerAbsent {
    if (-not (Test-SetupAppServerStopped -PayloadDirectory $PayloadDirectory)) {
        throw 'Setup could not verify that the managed App Server stopped.'
    }
}

function Stop-QualifiedAppServer($Expected, $Daemon, [string]$ProcessRecord, [string]$SelectedAppServerSha256) {
    Assert-UpdateIdle -AppServerUpdate -SelectedAppServerSha256 $SelectedAppServerSha256
    Confirm-ManagedAppServerRunning $codexHome $Expected
    if ($Daemon.HasExited) { throw 'The verified App Server exited before the update.' }
    $reply = Invoke-ManagedAppServerCommand $Expected.binary $codexHome 'app-server daemon stop' 320 -ProcessRecord $ProcessRecord
    if ($reply.code -ne 0 -or ($reply.stdout | ConvertFrom-Json).status -cne 'stopped' -or
        -not $Daemon.WaitForExit(10000)) { throw 'The managed App Server did not confirm shutdown.' }
    Assert-AppServerOwnerAbsent
}

function Assert-CurrentAppServerSelection($Expected) {
    $current = Read-ManagedAppServerSelection $codexHome
    if (-not $current -or $current.version -cne $Expected.version -or $current.sha256 -cne $Expected.sha256) {
        throw 'The managed App Server selection changed or did not match the requested release.'
    }
    return $current
}

function Set-AppServerLauncherQualification([string]$Config, [string]$ExpectedHash, $Value, [string]$History, [string]$Name) {
    if ((Get-UpdateHash $Config) -cne $ExpectedHash) { throw 'The installed launcher configuration changed.' }
    $stage = Join-Path $History "$Name.new"
    Write-NewJson $stage $Value
    [IO.File]::Replace($stage, $Config, (Join-Path $History "$Name.previous"))
}

function Assert-NoInterruptedAppServerUpdate([string]$BaseDirectory) {
    if (-not (Test-Path -LiteralPath $BaseDirectory)) { return }
    foreach ($entry in Get-ChildItem -LiteralPath $BaseDirectory -Filter 'app-server-update-*' -Directory) {
        Assert-SafePath $entry.FullName
        if ((Test-Path -LiteralPath (Join-Path $entry.FullName 'pending.json')) -and
            -not (Test-Path -LiteralPath (Join-Path $entry.FullName 'completed.json')) -and
            -not (Test-Path -LiteralPath (Join-Path $entry.FullName 'restored.json'))) {
            Assert-AppServerUpdateChildrenSettled $entry.FullName
            if (-not (Confirm-InterruptedAppServerOutcome $entry.FullName -ThrowOnInspectionError)) {
                throw "An App Server update needs reconciliation. Keep its recorded state at $($entry.FullName)."
            }
        }
    }
}

function Assert-AppServerUpdateChildrenSettled([string]$History) {
    foreach ($entry in Get-ChildItem -LiteralPath $History -Filter '*.pending.json' -File) {
        $prefix = $entry.FullName.Substring(0, $entry.FullName.Length - '.pending.json'.Length)
        if (Test-Path -LiteralPath "$prefix.exit.json") {
            $ended = Read-UpdateJson "$prefix.exit.json" 2048
            if ($ended.schema -eq 1 -and $ended.started -is [bool] -and (-not $ended.started -or $ended.code -is [int])) { continue }
        }
        $record = if (Test-Path -LiteralPath "$prefix.process.json") { Read-UpdateJson "$prefix.process.json" 2048 }
        $pidNotice = if ($record -and $record.pid -is [int]) { " Recorded PID $($record.pid), creation $($record.created)." } else { '' }
        throw "The previous native command did not record its exit.$pidNotice Verify that command and its children before retrying. Evidence is under $History."
    }
}

function Confirm-InterruptedAppServerOutcome([string]$History, [string]$PayloadDirectory = $PSScriptRoot, [switch]$ThrowOnInspectionError) {
    try {
        $record = Read-UpdateJson (Join-Path $History 'pending.json') 32768
        $current = Read-ManagedAppServerSelection $codexHome
        if ($record.schema -ne 1 -or ($record.PSObject.Properties['installed'] -and $record.installed -isnot [bool])) { return $false }
        if (-not $current) {
            if ($existingAtStart -or $record.oldHost -or $record.installed -or $record.previous) { return $false }
            Assert-AppServerOwnerAbsent
            Write-NewJson (Join-Path $History 'restored.json') @{ schema = 1; version = $null; started = $false; reconciled = $true }
            return $true
        }
        $file = if ($current.sha256 -ceq $record.target.sha256 -and $current.version -ceq $record.target.version) { 'completed.json' }
        elseif ($current.sha256 -ceq $record.previous.sha256 -and $current.version -ceq $record.previous.version) { 'restored.json' }
        else { return $false }
        if (-not $record.oldHost -and -not $record.installed) {
            # A fresh installation leaves the managed App Server stopped.
            if ($existingAtStart) { return $false }
            Assert-AppServerOwnerAbsent
            Write-NewJson (Join-Path $History $file) @{ schema = 1; version = $current.version; started = $false; reconciled = $true }
            return $true
        }
        if (-not $existingAtStart -or
            (Get-UpdateTextDigest (Read-UpdatePairing $state)) -cne $record.pairingDigest -or
            (Get-UpdateHash $settingsPath) -cne $record.settingsHash -or (Get-UpdateHash $descriptor) -cne $record.descriptorHash -or
            [string](Read-UpdateStartupShortcutHash) -cne [string]$record.startupHash) { return $false }
        $pin = Read-InstalledAppServerPin $installPath $descriptor
        $config = Join-Path $launcherFolder 'launcher.json'
        if ($file -ceq 'completed.json' -and ($pin.version -cne $current.version -or $pin.sha256 -cne $current.sha256)) {
            # The installer selected the exact target before Setup could write
            # its launcher qualification. Finish only against the saved config.
            if ([version]$current.version -le [version]$pin.version -or (Get-UpdateHash $config) -cne $record.launcherHash) { return $false }
            $installed = Read-InstalledSetup
            Assert-InstalledRepairCompatibility $installed.settings @{ nativeSha256 = $pin.sha256 }
            $stopped = Test-SetupAppServerStopped -PayloadDirectory $PayloadDirectory
            if (-not $stopped) { Confirm-ManagedAppServerRunning $codexHome $current }
            Close-SetupUpdateBlockers -PayloadDirectory $PayloadDirectory -AppServerStopped:$stopped
            $lease = Open-UpdateLauncherLease
            try {
                $null = Assert-CurrentAppServerSelection $current
                $qualified = Read-UpdateJson $config 32768
                $qualified.nativeSha256 = $current.sha256
                $qualified | Add-Member -NotePropertyName nativeVersion -NotePropertyValue $current.version -Force
                Set-AppServerLauncherQualification $config $record.launcherHash $qualified $History 'launcher-reconciled'
                $pin = Read-InstalledAppServerPin $installPath $descriptor
            }
            finally { $lease.Dispose() }
        }
        if ($file -ceq 'restored.json' -and $record.previousUntested -eq $true) {
            if ([version]$current.version -le [version]$pin.version) { return $false }
        } elseif ($pin.version -cne $current.version -or $pin.sha256 -cne $current.sha256) { return $false }
        if ($file -ceq 'restored.json' -and (Get-UpdateHash $config) -cne $record.launcherHash) { return $false }
        $installed = Read-InstalledSetup
        $Port = $installed.settings.port
        $runtime = Join-Path $installPath 'runtime'
        $bridgeImage = Join-Path $installPath 'app\CodexMobileBridge.exe'
        $status = (Invoke-BridgeCli @('status') -AllowUnavailable).status
        if (-not $status) {
            Assert-UpdateControllersAbsent
            $status = Start-UpdatedBridge @{ startup = $record.startup } $record.oldHost
        } elseif ($status.backend.phase -cne 'ready' -and (Test-SetupAppServerStopped -PayloadDirectory $PayloadDirectory)) {
            # A settled native installer may have left the previous controller
            # waiting for its source. Verify the bound controller before resuming.
            Assert-OwnedBridge $status
            $status = Start-UpdatedBridge @{ startup = $record.startup } ''
        }
        Assert-OwnedBridge $status
        if ($status.backend.phase -cne 'ready') { return $false }
        Assert-UpdateStartup (Read-UpdateStartup) @{ startup = $record.startup } $status
        $report = Read-UpdateBackend 'readiness' $status.backend.processId
        if ($report.source -cne 'ready' -or $report.storage -cne 'ready') { return $false }
        Confirm-ManagedAppServerRunning $codexHome $current
        Write-NewJson (Join-Path $History $file) @{ schema = 1; version = $current.version; ready = $true; reconciled = $true }
        return $true
    }
    catch {
        if ($ThrowOnInspectionError) { throw }
        return $false
    }
}

function Invoke-SetupAppServerUpdate {
    param([Parameter(Mandatory)]$Pin, [switch]$UpdateBridge, [string]$PayloadDirectory = $PSScriptRoot, [string]$PreparedDirectory)
    Assert-NoInterruptedAppServerUpdate $base
    if ($existingAtStart -and (Restore-InterruptedBridgeUpdate $Pin)) {
        Write-Host 'Recovered the previous Bridge. Continuing with the requested update.'
    }
    $installedPin = if ($existingAtStart) { Read-InstalledAppServerPin $installPath $descriptor } else { $null }
    $plan = Get-SetupAppServerUpdatePlan $codexHome $Pin $installedPin -AllowUntestedCurrent:$existingAtStart
    if ($plan.action -ceq 'unchanged') {
        $reconcile = $existingAtStart -and ($installedPin.sha256 -cne $Pin.sha256 -or $installedPin.version -cne $Pin.version)
        if ($existingAtStart) {
            if ($reconcile -and (-not $UpdateBridge -or [version]$installedPin.version -ge [version]$Pin.version)) {
                throw 'The selected App Server does not match the installed launcher qualification. Reconcile the running profile before updating.'
            }
        }
        if ($UpdateBridge) {
            Invoke-InstalledBridgeUpdate (Read-InstalledSetup) -PayloadDirectory $PayloadDirectory -NativePin $Pin -RequireAppServerRequalification:$reconcile
        } elseif ($existingAtStart) {
            $installed = Read-InstalledSetup
            $Port = $installed.settings.port
            $runtime = Join-Path $installPath 'runtime'
            $bridgeImage = Join-Path $installPath 'app\CodexMobileBridge.exe'
            Assert-InstalledRepairCompatibility $installed.settings @{ nativeSha256 = $Pin.sha256 }
            $status = Read-UpdateController
            $startup = Read-UpdateStartup
            $status = Resolve-UpdateControllerBoundary $status $startup
            if (Test-SetupAppServerStopped -PayloadDirectory $PayloadDirectory) {
                if (-not $status) { Assert-UpdateControllersAbsent }
                Start-UpdatedBridge $startup '' | Out-Null
            } elseif (-not $status) {
                Assert-UpdateControllersAbsent
                Confirm-ManagedAppServerRunning $codexHome $plan.previous
                Start-UpdatedBridge $startup '' | Out-Null
            }
            Confirm-ManagedAppServerRunning $codexHome $plan.previous
        }
        Write-Host "App Server $($Pin.version) is already selected. Its package and update policy were kept."
        return
    }
    if ($existingAtStart -and -not $UpdateBridge) {
        $supported = Read-SetupAppServerPin $installPath -Optional
        if (-not $supported -or $supported.version -cne $Pin.version -or $supported.sha256 -cne $Pin.sha256) {
            throw 'The installed Bridge does not qualify this App Server release. Use the paired update.'
        }
    }

    $null = Get-SharedDesktopRegistration
    $desktopLease = $null
    try {
        $history = Join-Path $base ('app-server-update-' + [guid]::NewGuid().ToString('N'))
        Assert-SafePath $history
        [void][IO.Directory]::CreateDirectory($history)
        $installer = Join-Path $history 'openai-install.ps1'
        if (-not $existingAtStart) {
            Assert-AppServerOwnerAbsent
            Prepare-AppServerUpdateInputs $PreparedDirectory $installer $codexHome $Pin
            $before = Get-SetupAppServerUpdatePlan $codexHome $Pin $null
            if ($before.action -cne $plan.action -or $before.previous.release -cne $plan.previous.release) { throw 'The App Server selection changed before installation.' }
            Close-SetupUpdateBlockers -PayloadDirectory $PayloadDirectory -AppServerUpdate -AppServerStopped -FreshInstall
            $desktopLease = Open-UpdateLauncherLease -AppServerUpdate
            Assert-AppServerOwnerAbsent
            Write-NewJson (Join-Path $history 'pending.json') @{ schema = 1; previous = $plan.previous; target = $Pin }
            Invoke-QualifiedAppServerInstall $installer $codexHome $Pin.version (Join-Path $history 'native-install')
            $null = Assert-CurrentAppServerSelection $Pin
            Assert-AppServerOwnerAbsent
            Write-NewJson (Join-Path $history 'completed.json') @{ schema = 1; version = $Pin.version; started = $false }
            Write-Host "App Server $($Pin.version) is installed."
            return
        }
        if ($plan.action -cne 'advance') { throw 'The existing Bridge needs its verified App Server selection before a paired update.' }
        Assert-WindowsRuntimePrerequisites -PayloadDirectory $PayloadDirectory
        $installed = Read-InstalledSetup
        $profileToVerify = if ($plan.previousUntested) { $codexHome }
        $qualification = Get-SharedDesktopQualification -DescriptorPath $descriptor -NativeExecutable $nativeExecutable `
            -NativePin $Pin -PreviousNativePin $installedPin -CodexProfileDirectory $profileToVerify
        $selectedSha = if ($plan.previousUntested) {
            if ($qualification.nativeVersion -cne $plan.previous.version -or $qualification.nativeSha256 -cne $plan.previous.sha256) {
                throw 'The verified App Server changed before the update.'
            }
            $plan.previous.sha256
        }
        $repairQualification = if ($plan.previousUntested) { @{ nativeSha256 = $installedPin.sha256 } } else { $qualification }
        Assert-InstalledRepairCompatibility $installed.settings $repairQualification
        $Port = $installed.settings.port
        $runtime = Join-Path $installPath 'runtime'
        $bridgeImage = Join-Path $installPath 'app\CodexMobileBridge.exe'
        $status = Read-UpdateController
        $startup = Read-UpdateStartup
        Close-SetupPairingWindows -PayloadDirectory $PayloadDirectory
        $status = Resolve-UpdateControllerBoundary $status $startup
        Prepare-AppServerUpdateInputs $PreparedDirectory $installer $codexHome $Pin
        $daemon = Get-UpdateDaemon $qualification -ExpectedBinary $plan.previous.binary -AllowStopped
        try {
            if ($daemon) { Confirm-ManagedAppServerRunning $codexHome $plan.previous }
            Close-SetupUpdateBlockers -PayloadDirectory $PayloadDirectory -AppServerUpdate `
                -AppServerStopped:(-not $daemon) -SelectedAppServerSha256 $selectedSha
        }
        finally { if ($daemon) { $daemon.Dispose() } }
        $desktopLease = Open-UpdateLauncherLease -AppServerUpdate
        $null = Assert-CurrentAppServerSelection $plan.previous
        if ($UpdateBridge) {
            Invoke-InstalledBridgeUpdate $installed -PayloadDirectory $PayloadDirectory -NativePin $Pin `
                -ExistingLauncherLease $desktopLease -DeferStart
            $status = Read-UpdateController
            $readback = Read-UpdateStartup
            Assert-UpdateStartup $readback $startup $status
            if ($status.backend.processId -and -not (Test-UpdateBackendMissing $status.backend.processId)) {
                Assert-UpdateStorage $status.backend.processId
            }
        }
        try { Invoke-InstalledAppServerUpdate $plan $qualification $status $startup $installer $history }
        catch {
            if ($UpdateBridge) {
                if (Test-Path -LiteralPath (Join-Path $history 'restored.json')) {
                    Write-Warning 'Bridge updated successfully. The App Server update failed and the previous App Server reached readiness again.'
                } else {
                    Write-Warning 'The Bridge package update completed. The App Server update failed and its final status needs reconciliation.'
                }
            }
            throw
        }
    }
    finally { if ($desktopLease) { $desktopLease.Dispose() } }
}

function Invoke-InstalledAppServerUpdate($Plan, $Qualification, $Status, $Startup, [string]$Installer, [string]$History) {
    $config = Join-Path $launcherFolder 'launcher.json'
    $configHash = Get-UpdateHash $config
    $originalConfig = Read-UpdateJson $config 32768
    $marker = Join-Path $codexHome 'packages\app-server-daemon\auto-update-version'
    $markerValue = $null
    if (Test-Path -LiteralPath $marker) {
        Assert-SafeFile $marker
        if ((Get-Item -LiteralPath $marker).Length -gt 128) { throw 'The App Server update channel record is invalid.' }
        $markerValue = [IO.File]::ReadAllText($marker)
        if ($markerValue -cne $Plan.previous.release) { throw 'The App Server update channel changed.' }
    }
    $pairing = Read-UpdatePairing $state
    $startupHash = Read-UpdateStartupShortcutHash
    $settingsHash = Get-UpdateHash $settingsPath
    $descriptorHash = Get-UpdateHash $descriptor
    $bridgeDrained = $false
    $controllerStopAttempted = $controllerQuitRequested = $false
    $nativeStopped = $false
    $configChanged = $false
    $newHost = $null
    $selectedSha = if ($Plan.previousUntested) { $Plan.previous.sha256 }
    $daemon = Get-UpdateDaemon $Qualification -ExpectedBinary $Plan.previous.binary -AllowStopped
    try {
        $null = Assert-CurrentAppServerSelection $Plan.previous
        if (-not $Status) { $Status = Resolve-UpdateControllerBoundary $Status $Startup }
        if ($daemon) {
            Assert-UpdateIdle -AppServerUpdate -SelectedAppServerSha256 $selectedSha
            Confirm-ManagedAppServerRunning $codexHome $Plan.previous
        }
        if ($Status) {
            Stop-UpdateControllers $Status $Startup -AppServerStopped:(-not $daemon) `
                -StopAttempted ([ref]$controllerStopAttempted) -QuitRequested ([ref]$controllerQuitRequested)
        } else { Assert-UpdateControllersAbsent }
        $bridgeDrained = $true
        $backup = Backup-UpdateState
        if ((Read-UpdatePairing (Join-Path $backup 'data')) -cne $pairing) { throw 'The Bridge state backup changed pairing.' }
        if ($daemon -and $daemon.HasExited) { $daemon.Dispose(); $daemon = $null }
        if (-not $daemon) { $daemon = Get-UpdateDaemon $Qualification -ExpectedBinary $Plan.previous.binary -AllowStopped }
        Write-NewJson (Join-Path $History 'pending.json') @{
            schema = 1; previous = $Plan.previous; target = $Plan.pin; marker = $markerValue; previousUntested = [bool]$Plan.previousUntested
            originalLauncher = $originalConfig; installed = $true; oldHost = $Status.hostInstance; startup = $Startup.startup
            pairingDigest = Get-UpdateTextDigest $pairing; launcherHash = $configHash
            settingsHash = $settingsHash; descriptorHash = $descriptorHash; startupHash = $startupHash
        }
        if ($daemon) {
            Stop-QualifiedAppServer $Plan.previous $daemon (Join-Path $History 'previous-stop') -SelectedAppServerSha256 $selectedSha
        } else { Assert-AppServerOwnerAbsent }
        $nativeStopped = $true
        $null = Assert-CurrentAppServerSelection $Plan.previous
        Invoke-QualifiedAppServerInstall $Installer $codexHome $Plan.pin.version (Join-Path $History 'native-install')
        $nextNative = Assert-CurrentAppServerSelection $Plan.pin
        Assert-AppServerOwnerAbsent
        $nextConfiguration = @{
            descriptorPath = $originalConfig.descriptorPath; desktopVersion = $originalConfig.desktopVersion
            nativeSha256 = $Plan.pin.sha256; nativeVersion = $Plan.pin.version
        }
        Set-AppServerLauncherQualification $config $configHash $nextConfiguration $History 'launcher'
        $configChanged = $true
        Start-UpdatedBridge $Startup $Status.hostInstance ([ref]$newHost) | Out-Null
        Confirm-ManagedAppServerRunning $codexHome $nextNative
        $nextDaemon = Get-UpdateDaemon $nextConfiguration -ExpectedBinary $nextNative.binary
        try { if ($nextDaemon.HasExited) { throw 'The updated App Server exited.' } }
        finally { $nextDaemon.Dispose() }
        if ((Read-UpdatePairing $state) -cne $pairing -or (Get-UpdateHash $settingsPath) -cne $settingsHash -or
            (Get-UpdateHash $descriptor) -cne $descriptorHash -or [string](Read-UpdateStartupShortcutHash) -cne [string]$startupHash) {
            throw 'The updated App Server did not preserve Bridge pairing, settings or startup policy.'
        }
        Write-NewJson (Join-Path $History 'completed.json') @{ schema = 1; version = $Plan.pin.version; ready = $true }
        Write-Host "App Server $($Plan.pin.version) and Bridge reached readiness. Pairing and startup were preserved."
    }
    catch {
        $failure = $_
        if ((-not $controllerStopAttempted -and -not $bridgeDrained) -or $failure.Exception.Data['processPending']) { throw }
        if ($failure.Exception.Data['bridgeShutdownUnverified']) {
            Write-Warning "Setup stopped before switching App Server packages. Preserve the update directory at $History."
            throw
        }
        try {
            $observed = Invoke-BridgeCli @('status') -AllowUnavailable
            if (-not $bridgeDrained -and $observed) {
                Assert-OwnedBridge $observed.status
                if ($observed.status.hostInstance -cne $Status.hostInstance) { throw 'The Bridge controller changed during drain.' }
                if ($observed.status.backend.phase -ceq 'stopped') {
                    if ($controllerQuitRequested) { throw 'The original Bridge is still closing. Setup preserved the installed packages.' }
                    Invoke-BridgeCli @('--expected-host', $Status.hostInstance, '--operation', [guid]::NewGuid().ToString(), 'start') | Out-Null
                }
                $original = (Invoke-BridgeCli @('--expected-host', $Status.hostInstance, 'status')).status
                Assert-UpdateStartup (Read-UpdateStartup) $Startup $original
                if (-not $original.backend.processId -or (Test-UpdateBackendMissing $original.backend.processId)) {
                    throw 'The original Bridge did not confirm a running backend. Retry with this Setup to reconcile it.'
                }
                $ready = Read-UpdateBackend 'readiness' $original.backend.processId
                if ($original.backend.phase -cne 'ready' -or $ready.source -cne 'ready' -or $ready.storage -cne 'ready' -or
                    (Read-UpdatePairing $state) -cne $pairing) { throw 'The original Bridge has not confirmed recovery.' }
                Confirm-ManagedAppServerRunning $codexHome $Plan.previous
                Write-NewJson (Join-Path $History 'restored.json') @{ schema = 1; version = $Plan.previous.version; ready = $true }
                throw $failure
            }
            if ($newHost -and $observed) {
                Assert-OwnedBridge $observed.status
                if ($observed.status.hostInstance -cne $newHost) { throw 'The replacement Bridge controller changed.' }
                $liveNative = Assert-CurrentAppServerSelection $Plan.pin
                $previousDaemon = $daemon
                $daemon = Get-UpdateDaemon $nextConfiguration -ExpectedBinary $liveNative.binary -AllowStopped
                try {
                    if ($daemon) { Assert-UpdateIdle -AppServerUpdate }
                    Stop-UpdateControllers $observed.status $Startup -AppServerStopped:(-not $daemon)
                    if ($daemon) { Stop-QualifiedAppServer $liveNative $daemon (Join-Path $History 'replacement-stop') }
                    else { Assert-AppServerOwnerAbsent }
                }
                finally { if ($daemon) { $daemon.Dispose() }; $daemon = $previousDaemon }
            } elseif ($observed) { throw 'The Bridge controller outcome could not be verified.' }
            Assert-UpdateControllersAbsent
            $active = if ($nativeStopped) {
                Assert-AppServerOwnerAbsent
                $current = Read-ManagedAppServerSelection $codexHome
                if ($current.sha256 -cne $Plan.previous.sha256) {
                    if ($current.sha256 -cne $Plan.pin.sha256) { throw 'Cannot reconcile the selected App Server.' }
                    Invoke-QualifiedAppServerInstall $Installer $codexHome $Plan.previous.version (Join-Path $History 'native-rollback')
                }
                if ($markerValue -and -not (Test-Path -LiteralPath $marker)) {
                    $stage = Join-Path $History 'auto-update-version'
                    [IO.File]::WriteAllText($stage, $markerValue)
                    [IO.File]::Move($stage, $marker)
                }
                Assert-CurrentAppServerSelection $Plan.previous
            }
            else { Assert-CurrentAppServerSelection $Plan.previous }
            if ($configChanged) {
                $oldConfig = Join-Path $History 'launcher.previous'
                if ((Get-UpdateHash $oldConfig) -cne $configHash) { throw 'Cannot verify the previous launcher configuration.' }
                [IO.File]::Replace($oldConfig, $config, (Join-Path $History 'launcher.failed'))
            }
            Start-UpdatedBridge $Startup $Status.hostInstance | Out-Null
            Confirm-ManagedAppServerRunning $codexHome $active
            if ((Read-UpdatePairing $state) -cne $pairing) { throw 'Rollback pairing did not match the original state.' }
            Write-NewJson (Join-Path $History 'restored.json') @{ schema = 1; version = $active.version; ready = $true }
        }
        catch {
            if (-not [object]::ReferenceEquals($_.Exception, $failure.Exception)) {
                Write-Warning "App Server rollback could not be verified. Preserve the update directory at $History."
                Write-Warning "Rollback failed: $($_.Exception.Message)"
            }
        }
        throw $failure
    }
    finally { if ($daemon) { $daemon.Dispose() } }
}
