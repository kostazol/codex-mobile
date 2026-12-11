function Get-SharedDesktopRegistration {
    $family = 'OpenAI.Codex_2p2nqsd0c76g0'
    $packages = @(Get-AppxPackage -Name 'OpenAI.Codex' -ErrorAction Stop |
        Where-Object PackageFamilyName -CEQ $family)
    if ($packages.Count -ne 1) {
        throw 'Install Codex Desktop from Microsoft Store at https://apps.microsoft.com/detail/9PLM9XGG6VKS and sign in as the Windows user running this installer.'
    }
    $package = $packages[0]
    $testedVersion = '26.1123.13983.0'

    $manifest = Get-AppxPackageManifest -Package $package.PackageFullName -ErrorAction Stop
    $app = $manifest.SelectSingleNode("/*[local-name()='Package']/*[local-name()='Applications']/*[local-name()='Application' and @Id='App']")
    if ($null -eq $app -or $app.GetAttribute('Executable').Replace('\', '/') -ine 'app/ChatGPT.exe') {
        throw 'The registered Codex Desktop executable did not match the qualified application.'
    }
    $desktopExecutable = Join-Path $package.InstallLocation 'app\ChatGPT.exe'
    if (-not [IO.File]::Exists($desktopExecutable)) { throw 'The registered Codex Desktop executable is missing.' }
    [pscustomobject]@{
        testedDesktopVersion = $testedVersion
        desktopExecutable = $desktopExecutable
    }
}

function Get-SharedDesktopQualification {
    param(
        [Parameter(Mandatory)][string]$DescriptorPath,
        [Parameter(Mandatory)][string]$NativeExecutable,
        $NativePin,
        $PreviousNativePin,
        [string]$CodexProfileDirectory
    )
    $registration = Get-SharedDesktopRegistration
    if (-not [IO.File]::Exists($NativeExecutable)) {
        throw 'Managed App Server is missing. Run Setup with -UpdateAppServer to install the pinned release.'
    }
    $nativeHash = (Get-FileHash -LiteralPath $NativeExecutable -Algorithm SHA256 -ErrorAction Stop).Hash.ToLowerInvariant()
    $legacy = Get-LegacyAppServerPin
    $testedPins = @($legacy)
    if ($NativePin) { $testedPins += $NativePin }
    if ($PreviousNativePin) { $testedPins += $PreviousNativePin }
    $testedPin = $testedPins | Where-Object { $_.sha256 -ceq $nativeHash } | Select-Object -First 1
    $untestedSelection = $null
    if ($testedPin) {
        $nativeVersion = $testedPin.version
    } else {
        $mismatch = 'The managed App Server executable differs from the releases qualified by this Setup.'
        if (-not $CodexProfileDirectory -or [IO.Path]::GetFullPath($NativeExecutable) -ine
            (Join-Path $CodexProfileDirectory 'packages\app-server-daemon\current\bin\codex.exe')) {
            throw $mismatch
        }
        $selected = Read-ManagedAppServerSelection $CodexProfileDirectory
        $testedPin = if ($PreviousNativePin) { $PreviousNativePin } elseif ($NativePin) { $NativePin } else { $legacy }
        if (-not $selected -or $selected.sha256 -cne $nativeHash -or
            -not (Test-NewerManagedAppServer $selected $testedPin $testedPins)) {
            throw $mismatch
        }
        $nativeVersion = $selected.version
        $untestedSelection = $selected
        Write-Warning "App Server $nativeVersion has not been tested with this Bridge. The tested version is $($testedPin.version)."
    }
    [pscustomobject]@{
        descriptorPath = [IO.Path]::GetFullPath($DescriptorPath)
        desktopVersion = $registration.testedDesktopVersion
        nativeSha256 = $nativeHash
        nativeVersion = $nativeVersion
        testedNativePin = $testedPin
        untestedSelection = $untestedSelection
        desktopExecutable = $registration.desktopExecutable
    }
}

function Get-LegacyAppServerPin {
    return @{ schema = 1; version = '0.172.0'; sha256 = '3f42b12274b353ecb3ec555e6c8d0a43f6c6cb29c3a546179bc12dee4855deb6' }
}

function Test-NewerManagedAppServer($Selection, $Baseline, [array]$TestedPins) {
    return [version]$Selection.version -gt [version]$Baseline.version -and $TestedPins.version -cnotcontains $Selection.version
}

function Read-InstalledAppServerPin([string]$InstallDirectory, [string]$DescriptorPath,
    [string]$LauncherConfig = (Join-Path $InstallDirectory 'shared-launcher\launcher.json')) {
    $advertised = Read-SetupAppServerPin $InstallDirectory -Optional
    Assert-SafeFile $LauncherConfig
    if ((Get-Item -LiteralPath $LauncherConfig).Length -gt 32768) { throw 'The installed launcher configuration is too large.' }
    $saved = [IO.File]::ReadAllText($LauncherConfig) | ConvertFrom-Json
    if ($saved.descriptorPath -ine $DescriptorPath -or $saved.nativeSha256 -cnotmatch '\A[a-f0-9]{64}\z') {
        throw 'The installed launcher native identity could not be verified.'
    }
    if ($advertised -and $saved.nativeSha256 -ceq $advertised.sha256 -and
        (-not $saved.nativeVersion -or $saved.nativeVersion -ceq $advertised.version)) { return $advertised }
    # App Server-only Setup can advance the active qualification without
    # replacing the installed Bridge build or its advertised target.
    if ($saved.nativeVersion -is [string] -and $saved.nativeVersion -cmatch '\A\d{1,5}\.\d{1,5}\.\d{1,5}\z') {
        return @{ schema = 1; version = $saved.nativeVersion; sha256 = $saved.nativeSha256 }
    }
    $legacy = Get-LegacyAppServerPin
    if (-not $saved.nativeVersion -and $saved.nativeSha256 -ceq $legacy.sha256) { return $legacy }
    throw 'The installed App Server pin could not be verified.'
}

function Read-SetupAppServerPin([string]$PayloadDirectory, [switch]$Optional) {
    $name = Join-Path $PayloadDirectory 'app\app-server-compatibility.json'
    if ($Optional -and -not (Test-Path -LiteralPath $name)) { return $null }
    Assert-SafePath (Split-Path -Parent $name)
    Assert-SafeFile $name
    if ((Get-Item -LiteralPath $name).Length -gt 2048) { throw 'The App Server release pin is too large.' }
    $pin = [IO.File]::ReadAllText($name) | ConvertFrom-Json
    if ((($pin.PSObject.Properties.Name | Sort-Object -CaseSensitive) -join ',') -cne 'schema,sha256,version' -or
        $pin.schema -isnot [int] -or $pin.schema -ne 1 -or $pin.version -isnot [string] -or
        $pin.version -cnotmatch '\A(0|[1-9]\d{0,4})\.(0|[1-9]\d{0,4})\.(0|[1-9]\d{0,4})\z' -or
        $pin.sha256 -isnot [string] -or $pin.sha256 -cnotmatch '\A[a-f0-9]{64}\z') {
        throw 'The App Server release pin is invalid.'
    }
    return $pin
}

function Read-ManagedAppServerSelection([string]$CodexProfileDirectory) {
    $packageRoot = Join-Path $CodexProfileDirectory 'packages\app-server-daemon'
    Assert-SafePath $packageRoot
    $existing = @(Get-ChildItem -LiteralPath $packageRoot -Force -ErrorAction Stop | Where-Object Name -CEQ 'current')
    if ($existing.Count -eq 0) { return $null }
    if ($existing.Count -ne 1 -or $existing[0].LinkType -cne 'Junction') {
        throw 'The existing App Server selection is not an owned Windows junction.'
    }
    $anchor = Join-Path $packageRoot 'releases'
    $target = [IO.Path]::GetFullPath([string]$existing[0].Target[0])
    $release = Split-Path -Leaf $target
    if ((Split-Path -Parent $target) -ine $anchor -or
        $release -cnotmatch '\A(?<version>(0|[1-9]\d{0,4})\.(0|[1-9]\d{0,4})\.(0|[1-9]\d{0,4}))-x86_64-pc-windows-msvc\z') {
        throw 'The selected App Server release or architecture could not be verified.'
    }
    $version = $Matches.version
    $binary = Join-Path $target 'bin\codex.exe'
    Assert-SafePath (Split-Path -Parent $binary)
    Assert-SafeFile $binary
    return [pscustomobject]@{
        version = $version
        sha256 = (Get-FileHash -LiteralPath $binary -Algorithm SHA256).Hash.ToLowerInvariant()
        binary = $binary
        release = $release
    }
}

function Get-SetupAppServerUpdatePlan([string]$CodexProfileDirectory, $Pin, $InstalledPin, [switch]$AllowUntestedCurrent) {
    if ([Runtime.InteropServices.RuntimeInformation]::OSArchitecture -ne 'X64') {
        throw 'This Setup qualifies the Windows x64 App Server. Windows ARM64 is not supported by this release.'
    }
    $root = Join-Path $CodexProfileDirectory 'packages\app-server-daemon'
    Assert-SafePath $root
    $previous = if (Test-Path -LiteralPath $root) { Read-ManagedAppServerSelection $CodexProfileDirectory } else { $null }
    if (-not $previous) { return @{ action = 'install'; previous = $null; pin = $Pin } }
    if ([version]$previous.version -gt [version]$Pin.version) { throw 'The selected App Server is newer. Setup will not downgrade it.' }
    if ($previous.version -ceq $Pin.version) {
        if ($previous.sha256 -cne $Pin.sha256) { throw 'The selected version has a different App Server executable.' }
        return @{ action = 'unchanged'; previous = $previous; pin = $Pin }
    }
    $qualified = if ($InstalledPin) { $InstalledPin } else { Get-LegacyAppServerPin }
    $previousUntested = $previous.version -cne $qualified.version -or $previous.sha256 -cne $qualified.sha256
    if ($previousUntested -and (-not $AllowUntestedCurrent -or -not $InstalledPin -or
        -not (Test-NewerManagedAppServer $previous $qualified @((Get-LegacyAppServerPin), $qualified, $Pin)))) {
        throw 'Setup could not verify the previous App Server release for rollback.'
    }
    return @{ action = 'advance'; previous = $previous; pin = $Pin; previousUntested = $previousUntested }
}

function Save-QualifiedAppServerInstaller([string]$File) {
    Add-Type -AssemblyName System.Net.Http
    $handler = [Net.Http.HttpClientHandler]::new()
    $handler.UseCookies = $false
    $handler.AllowAutoRedirect = $false
    $client = [Net.Http.HttpClient]::new($handler)
    $client.MaxResponseContentBufferSize = 65536
    $client.Timeout = [TimeSpan]::FromSeconds(20)
    try {
        $uri = 'https://raw.githubusercontent.com/openai/codex/fcff6f6317b59220fa4a928b10c8f75cc706960d/scripts/install/install.ps1'
        $bytes = $client.GetByteArrayAsync($uri).GetAwaiter().GetResult()
        $output = [IO.File]::Open($File, [IO.FileMode]::CreateNew, [IO.FileAccess]::Write, [IO.FileShare]::None)
        try { $output.Write($bytes, 0, $bytes.Length) }
        finally { $output.Dispose() }
        Assert-QualifiedAppServerInstaller $File
    }
    finally { $client.Dispose() }
}

function Assert-QualifiedAppServerInstaller([string]$File) {
    Assert-SafeFile $File
    $hash = (Get-FileHash -LiteralPath $File -Algorithm SHA256).Hash
    if ($hash -ine '9c7ec5ecb7c90718808d3ab1fc8b285f51f8c28f90c1505aadf333f96645c706') {
        throw 'The downloaded OpenAI installer does not match the reviewed release.'
    }
}

function Assert-AppServerPreparationActive([Threading.EventWaitHandle]$CancelEvent) {
    if ($CancelEvent -and $CancelEvent.WaitOne(0)) {
        throw [OperationCanceledException]::new('App Server preparation was canceled.')
    }
}

function Wait-AppServerPreparation($Process, $Stdout, $Stderr, [int]$TimeoutSeconds, [Threading.EventWaitHandle]$CancelEvent) {
    $elapsed = [Diagnostics.Stopwatch]::StartNew()
    while (-not ($Process.HasExited -and $Stdout.IsCompleted -and $Stderr.IsCompleted)) {
        if ($CancelEvent.WaitOne(200)) {
            # Only the directly started installer in the private home can be
            # stopped. Its scratch remains private to this attempt.
            $failure = [OperationCanceledException]::new('App Server preparation was canceled.')
            try { if (-not $Process.HasExited) { $Process.Kill() } }
            catch { $failure = [OperationCanceledException]::new($failure.Message, $_.Exception) }
            $failure.Data['processPending'] = $true
            throw $failure
        }
        if ($elapsed.Elapsed.TotalSeconds -ge $TimeoutSeconds) { return $false }
    }
    return $true
}

function Invoke-ManagedAppServerCommand([string]$Binary, [string]$CodexProfileDirectory, [string]$Command, [int]$TimeoutSeconds, [switch]$Installer, [string]$ProcessRecord, [switch]$PrepareOnly, [Threading.EventWaitHandle]$CancelEvent) {
    if ($CancelEvent -and (-not $PrepareOnly -or -not $Installer -or $ProcessRecord)) {
        throw 'Cancellation is available only for isolated App Server preparation.'
    }
    Assert-AppServerPreparationActive $CancelEvent
    $start = [Diagnostics.ProcessStartInfo]::new($Binary)
    $start.Arguments = $Command
    $start.UseShellExecute = $false
    $start.CreateNoWindow = $true
    $start.RedirectStandardOutput = $true
    $start.RedirectStandardError = $true
    foreach ($key in @($start.EnvironmentVariables.Keys)) {
        if ($key -match '^(CODEX_|PSModulePath$)') { $start.EnvironmentVariables.Remove($key) }
    }
    $start.EnvironmentVariables['CODEX_HOME'] = $CodexProfileDirectory
    if ($Installer) {
        $start.EnvironmentVariables['CODEX_INSTALL_DAEMON_ONLY'] = '1'
        $start.EnvironmentVariables['CODEX_NON_INTERACTIVE'] = '1'
        if ($PrepareOnly) {
            $temp = Join-Path $CodexProfileDirectory 'temp'
            Assert-SafePath $temp
            [void][IO.Directory]::CreateDirectory($temp)
            $start.EnvironmentVariables['TEMP'] = $temp
            $start.EnvironmentVariables['TMP'] = $temp
            $start.EnvironmentVariables['CODEX_INSTALL_DEFER_SELECTION'] = '1'
        }
    }
    if ($ProcessRecord) { Write-NewJson "$ProcessRecord.pending.json" @{ schema = 1; executable = $Binary } }
    Assert-AppServerPreparationActive $CancelEvent
    try { $process = [Diagnostics.Process]::Start($start) }
    catch {
        if ($ProcessRecord) { Write-NewJson "$ProcessRecord.exit.json" @{ schema = 1; started = $false } }
        throw
    }
    if ($null -eq $process) {
        if ($ProcessRecord) { Write-NewJson "$ProcessRecord.exit.json" @{ schema = 1; started = $false } }
        throw 'The qualified native command could not start.'
    }
    try {
        if ($ProcessRecord) {
            Write-NewJson "$ProcessRecord.process.json" @{
                schema = 1; pid = $process.Id; created = $process.StartTime.ToUniversalTime().ToFileTimeUtc().ToString()
            }
        }
        $stdout = $process.StandardOutput.ReadToEndAsync()
        $stderr = $process.StandardError.ReadToEndAsync()
        $finished = if ($CancelEvent) {
            Wait-AppServerPreparation $process $stdout $stderr $TimeoutSeconds $CancelEvent
        }
        else { $process.WaitForExit($TimeoutSeconds * 1000) }
        if (-not $finished) {
            # Do not terminate an official installer or its owned subprocesses while
            # selection might be in progress. The transaction remains pending.
            $failure = [TimeoutException]::new('The App Server command has not yet finished. Reconcile this update before retrying.')
            $failure.Data['processPending'] = $true
            if ($ProcessRecord) { $failure.Data['processRecord'] = "$ProcessRecord.process.json" }
            throw $failure
        }
        if ($ProcessRecord) { Write-NewJson "$ProcessRecord.exit.json" @{ schema = 1; started = $true; code = $process.ExitCode } }
        $null = $stderr.GetAwaiter().GetResult()
        $result = $stdout.GetAwaiter().GetResult()
        if ($result.Length -gt 65536) { throw 'The App Server command returned an oversized response.' }
        return @{ code = $process.ExitCode; stdout = $result }
    }
    finally { $process.Dispose() }
}

function Invoke-QualifiedAppServerInstall([string]$Script, [string]$CodexProfileDirectory, [string]$Version, [string]$ProcessRecord, [switch]$PrepareOnly, [Threading.EventWaitHandle]$CancelEvent) {
    Assert-QualifiedAppServerInstaller $Script
    if ($Version -cnotmatch '\A\d{1,5}\.\d{1,5}\.\d{1,5}\z') { throw 'An exact App Server release is required.' }
    $powershell = Join-Path $env:SystemRoot 'System32\WindowsPowerShell\v1.0\powershell.exe'
    $arguments = '-NoLogo -NoProfile -NonInteractive -ExecutionPolicy Bypass -File "{0}" -Release {1}' -f $Script, $Version
    $options = @{ Installer = $true; ProcessRecord = $ProcessRecord; PrepareOnly = $PrepareOnly; CancelEvent = $CancelEvent }
    $outcome = Invoke-ManagedAppServerCommand $powershell $CodexProfileDirectory $arguments 900 @options
    if ($outcome.code -ne 0) { throw "The pinned OpenAI daemon-only installer exited with code $($outcome.code) for App Server $Version." }
}

function Confirm-ManagedAppServerRunning([string]$CodexProfileDirectory, $Expected) {
    $result = Invoke-ManagedAppServerCommand $Expected.binary $CodexProfileDirectory 'app-server daemon version' 12
    if ($result.code -ne 0) { throw 'The official App Server version check could not reach the running daemon.' }
    $row = $result.stdout | ConvertFrom-Json
    if ($row.status -cne 'running' -or $row.backend -cne 'pid' -or $row.cliVersion -cne $Expected.version -or
        $row.managedCodexVersion -cne $Expected.version -or $row.appServerVersion -cne $Expected.version -or
        [IO.Path]::GetFullPath([string]$row.socketPath) -ine (Join-Path $CodexProfileDirectory 'app-server-control\app-server-control.sock')) {
        throw 'The running App Server, selected release and expected profile did not match.'
    }
}

function Read-SetupShortcut($Shell, [string]$Path) {
    $readback = $Shell.CreateShortcut($Path)
    try {
        return @{
            target = $readback.TargetPath
            arguments = $readback.Arguments
            directory = $readback.WorkingDirectory
        }
    }
    finally { [void][Runtime.InteropServices.Marshal]::FinalReleaseComObject($readback) }
}

function Test-NormalSetupShortcut($File) {
    return ($null -ne $File -and -not $File.PSIsContainer -and
        -not ($File.Attributes -band [IO.FileAttributes]::ReparsePoint) -and $File.Length -gt 0 -and $File.Length -le 32768)
}

function Get-BridgeStartMenuLink($Shell, [string]$Path, [string]$InstallDirectory, [string]$Target, [string]$Arguments, [string]$Settings) {
    $file = Get-Item -LiteralPath $Path -Force -ErrorAction SilentlyContinue
    if (-not $file) { return @{ path = $Path; action = 'create' } }
    if (-not (Test-NormalSetupShortcut $file)) { return @{ path = $Path; action = 'preserve' } }
    try {
        $hash = (Get-FileHash -LiteralPath $Path).Hash
        $existing = Read-SetupShortcut $Shell $Path
    } catch { return @{ path = $Path; action = 'preserve' } }
    if ($existing.target -ieq $Target -and $existing.directory -ieq $InstallDirectory -and $existing.arguments -ceq $Arguments) {
        return @{ path = $Path; action = 'keep'; hash = $hash }
    }

    $legacyDirectory = Join-Path (Split-Path -Parent $InstallDirectory) 'OpenBridge'
    $legacyArguments = '--show --settings "{0}"' -f $Settings
    if (($existing.target -ieq $Target -and $existing.directory -iin '', $InstallDirectory, (Split-Path -Parent $Target) -and
            $existing.arguments -ceq $legacyArguments) -or
        ($existing.target -ieq (Join-Path $legacyDirectory 'OpenBridge.exe') -and $existing.directory -ieq $legacyDirectory -and
            $existing.arguments -ceq '')) {
        return @{ path = $Path; action = 'upgrade'; hash = $hash }
    }
    return @{ path = $Path; action = 'preserve' }
}

function Remove-OwnedSharedDesktopShortcut($Shell, [string]$Folder, [string]$LauncherDirectory, [string]$Arguments) {
    $path = Join-Path $Folder 'Codex Desktop - Shared App Server.lnk'
    try {
        $file = Get-Item -LiteralPath $path -Force -ErrorAction SilentlyContinue
        if (-not (Test-NormalSetupShortcut $file)) { return }
        Assert-SafePath $Folder
        $hash = (Get-FileHash -LiteralPath $path).Hash
        $existing = Read-SetupShortcut $Shell $path
        if ($existing.target -ieq (Join-Path $LauncherDirectory 'SharedDesktopLauncher.exe') -and
            $existing.directory -ieq $LauncherDirectory -and $existing.arguments -ceq $Arguments -and
            (Get-FileHash -LiteralPath $path).Hash -ceq $hash) {
            [IO.File]::Delete($path)
        }
    } catch { Write-Warning "Setup could not verify or remove the former shared Desktop shortcut at $path. $($_.Exception.Message)" }
}

function Install-BridgeStartMenuShortcut {
    param(
        [Parameter(Mandatory)][string]$InstallDirectory,
        [Parameter(Mandatory)][string]$ProgramsFolder,
        [Parameter(Mandatory)][string]$DesktopFolder,
        [Parameter(Mandatory)][string]$StartupFolder,
        [switch]$CheckOnly
    )

    $directory = [IO.Path]::GetFullPath($InstallDirectory)
    $programs = [IO.Path]::GetFullPath($ProgramsFolder)
    Assert-SafePath $programs
    $target = Join-Path $directory 'app\CodexMobileBridge.exe'
    $settings = Join-Path $directory 'bridge.settings.json'
    $arguments = '--open --show --settings "{0}"' -f $settings
    if (-not $CheckOnly) {
        Assert-SafePath (Split-Path -Parent $target)
        Assert-SafeFile $target
        Assert-SafeFile $settings
    }

    $shell = New-Object -ComObject WScript.Shell
    try {
        $plan = Get-BridgeStartMenuLink $shell (Join-Path $programs 'Codex Mobile Bridge.lnk') $directory $target $arguments $settings
        if ($plan.action -cin 'create', 'preserve') {
            $fallback = Get-BridgeStartMenuLink $shell (Join-Path $programs 'Codex Mobile Bridge (Setup).lnk') $directory $target $arguments $settings
            if ($plan.action -ceq 'preserve' -or $fallback.action -cin 'upgrade', 'keep') { $plan = $fallback }
        }
        if ($plan.action -ceq 'preserve') { throw 'The two Codex Mobile Bridge Start Menu names are occupied by unrelated items.' }
        if ($CheckOnly) { return }
        if ($plan.action -cne 'keep') {
            [void][IO.Directory]::CreateDirectory($programs)
            $temporary = Join-Path $programs ('.CodexMobile-' + [Guid]::NewGuid().ToString('N') + '.lnk')
            try {
                $link = $shell.CreateShortcut($temporary)
                try {
                    $link.TargetPath = $target
                    $link.Arguments = $arguments
                    $link.WorkingDirectory = $directory
                    $link.Description = 'Open Codex Mobile Bridge'
                    $link.IconLocation = "$target,0"
                    $link.Save()
                }
                finally { [void][Runtime.InteropServices.Marshal]::FinalReleaseComObject($link) }
                $staged = Get-BridgeStartMenuLink $shell $temporary $directory $target $arguments $settings
                if ($staged.action -cne 'keep') { throw 'Setup could not stage the Bridge shortcut.' }
                if ($plan.action -ceq 'upgrade') {
                    Assert-SafeFile $plan.path
                    if ((Get-FileHash -LiteralPath $plan.path).Hash -cne $plan.hash) { throw 'The Bridge shortcut changed during Setup.' }
                    [IO.File]::Replace($temporary, $plan.path, [NullString]::Value)
                } else { [IO.File]::Move($temporary, $plan.path) }
            }
            finally { [IO.File]::Delete($temporary) }
        }
        $verified = Get-BridgeStartMenuLink $shell $plan.path $directory $target $arguments $settings
        if ($verified.action -cne 'keep') { throw 'The Bridge shortcut did not pass readback.' }
        $launcher = Join-Path $directory 'shared-launcher'
        Remove-OwnedSharedDesktopShortcut $shell $DesktopFolder $launcher ''
        Remove-OwnedSharedDesktopShortcut $shell $StartupFolder $launcher '--logon'
        Write-Host "Open $([IO.Path]::GetFileNameWithoutExtension($plan.path)) from the Windows Start menu."
    }
    finally { [void][Runtime.InteropServices.Marshal]::FinalReleaseComObject($shell) }
}
