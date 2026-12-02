function Get-SharedDesktopRegistration {
    $family = 'OpenAI.Codex_2p2nqsd0c76g0'
    $packages = @(Get-AppxPackage -Name 'OpenAI.Codex' -ErrorAction Stop |
        Where-Object PackageFamilyName -CEQ $family)
    if ($packages.Count -ne 1) {
        throw 'Install Codex Desktop from Microsoft Store at https://apps.microsoft.com/detail/9PLM9XGG6VKS and sign in as the Windows user running this installer.'
    }
    $package = $packages[0]
    $version = $package.Version.ToString()
    if ($version -cne '26.1120.6357.0') {
        throw "Installed Codex Desktop $version needs qualification for shared App Server. This installer supports 26.1120.6357.0."
    }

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
        desktopVersion = $version
        desktopExecutable = $desktopExecutable
        stockStartupEnabled = $stockStartupEnabled
    }
}

function Get-SharedDesktopQualification {
    param(
        [Parameter(Mandatory)][string]$DescriptorPath,
        [Parameter(Mandatory)][string]$NativeExecutable
    )
    $registration = Get-SharedDesktopRegistration
    $nativeHash = '3f42b12274b353ecb3ec555e6c8d0a43f6c6cb29c3a546179bc12dee4855deb6'
    if (-not [IO.File]::Exists($NativeExecutable)) {
        throw "Install managed Codex App Server 0.172.0 separately at $NativeExecutable. Use the official installer at https://github.com/openai/codex/blob/rust-v0.172.0/scripts/install/install.ps1 with CODEX_INSTALL_DAEMON_ONLY=1 and -Release 0.172.0."
    }
    if ((Get-FileHash -LiteralPath $NativeExecutable -Algorithm SHA256 -ErrorAction Stop).Hash -ine $nativeHash) {
        throw 'The managed App Server executable differs from the qualified Codex 0.172.0 Windows x64 binary.'
    }
    [pscustomobject]@{
        descriptorPath = [IO.Path]::GetFullPath($DescriptorPath)
        desktopVersion = $registration.desktopVersion
        nativeSha256 = $nativeHash
        desktopExecutable = $registration.desktopExecutable
        stockStartupEnabled = $registration.stockStartupEnabled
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
