function Invoke-SetupShutdownInspection([string]$PayloadDirectory, [string]$Arguments) {
    $inspector = Join-Path $PayloadDirectory 'setup-inspector\CodexMobileSetupInspector.exe'
    $start = [Diagnostics.ProcessStartInfo]::new($inspector, $Arguments)
    $start.UseShellExecute = $false
    $start.CreateNoWindow = $true
    $start.RedirectStandardError = $true
    # Keep the handle from launch. Windows PowerShell can return a detached
    # Start-Process object with an empty ExitCode after a bounded wait.
    $process = [Diagnostics.Process]::Start($start)
    if (-not $process) { throw 'Setup could not start its inspection utility.' }
    try {
        $diagnostic = $process.StandardError.ReadToEndAsync()
        if (-not $process.WaitForExit(90000)) {
            if (-not $process.HasExited) { $process.Kill(); $null = $process.WaitForExit(5000) }
            throw 'Windows did not finish checking or closing the update processes.'
        }
        $exitCode = $process.ExitCode
        $message = if ($diagnostic.Wait(5000)) { $diagnostic.Result.Trim() } else { '' }
        return @{ succeeded = $exitCode -eq 0; exitCode = $exitCode; message = $message }
    }
    finally { $process.Dispose() }
}

function Assert-SetupDesktopPreflight([string]$PayloadDirectory = $PSScriptRoot) {
    $configuration = Join-Path $launcherFolder 'launcher.json'
    $result = Invoke-SetupShutdownInspection $PayloadDirectory ('--preflight "{0}"' -f $configuration)
    if (-not $result.succeeded) {
        if ($result.message) { throw $result.message }
        throw 'Setup could not verify the shared App Server. See shared-launcher\preflight-status.json.'
    }
}

function Test-SetupAppServerStopped([string]$PayloadDirectory = $PSScriptRoot) {
    $configuration = Join-Path $launcherFolder 'launcher.json'
    $result = Invoke-SetupShutdownInspection $PayloadDirectory ('--verify-app-server-stopped "{0}"' -f $configuration)
    return ($result.succeeded -and -not (Test-SetupManagedDaemonStarting))
}

function Test-SetupManagedDaemonStarting {
    $package = Join-Path $codexHome 'packages\app-server-daemon'
    $imagePattern = '\A{0}\\(?:current|releases\\[^\\/]+)\\bin\\codex\.exe\z' -f [regex]::Escape($package)
    foreach ($process in Get-CimInstance Win32_Process -Filter "Name='codex.exe'" -OperationTimeoutSec 5) {
        if ($process.ExecutablePath -inotmatch $imagePattern) { continue }
        $command = $process.CommandLine
        if (-not $command -or $command -cmatch '\A(?:"[^"]+"|\S+)\s+app-server(?=\s|$)(?:\s+daemon\s+(?:start|restart)(?=\s|$)|.*\s--managed-daemon(?=\s|$))') {
            return $true
        }
    }
    return $false
}

function Close-SetupUpdateBlockers {
    param(
        [string]$PayloadDirectory = $PSScriptRoot,
        [switch]$AppServerUpdate,
        [switch]$AppServerStopped,
        [switch]$FreshInstall,
        [string]$PackagedAppServerSha256,
        [string]$SelectedAppServerSha256
    )
    $configuration = Join-Path $launcherFolder 'launcher.json'
    $mode = if ($FreshInstall) { 'fresh-app-server' } elseif ($AppServerUpdate) { 'app-server' } else { 'bridge' }
    $daemon = if ($AppServerStopped) { 'stopped' } else { 'running' }
    $pinKind = 'none'
    $digest = '-'
    if ($PackagedAppServerSha256) { $pinKind = 'packaged'; $digest = $PackagedAppServerSha256 }
    if ($SelectedAppServerSha256) { $pinKind = 'selected'; $digest = $SelectedAppServerSha256 }
    if ($pinKind -ne 'none' -and $digest -cnotmatch '\A[a-f0-9]{64}\z') { throw 'The verified App Server digest is invalid.' }
    if ($AppServerStopped -and (Test-SetupManagedDaemonStarting)) { throw 'The managed App Server started while Setup was checking its state.' }
    $arguments = '--close-update-blockers "{0}" {1} {2} {3} {4}' -f $configuration, $mode, $daemon, $pinKind, $digest
    Write-Host "Checking update blockers. Operation: $mode. App Server: $daemon. Qualification: $pinKind."
    $result = Invoke-SetupShutdownInspection $PayloadDirectory $arguments
    Write-Host "Update blocker check exit code: $($result.exitCode)."
    if (-not $result.succeeded) {
        if ($result.message) { throw $result.message }
        throw "The Setup inspection utility exited with code $($result.exitCode) while verifying or closing the update processes."
    }
}

function Close-SetupPairingWindows([string]$PayloadDirectory = $PSScriptRoot) {
    $image = Join-Path $installPath 'app\CodexMobileBridge.exe'
    $session = (Get-Process -Id $PID).SessionId
    $currentUser = [Security.Principal.WindowsIdentity]::GetCurrent()
    try { $sid = $currentUser.User.Value }
    finally { $currentUser.Dispose() }

    $imagePattern = [regex]::Escape($image)
    $settingsPattern = [regex]::Escape($settingsPath)
    $pairingArguments = '\A(?:"{0}"|{0})\s+--add-phone\s+--settings\s+(?:"{1}"|{1})\s*\z' -f $imagePattern, $settingsPattern
    foreach ($process in Get-Process -Name 'CodexMobileBridge' -ErrorAction SilentlyContinue) {
        try {
            if ($process.HasExited -or $process.SessionId -ne $session -or $process.Path -ine $image) { continue }
            $row = Get-CimInstance Win32_Process -Filter ('ProcessId = {0}' -f $process.Id)
            if (-not $row -or $row.CommandLine -inotmatch $pairingArguments) { continue }
            $owner = Invoke-CimMethod -InputObject $row -MethodName GetOwnerSid
            if ($owner.ReturnValue -ne 0 -or $owner.Sid -cne $sid -or
                [Math]::Abs(($row.CreationDate.ToUniversalTime() - $process.StartTime.ToUniversalTime()).TotalMilliseconds) -ge 1) {
                throw 'Setup could not confirm the Add phone window owner.'
            }
            if (-not $process.HasExited) { $null = $process.CloseMainWindow() }
            if (-not $process.WaitForExit(5000)) { throw 'The Add phone window did not confirm exit.' }
        }
        finally { $process.Dispose() }
    }
}
