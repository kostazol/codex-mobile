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
    $task = $app.SelectSingleNode(".//*[local-name()='Extension' and @Category='windows.startupTask']/*[local-name()='StartupTask' and @TaskId='App']")
    $stockStartupEnabled = $false
    if ($null -ne $task) {
        $key = 'HKCU:\Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\SystemAppData\' + $family + '\App'
        $state = Get-ItemProperty -LiteralPath $key -Name State -ErrorAction SilentlyContinue
        if ($null -ne $state) { $stockStartupEnabled = $state.State -in 2, 4 }
        else { $stockStartupEnabled = $task.GetAttribute('Enabled') -ieq 'true' }
    }
    [pscustomobject]@{
        testedDesktopVersion = $testedVersion
        desktopExecutable = $desktopExecutable
        stockStartupEnabled = $stockStartupEnabled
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
        stockStartupEnabled = $registration.stockStartupEnabled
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

function Invoke-ManagedAppServerCommand([string]$Binary, [string]$CodexProfileDirectory, [string]$Command, [int]$TimeoutSeconds, [switch]$Installer, [string]$ProcessRecord) {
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
    }
    if ($ProcessRecord) { Write-NewJson "$ProcessRecord.pending.json" @{ schema = 1; executable = $Binary } }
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
        if (-not $process.WaitForExit($TimeoutSeconds * 1000)) {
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

function Invoke-QualifiedAppServerInstall([string]$Script, [string]$CodexProfileDirectory, [string]$Version, [string]$ProcessRecord) {
    Assert-QualifiedAppServerInstaller $Script
    if ($Version -cnotmatch '\A\d{1,5}\.\d{1,5}\.\d{1,5}\z') { throw 'An exact App Server release is required.' }
    $powershell = Join-Path $env:SystemRoot 'System32\WindowsPowerShell\v1.0\powershell.exe'
    $arguments = '-NoLogo -NoProfile -NonInteractive -ExecutionPolicy Bypass -File "{0}" -Release {1}' -f $Script, $Version
    $outcome = Invoke-ManagedAppServerCommand $powershell $CodexProfileDirectory $arguments 900 -Installer -ProcessRecord $ProcessRecord
    if ($outcome.code -ne 0) { throw 'The pinned OpenAI daemon-only installer did not complete.' }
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

function Test-SharedDesktopShortcut {
    param($Shell, $Plan, [string]$Path)

    $file = Get-Item -LiteralPath $Path -Force -ErrorAction SilentlyContinue
    if ($null -eq $file) { return $false }
    if ($file.PSIsContainer -or ($file.Attributes -band [IO.FileAttributes]::ReparsePoint) -or $file.Length -gt 32768) {
        throw "Invalid or unrelated shortcut: $Path"
    }
    $readback = $Shell.CreateShortcut($Path)
    try {
        if ($readback.TargetPath -ine $Plan.Target -or $readback.Arguments -cne $Plan.Arguments -or
            $readback.WorkingDirectory -ine $Plan.WorkingDirectory) {
            throw "A different command owns the shortcut: $Path"
        }
    }
    finally { [void][Runtime.InteropServices.Marshal]::FinalReleaseComObject($readback) }
    return $true
}

function Install-SharedDesktopShortcuts {
    param(
        [Parameter(Mandatory)][string]$LauncherDirectory,
        [Parameter(Mandatory)][string]$DesktopFolder,
        [Parameter(Mandatory)][string]$StartupFolder,
        [string]$DesktopExecutable,
        [switch]$CheckOnly
    )

    $directory = [IO.Path]::GetFullPath($LauncherDirectory)
    $target = Join-Path $directory 'SharedDesktopLauncher.exe'
    if (-not $CheckOnly -and -not [IO.File]::Exists($target)) { throw 'The installed shared Desktop launcher is missing.' }
    $caption = 'Codex Desktop - Shared App Server.lnk'
    $plans = @(
        [pscustomobject]@{
            Path = Join-Path ([IO.Path]::GetFullPath($DesktopFolder)) $caption
            Target = $target
            Arguments = ''
            WorkingDirectory = $directory
            Description = 'Run Codex Desktop using the local Codex Mobile App Server'
        },
        [pscustomobject]@{
            Path = Join-Path ([IO.Path]::GetFullPath($StartupFolder)) $caption
            Target = $target
            Arguments = '--logon'
            WorkingDirectory = $directory
            Description = 'Start Codex Desktop on the local App Server when you sign in'
        }
    )
    if ($plans[0].Path -ieq $plans[1].Path) { throw 'Windows Desktop and Startup folders must be separate.' }

    $shell = New-Object -ComObject WScript.Shell
    $created = [Collections.Generic.List[object]]::new()
    try {
        $missing = foreach ($plan in $plans) {
            if (-not (Test-SharedDesktopShortcut $shell $plan $plan.Path)) { $plan }
        }
        if ($CheckOnly) { return }
        foreach ($plan in $missing) {
            $linkFolder = [IO.Path]::GetDirectoryName($plan.Path)
            [void][IO.Directory]::CreateDirectory($linkFolder)
            $temporary = Join-Path $linkFolder ('.CodexMobile-Desktop-' + [Guid]::NewGuid().ToString('N') + '.lnk')
            try {
                $link = $shell.CreateShortcut($temporary)
                try {
                    $link.TargetPath = $plan.Target
                    $link.Arguments = $plan.Arguments
                    $link.WorkingDirectory = $plan.WorkingDirectory
                    $link.Description = $plan.Description
                    if ($DesktopExecutable) { $link.IconLocation = "$DesktopExecutable,0" }
                    $link.Save()
                }
                finally { [void][Runtime.InteropServices.Marshal]::FinalReleaseComObject($link) }
                if (-not (Test-SharedDesktopShortcut $shell $plan $temporary)) { throw 'The shortcut could not be staged.' }
                $hash = (Get-FileHash -LiteralPath $temporary -ErrorAction Stop).Hash
                [IO.File]::Move($temporary, $plan.Path)
                $created.Add([pscustomobject]@{ Path = $plan.Path; Hash = $hash })
                if (-not (Test-SharedDesktopShortcut $shell $plan $plan.Path)) { throw 'The shortcut did not pass readback.' }
            }
            finally { [IO.File]::Delete($temporary) }
        }
    }
    catch {
        foreach ($entry in $created) {
            if ([IO.File]::Exists($entry.Path) -and (Get-FileHash -LiteralPath $entry.Path).Hash -ceq $entry.Hash) {
                [IO.File]::Delete($entry.Path)
            }
        }
        throw
    }
    finally { [void][Runtime.InteropServices.Marshal]::FinalReleaseComObject($shell) }
    [pscustomobject]@{ desktopShortcut = $plans[0].Path; startupShortcut = $plans[1].Path }
}
