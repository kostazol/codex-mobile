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
    if ($Current.startup.enabled) {
        if ($Current.supervision.state -cne 'protected' -or $Current.supervision.hostPid -ne $Status.hostPid -or
            $Current.supervision.hostInstance -cne $Status.hostInstance -or -not $Current.supervision.supervisorPid) {
            throw 'The installed Bridge supervisor could not be verified.'
        }
    } elseif ($Current.supervision.state -cne 'notRunning') { throw 'The direct Bridge controller could not be verified.' }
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
        $response = $client.GetStringAsync("http://127.0.0.1:$Port/internal/$Route").GetAwaiter().GetResult()
        $listeners = @(Get-NetTCPConnection -LocalAddress '127.0.0.1' -LocalPort $Port -State Listen -ErrorAction Stop)
        if ($listeners.Count -ne 1 -or $listeners[0].OwningProcess -ne $BackendId -or
            (Get-UpdateHash $leaseFile) -cne $leaseHash -or (Get-UpdateHash $adminFile) -cne $adminHash) {
            throw 'The Bridge loopback owner changed during the update.'
        }
        return $response | ConvertFrom-Json
    }
    catch { throw "The installed Bridge could not confirm $Route." }
    finally { $client.Dispose() }
}

function Assert-UpdateSettled([int]$BackendId) {
    $storage = (Read-UpdateBackend 'storage' $BackendId).storage
    foreach ($entry in @(
        @{ store = $storage.journals.operations; field = 'hotUnknownRecords' },
        @{ store = $storage.journals.branches; field = 'hotUnknownRecords' },
        @{ store = $storage.queueClaims; field = 'originals' },
        @{ store = $storage.uploads; field = 'incompleteTransfers' }
    )) {
        $value = $entry.store.counts.($entry.field)
        if ($entry.store.available -ne $true -or $null -eq $value -or $value -ne 0) {
            throw 'Bridge has pending work or a journal could not be verified. Finish that work before updating.'
        }
    }
}

function Assert-UpdateIdle([switch]$AppServerUpdate, [string]$PackagedAppServerSha256, [string]$SelectedAppServerSha256) {
    $inspector = Join-Path $PayloadDirectory 'shared-launcher\SharedDesktopLauncher.exe'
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
    $process = Start-Process -FilePath $inspector -WindowStyle Hidden -Wait -PassThru -ArgumentList $arguments
    try {
        if ($process.ExitCode -ne 0) {
            throw 'The current App Server has active work or could not establish that it is idle. Bridge was not stopped.'
        }
    }
    finally { $process.Dispose() }
}

function Get-TestedAppServerExecutable($Pin) {
    return Join-Path $codexHome "packages\app-server-daemon\releases\$($Pin.version)-x86_64-pc-windows-msvc\bin\codex.exe"
}

function Get-UpdateDaemon($Qualification, $PriorPin, [string]$ExpectedBinary = $Qualification.untestedSelection.binary) {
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
        if ($OriginalDaemon.HasExited -or $daemon.Id -ne $OriginalDaemon.Id -or $daemon.StartTime -ne $OriginalDaemon.StartTime) {
            throw 'The running App Server changed during Bridge update.'
        }
        if ($VerifyReportedVersion) { Confirm-ManagedAppServerRunning $codexHome $selected }
    }
    finally { $daemon.Dispose() }
}

function Assert-UpdateProcessSet([int[]]$Expected) {
    $session = (Get-Process -Id $PID).SessionId
    $serverImage = Join-Path $runtime 'CodexMobile.Server.exe'
    foreach ($process in Get-Process -Name 'CodexMobileBridge', 'CodexMobile.Server' -ErrorAction SilentlyContinue) {
        try {
            if (-not $process.HasExited -and $process.SessionId -eq $session -and
                (-not $process.Path -or ($process.Path -iin $bridgeImage, $serverImage -and $process.Id -notin $Expected))) {
                throw 'An additional installed Bridge process is open or could not be verified. Close any separate Add phone window and try again.'
            }
        }
        finally { $process.Dispose() }
    }
}

function Assert-UpdateKnownControllers($Status, $Startup) {
    $expected = @($Status.hostPid, $Status.backend.processId)
    if ($Startup.startup.enabled) { $expected += $Startup.supervision.supervisorPid }
    Assert-UpdateProcessSet $expected
}

function Assert-UpdateControllersAbsent {
    for ($pass = 0; $pass -lt 2; $pass++) {
        Assert-UpdateProcessSet @()
        if ((Test-Path -LiteralPath (Join-Path $state 'instance.lock')) -or (Test-Path -LiteralPath (Join-Path $state 'admin.json')) -or
            (Invoke-BridgeCli @('status') -AllowUnavailable)) { throw 'Another Bridge owner is present.' }
        Assert-FreePort $Port $installed.settings.mobileListener
        if ($pass -eq 0) { Start-Sleep -Milliseconds 250 }
    }
}

function Stop-UpdateControllers($Status, $Startup, [switch]$EmptyBackend, [string]$PackagedAppServerSha256) {
    Assert-OwnedBridge $Status
    $observed = (Invoke-BridgeCli @('status')).status
    if ($observed.hostInstance -cne $Status.hostInstance -or $observed.backend.processId -ne $Status.backend.processId) {
        throw 'The Bridge process changed before its update stop.'
    }
    $currentStartup = Read-UpdateStartup
    Assert-UpdateStartup $currentStartup $Startup $observed
    $tray = Get-UpdateProcess $Status.hostPid $bridgeImage
    $supervisor = $null
    $backend = $null
    try {
        if ($currentStartup.startup.enabled) { $supervisor = Get-UpdateProcess $currentStartup.supervision.supervisorPid $bridgeImage }
        if ($Status.backend.processId) {
            $backend = Get-UpdateProcess $Status.backend.processId (Join-Path $runtime 'CodexMobile.Server.exe')
            Assert-UpdateSettled $backend.Id
            Assert-UpdateIdle -PackagedAppServerSha256 $PackagedAppServerSha256
            Assert-UpdateKnownControllers $observed $currentStartup
            if ($daemon.HasExited -or $backend.HasExited) { throw 'The verified Bridge or App Server exited before the update drain.' }
            Invoke-BridgeCli @('--expected-host', $Status.hostInstance, '--operation', [guid]::NewGuid().ToString(), 'stop') | Out-Null
            if (-not $backend.WaitForExit(10000)) { throw 'The old Bridge backend did not confirm shutdown.' }
        } elseif (-not $EmptyBackend) { throw 'The running Bridge backend was not verified.' }
        if ((Test-Path -LiteralPath (Join-Path $state 'instance.lock')) -or (Test-Path -LiteralPath (Join-Path $state 'admin.json'))) {
            throw 'Bridge retained an ownership record after shutdown. Leave it in place for reconciliation.'
        }
        Assert-FreePort $Port $installed.settings.mobileListener
        $stopped = (Invoke-BridgeCli @('--expected-host', $Status.hostInstance, 'status')).status
        if ($stopped.backend.processId -or $stopped.backend.phase -cnotin 'stopped', 'error', 'conflict') {
            throw 'The Bridge controller did not confirm that its backend stopped.'
        }
        Invoke-BridgeCli @('--expected-host', $Status.hostInstance, '--operation', [guid]::NewGuid().ToString(), 'quit') | Out-Null
        if (-not $tray.WaitForExit(10000) -or ($supervisor -and -not $supervisor.WaitForExit(10000))) {
            throw 'The old Bridge tray or supervisor did not confirm exit.'
        }
        Assert-UpdateControllersAbsent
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

function Start-UpdatedBridge($Startup, [string]$PreviousHost, [ref]$StartedHost) {
    $boot = (Invoke-BridgeCli @('bootstrap')).status
    Assert-OwnedBridge $boot
    if ($boot.hostInstance -ceq $PreviousHost) { throw 'The installed Bridge controller did not change.' }
    if ($StartedHost) { $StartedHost.Value = $boot.hostInstance }
    if ($boot.backend.phase -ceq 'stopped' -and -not $Startup.startup.enabled) {
        Invoke-BridgeCli @('--expected-host', $boot.hostInstance, 'start') | Out-Null
    }
    $limit = [DateTime]::UtcNow.AddSeconds(50)
    do {
        $status = (Invoke-BridgeCli @('--expected-host', $boot.hostInstance, 'status')).status
        Assert-OwnedBridge $status
        if ($status.backend.phase -cin 'error', 'conflict') { throw 'The updated Bridge reported a startup error.' }
        if ($status.backend.phase -ceq 'ready') {
            Assert-UpdateStartup (Read-UpdateStartup) $Startup $status
            $backend = Get-UpdateProcess $status.backend.processId (Join-Path $runtime 'CodexMobile.Server.exe')
            try {
                $ready = Read-UpdateBackend 'readiness' $backend.Id
                if ($ready.source -ceq 'ready' -and $ready.storage -ceq 'ready') { return $status }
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
    if ($record.schema -notin 2, 3 -or -not [guid]::TryParseExact($record.oldHost, 'D', [ref]$previousHost) -or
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
    if ($record.schema -eq 3) {
        $launcherPlan = Read-UpdateRecoveryLocation $history 'shared-launcher' $record.launcher
        $plans += $launcherPlan
        $launcherConfig = Join-Path $launcherPlan.old 'launcher.json'
    }
    $installedCli = $cli
    $cli = Join-Path $appPlan.old 'CodexMobileBridge.Cli.exe'
    Assert-SafeFile $cli
    Assert-UpdateControllersAbsent
    $previousPin = Read-InstalledAppServerPin (Split-Path -Parent $appPlan.old) $descriptor $launcherConfig
    $qualification = Get-SharedDesktopQualification -DescriptorPath $descriptor -NativeExecutable $nativeExecutable `
        -NativePin $NativePin -PreviousNativePin $previousPin -CodexProfileDirectory $codexHome
    $reconcile = Test-SelectedAppServerRequalification $qualification $previousPin $NativePin
    $selection = if ($reconcile) { $NativePin } else { $qualification.untestedSelection }
    $priorDaemonPin = if ($selection) { $previousPin }
    $daemon = Get-UpdateDaemon $qualification $priorDaemonPin
    if ($reconcile -and $daemon.Path -ieq (Get-TestedAppServerExecutable $priorDaemonPin)) { $reconcile = $false }
    $launcherLease = $null
    try {
        if ($record.schema -eq 3 -or $selection) { $launcherLease = Open-UpdateLauncherLease }
        if ($daemon.HasExited) { throw 'The managed App Server exited before interrupted update recovery.' }
        if ($selection) { Confirm-UnchangedManagedAppServer $selection $qualification $daemon $priorDaemonPin -VerifyReportedVersion:$reconcile }
        foreach ($plan in $plans) {
            if ($plan.candidateAtLive) { [IO.Directory]::Move($plan.live, $plan.next) }
            if (-not $plan.previousAtLive) { [IO.Directory]::Move($plan.old, $plan.live) }
            if ((Get-UpdateTextDigest (Get-UpdateInventory $plan.live -Launcher:$plan.launcher)) -cne $plan.previousDigest) {
                throw 'The restored Bridge package differs from the verified previous inventory.'
            }
        }
        $cli = $installedCli
        Start-UpdatedBridge @{ startup = $record.startup } $record.oldHost | Out-Null
        if ($selection) { Confirm-UnchangedManagedAppServer $selection $qualification $daemon $priorDaemonPin -VerifyReportedVersion:$reconcile }
        if ($daemon.HasExited -or (Get-UpdateTextDigest (Read-UpdatePairing $state)) -cne $record.pairingDigest -or
            (Get-UpdateHash $settingsPath) -cne $record.settingsHash -or (Get-UpdateHash $descriptor) -cne $record.descriptorHash -or
            [string](Read-UpdateStartupShortcutHash) -cne [string]$record.startupShortcutHash) {
            throw 'The restored Bridge settings, startup, App Server or pairing could not be verified.'
        }
        Write-NewJson (Join-Path $history 'recovered.json') @{ schema = 1; ready = $true }
        return $true
    }
    finally {
        if ($launcherLease) { $launcherLease.Dispose() }
        $daemon.Dispose()
    }
}

function Confirm-InstalledBridgeReleaseReady($Status, $Release) {
    $ready = Read-UpdateBackend 'readiness' $Status.backend.processId
    if ($ready.source -cne 'ready' -or $ready.storage -cne 'ready') { throw 'The installed release could not confirm readiness.' }
    Write-Host "Bridge $($Release.name) is already installed."
}

function Invoke-InstalledBridgeUpdate($Installed, [string]$PayloadDirectory = $PSScriptRoot, $NativePin,
    [Threading.Mutex]$ExistingLauncherLease, [switch]$RequireAppServerRequalification) {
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
    $status = (Invoke-BridgeCli @('status')).status
    Assert-OwnedBridge $status
    $startup = Read-UpdateStartup
    Assert-UpdateStartup $startup $startup $status
    if ($status.backend.phase -cne 'ready') { throw 'The installed Bridge must reach readiness before an update can be verified.' }
    $sameRelease = $previousRelease -and $nextRelease.name -ceq $previousRelease.name
    if ($sameRelease) {
        if ((Get-UpdateInventory $app) -cne (Get-UpdateInventory $candidateApp) -or
            (Get-UpdateInventory $runtime -IgnoreRuntimeSettings) -cne (Get-UpdateInventory $candidateRuntime -IgnoreRuntimeSettings) -or
            (Get-UpdateInventory $launcherFolder -Launcher -IgnoreLauncherConfiguration) -cne (Get-UpdateInventory $candidateLauncher -Launcher)) {
            throw 'This release identifier already belongs to different Bridge package bytes.'
        }
        if (-not $reconcile) {
            Confirm-InstalledBridgeReleaseReady $status $nextRelease
            return
        }
    }
    Assert-UpdateKnownControllers $status $startup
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
    $controllerStopAttempted = $bootAttempted = $false
    $backup = $null
    $candidateHost = $null
    $daemon = Get-UpdateDaemon $qualification $priorDaemonPin
    $launcherLease = $null
    try {
        if (-not $ExistingLauncherLease) { $launcherLease = Open-UpdateLauncherLease }
        if ($reconcile -and $priorDaemonPin -and $daemon.Path -ieq (Get-TestedAppServerExecutable $priorDaemonPin)) { $reconcile = $false }
        if ($selection) { Confirm-UnchangedManagedAppServer $selection $qualification $daemon $priorDaemonPin -VerifyReportedVersion:$reconcile }
        if ($sameRelease -and -not $reconcile) {
            Confirm-InstalledBridgeReleaseReady $status $nextRelease
            return
        }
        $qualifiedSha = if ($reconcile) { $NativePin.sha256 }
        Assert-UpdateIdle -PackagedAppServerSha256 $qualifiedSha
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
        $controllerStopAttempted = $true
        Stop-UpdateControllers $status $startup -PackagedAppServerSha256 $qualifiedSha
        $backup = Backup-UpdateState
        if ((Read-UpdatePairing (Join-Path $backup 'data')) -cne $pairing -or (Read-UpdatePairing $state) -cne $pairing -or
            (Get-UpdateInventory $app) -cne $oldAppInventory -or (Get-UpdateInventory $runtime) -cne $oldRuntimeInventory -or
            (Get-UpdateInventory $launcherFolder -Launcher) -cne $oldLauncherInventory -or $daemon.HasExited) {
            throw 'The installed Bridge package, pairing, backup, or App Server changed during drain.'
        }
        Write-UpdateTransition $history @{
            schema = 3; release = $nextRelease.name; backup = Split-Path -Leaf $backup; oldHost = $status.hostInstance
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
        Write-Host "Starting Bridge $($nextRelease.name)."
        $bootAttempted = $true
        Start-UpdatedBridge $startup $status.hostInstance ([ref]$candidateHost) | Out-Null
        if ($selection) { Confirm-UnchangedManagedAppServer $selection $qualification $daemon $priorDaemonPin -VerifyReportedVersion:$reconcile }
        if ((Get-UpdateInventory $app) -cne $nextAppInventory -or (Get-UpdateInventory $runtime) -cne $nextRuntimeInventory -or
            (Get-UpdateInventory $launcherFolder -Launcher) -cne $nextLauncherInventory -or
            (Read-UpdatePairing $state) -cne $pairing -or (Get-UpdateHash $settingsPath) -cne $settingsHash -or
            (Get-UpdateHash $descriptor) -cne $descriptorHash -or $daemon.HasExited) {
            throw 'The updated Bridge did not preserve the verified package, settings, pairing, or App Server.'
        }
        Write-NewJson (Join-Path $history 'completed.json') @{ schema = 1; release = $nextRelease.name; ready = $true }
        Write-Host "Bridge $($nextRelease.name) is ready. Pairing and startup were preserved. Previous files are retained."
    }
    catch {
        $failure = $_
        if (-not $controllerStopAttempted) { throw }
        try {
            if ($bootAttempted) {
                $replacement = Invoke-BridgeCli @('status') -AllowUnavailable
                if ($replacement) {
                    if (-not $candidateHost -or $replacement.status.hostInstance -cne $candidateHost) { throw 'The controller outcome is ambiguous.' }
                    Stop-UpdateControllers $replacement.status $startup -EmptyBackend
                } else { Assert-UpdateControllersAbsent }
            } elseif (-not $oldAppMoved -and -not $oldRuntimeMoved) {
                $original = Invoke-BridgeCli @('status') -AllowUnavailable
                if ($original) {
                    Assert-OwnedBridge $original.status
                    if ($original.status.hostInstance -cne $status.hostInstance -or $original.status.backend.phase -cnotin 'stopped', 'ready') {
                        throw 'The original controller outcome is ambiguous.'
                    }
                    if ($original.status.backend.phase -ceq 'stopped') {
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
            Start-UpdatedBridge $startup $status.hostInstance | Out-Null
            if ((Read-UpdatePairing $state) -cne $pairing -or
                (Get-UpdateInventory $launcherFolder -Launcher) -cne $oldLauncherInventory) {
                throw 'The restored Bridge pairing or launcher could not be verified.'
            }
            if (Test-Path -LiteralPath (Join-Path $history 'transition.json')) {
                Write-NewJson (Join-Path $history 'recovered.json') @{ schema = 1; ready = $true }
            }
            Write-Host 'The previous Bridge was restored and reached readiness.'
        }
        catch {
            if ($_ -ne $failure) { Write-Warning "Update stopped before rollback could be verified. Preserve the update directory at $history." }
        }
        throw $failure
    }
    finally {
        if ($launcherLease) { $launcherLease.Dispose() }
        $daemon.Dispose()
    }
}

function Assert-AppServerOwnerAbsent {
    $paths = @(
        (Join-Path $codexHome 'app-server-daemon\daemon.pid'),
        (Join-Path $codexHome 'app-server-control\app-server-control.sock')
    )
    foreach ($path in $paths) {
        if (Get-Item -LiteralPath $path -Force -ErrorAction SilentlyContinue) {
            throw 'App Server retained an ownership record. Setup cannot confirm that it stopped.'
        }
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
            if (-not (Confirm-InterruptedAppServerOutcome $entry.FullName)) {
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

function Confirm-InterruptedAppServerOutcome([string]$History) {
    try {
        $record = Read-UpdateJson (Join-Path $History 'pending.json') 32768
        $current = Read-ManagedAppServerSelection $codexHome
        if ($record.schema -ne 1) { return $false }
        if (-not $current) {
            if ($existingAtStart -or $record.oldHost -or $record.previous) { return $false }
            Assert-AppServerOwnerAbsent
            Write-NewJson (Join-Path $History 'restored.json') @{ schema = 1; version = $null; started = $false; reconciled = $true }
            return $true
        }
        $file = if ($current.sha256 -ceq $record.target.sha256 -and $current.version -ceq $record.target.version) { 'completed.json' }
        elseif ($current.sha256 -ceq $record.previous.sha256 -and $current.version -ceq $record.previous.version) { 'restored.json' }
        else { return $false }
        if (-not $record.oldHost) {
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
        if ($file -ceq 'restored.json' -and $record.previousUntested -eq $true) {
            if ([version]$current.version -le [version]$pin.version) { return $false }
        } elseif ($pin.version -cne $current.version -or $pin.sha256 -cne $current.sha256) { return $false }
        if ($file -ceq 'restored.json' -and (Get-UpdateHash (Join-Path $launcherFolder 'launcher.json')) -cne $record.launcherHash) { return $false }
        $installed = Read-InstalledSetup
        $Port = $installed.settings.port
        $runtime = Join-Path $installPath 'runtime'
        $bridgeImage = Join-Path $installPath 'app\CodexMobileBridge.exe'
        $status = (Invoke-BridgeCli @('status') -AllowUnavailable).status
        if (-not $status) {
            # The prior transaction recorded a proven ready Bridge. If no owner
            # remains and the exact package/configuration survived, restore it.
            Assert-UpdateControllersAbsent
            $status = Start-UpdatedBridge @{ startup = $record.startup } $record.oldHost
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
    catch { return $false }
}

function Invoke-SetupAppServerUpdate {
    param([Parameter(Mandatory)]$Pin, [switch]$UpdateBridge, [string]$PayloadDirectory = $PSScriptRoot)
    if ($existingAtStart -and (Restore-InterruptedBridgeUpdate $Pin)) { throw 'The previous Bridge was recovered. Run Setup again to request an update.' }
    Assert-NoInterruptedAppServerUpdate $base
    $installedPin = if ($existingAtStart) { Read-InstalledAppServerPin $installPath $descriptor } else { $null }
    $plan = Get-SetupAppServerUpdatePlan $codexHome $Pin $installedPin -AllowUntestedCurrent:$existingAtStart
    if ($plan.action -ceq 'unchanged') {
        $reconcile = $existingAtStart -and ($installedPin.sha256 -cne $Pin.sha256 -or $installedPin.version -cne $Pin.version)
        if ($existingAtStart) {
            if ($reconcile -and (-not $UpdateBridge -or [version]$installedPin.version -ge [version]$Pin.version)) {
                throw 'The selected App Server does not match the installed launcher qualification. Reconcile the running profile before updating.'
            }
            if (-not $reconcile) { Confirm-ManagedAppServerRunning $codexHome $plan.previous }
        }
        if ($UpdateBridge) {
            Invoke-InstalledBridgeUpdate (Read-InstalledSetup) -PayloadDirectory $PayloadDirectory -NativePin $Pin -RequireAppServerRequalification:$reconcile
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

    $registration = Get-SharedDesktopRegistration
    if ($registration.stockStartupEnabled) { throw 'Disable the stock Codex Desktop startup entry before an App Server update.' }
    $desktopLease = Open-UpdateLauncherLease -AppServerUpdate
    try {
        $history = Join-Path $base ('app-server-update-' + [guid]::NewGuid().ToString('N'))
        Assert-SafePath $history
        [void][IO.Directory]::CreateDirectory($history)
        $installer = Join-Path $history 'openai-install.ps1'
        if (-not $existingAtStart) {
            $running = @(Get-Process -Name 'ChatGPT','codex','CodexMobileBridge','CodexMobile.Server' -ErrorAction SilentlyContinue)
            try { if ($running.Count -ne 0) { throw 'Close Codex Desktop, App Server and Bridge before installing App Server without an installed Bridge profile.' } }
            finally { foreach ($process in $running) { $process.Dispose() } }
            Assert-AppServerOwnerAbsent
            Save-QualifiedAppServerInstaller $installer
            $before = Get-SetupAppServerUpdatePlan $codexHome $Pin $null
            if ($before.action -cne $plan.action -or $before.previous.release -cne $plan.previous.release) { throw 'The App Server selection changed before installation.' }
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
        $status = (Invoke-BridgeCli @('status')).status
        Assert-OwnedBridge $status
        if ($status.backend.phase -cne 'ready') { throw 'Bridge needs verified source readiness before replacing App Server.' }
        $startup = Read-UpdateStartup
        Assert-UpdateStartup $startup $startup $status
        Assert-UpdateSettled $status.backend.processId
        Assert-UpdateIdle -AppServerUpdate -SelectedAppServerSha256 $selectedSha
        Confirm-ManagedAppServerRunning $codexHome $plan.previous
        if ($plan.previousUntested) {
            $daemon = Get-UpdateDaemon $qualification -ExpectedBinary $plan.previous.binary
            $daemon.Dispose()
        }
        Save-QualifiedAppServerInstaller $installer
        if ($UpdateBridge) {
            Invoke-InstalledBridgeUpdate $installed -PayloadDirectory $PayloadDirectory -NativePin $Pin -ExistingLauncherLease $desktopLease
            Write-Host 'Bridge reached verified readiness. Continuing with the requested App Server update.'
            $status = (Invoke-BridgeCli @('status')).status
            Assert-OwnedBridge $status
            Assert-UpdateStartup (Read-UpdateStartup) $startup $status
            if ($status.backend.phase -cne 'ready') { throw 'The new Bridge could not confirm readiness before replacing App Server.' }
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
    finally { $desktopLease.Dispose() }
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
    $controllerStopAttempted = $false
    $nativeStopped = $false
    $configChanged = $false
    $newHost = $null
    $selectedSha = if ($Plan.previousUntested) { $Plan.previous.sha256 }
    $daemon = Get-UpdateDaemon $Qualification -ExpectedBinary $Plan.previous.binary
    try {
        $null = Assert-CurrentAppServerSelection $Plan.previous
        Assert-UpdateKnownControllers $Status $Startup
        Assert-UpdateIdle -AppServerUpdate -SelectedAppServerSha256 $selectedSha
        Confirm-ManagedAppServerRunning $codexHome $Plan.previous
        Write-NewJson (Join-Path $History 'pending.json') @{
            schema = 1; previous = $Plan.previous; target = $Plan.pin; marker = $markerValue; previousUntested = [bool]$Plan.previousUntested
            originalLauncher = $originalConfig; oldHost = $Status.hostInstance; startup = $Startup.startup
            pairingDigest = Get-UpdateTextDigest $pairing; launcherHash = $configHash
            settingsHash = $settingsHash; descriptorHash = $descriptorHash; startupHash = $startupHash
        }
        $controllerStopAttempted = $true
        Stop-UpdateControllers $Status $Startup
        $bridgeDrained = $true
        $backup = Backup-UpdateState
        if ((Read-UpdatePairing (Join-Path $backup 'data')) -cne $pairing) { throw 'The Bridge state backup changed pairing.' }
        Stop-QualifiedAppServer $Plan.previous $daemon (Join-Path $History 'previous-stop') -SelectedAppServerSha256 $selectedSha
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
        if (-not $controllerStopAttempted -or $failure.Exception.Data['processPending']) { throw }
        try {
            $observed = Invoke-BridgeCli @('status') -AllowUnavailable
            if (-not $bridgeDrained -and $observed) {
                Assert-OwnedBridge $observed.status
                if ($observed.status.hostInstance -cne $Status.hostInstance) { throw 'The Bridge controller changed during drain.' }
                if ($observed.status.backend.phase -ceq 'stopped') {
                    Invoke-BridgeCli @('--expected-host', $Status.hostInstance, '--operation', [guid]::NewGuid().ToString(), 'start') | Out-Null
                }
                $original = (Invoke-BridgeCli @('--expected-host', $Status.hostInstance, 'status')).status
                Assert-UpdateStartup (Read-UpdateStartup) $Startup $original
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
                $daemon = Get-UpdateDaemon $nextConfiguration -ExpectedBinary $liveNative.binary
                try {
                    Assert-UpdateIdle -AppServerUpdate
                    Stop-UpdateControllers $observed.status $Startup -EmptyBackend
                    Stop-QualifiedAppServer $liveNative $daemon (Join-Path $History 'replacement-stop')
                }
                finally { $daemon.Dispose(); $daemon = $previousDaemon }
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
        catch { if ($_ -ne $failure) { Write-Warning "App Server rollback could not be verified. Preserve the update directory at $History." } }
        throw $failure
    }
    finally { $daemon.Dispose() }
}
