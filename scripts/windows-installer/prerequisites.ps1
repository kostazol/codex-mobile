function Get-CodexMobileDotnetRoot {
    foreach ($name in 'DOTNET_ROOT_X64', 'DOTNET_ROOT') {
        $value = [Environment]::GetEnvironmentVariable($name, 'Process')
        if ([IO.Directory]::Exists($value)) { return [pscustomobject]@{ Path = $value; Source = $name } }
    }

    # The x64 apphost reads the architecture-specific key from Windows' 32-bit registry view.
    $machine = [Microsoft.Win32.RegistryKey]::OpenBaseKey('LocalMachine', 'Registry32')
    try {
        $key = $machine.OpenSubKey('SOFTWARE\dotnet\Setup\InstalledVersions\x64')
        if ($key) {
            try {
                $location = $key.GetValue('InstallLocation')
                if ($location) { return [pscustomobject]@{ Path = $location; Source = 'Windows registration' } }
            } finally { $key.Dispose() }
        }
    } finally { $machine.Dispose() }

    $location = Join-Path ([Environment]::GetFolderPath('ProgramFiles')) 'dotnet'
    if ([Runtime.InteropServices.RuntimeInformation]::OSArchitecture -eq 'Arm64') {
        $location = Join-Path $location 'x64'
    }
    return [pscustomobject]@{ Path = $location; Source = 'Windows default' }
}

function Test-CodexMobileAmd64Binary([string]$Path) {
    if (-not [IO.File]::Exists($Path)) { return $false }
    $reader = [IO.BinaryReader]::new([IO.File]::OpenRead($Path))
    try {
        if ($reader.BaseStream.Length -lt 64 -or $reader.ReadUInt16() -ne 0x5a4d) { return $false }
        $reader.BaseStream.Position = 60
        $peOffset = $reader.ReadInt32()
        if ($peOffset -lt 64 -or $peOffset -gt $reader.BaseStream.Length - 6) { return $false }
        $reader.BaseStream.Position = $peOffset
        return $reader.ReadUInt32() -eq 0x4550 -and $reader.ReadUInt16() -eq 0x8664
    } finally { $reader.Dispose() }
}

function Assert-CodexMobileStandaloneServer([string]$Directory, $Options) {
    $included = @($Options.includedFrameworks)
    $expected = @('Microsoft.NETCore.App', 'Microsoft.AspNetCore.App')
    if ($included.Count -ne 2 -or @($included | Where-Object { $_.version -cnotmatch '^10\.0\.\d+$' }).Count -or
        @(Compare-Object $expected $included.name -CaseSensitive).Count) {
        throw 'The installed self-contained server has invalid bundled .NET runtime requirements.'
    }
    foreach ($name in 'CodexMobile.Server.exe', 'hostfxr.dll', 'hostpolicy.dll', 'coreclr.dll', 'Microsoft.AspNetCore.Hosting.dll') {
        $file = Get-Item -LiteralPath (Join-Path $Directory $name) -Force -ErrorAction SilentlyContinue
        if (-not $file -or $file.PSIsContainer -or ($file.Attributes -band [IO.FileAttributes]::ReparsePoint) -or $file.Length -eq 0) {
            throw "The installed self-contained server is missing a normal bundled runtime file: $name."
        }
        if ($name -cne 'Microsoft.AspNetCore.Hosting.dll' -and -not (Test-CodexMobileAmd64Binary $file.FullName)) {
            throw "The installed self-contained server requires a Windows x64 binary: $name."
        }
    }
}

function Get-CodexMobileRuntimeRequirements([string]$PayloadDirectory, [switch]$AllowInstalledStandaloneRuntime) {
    $requirements = @{}
    $serverIsStandalone = $false
    $components = @('app\CodexMobileBridge', 'app\CodexMobileBridge.Cli', 'runtime\CodexMobile.Server',
        'shared-launcher\SharedDesktopLauncher')
    if (-not $AllowInstalledStandaloneRuntime) {
        $components += 'setup-inspector\CodexMobileSetupInspector'
    }
    foreach ($name in $components) {
        $file = Join-Path $PayloadDirectory ($name + '.runtimeconfig.json')
        $options = (Get-Content -Raw -LiteralPath $file | ConvertFrom-Json).runtimeOptions
        $frameworks = @($options.frameworks; $options.framework) | Where-Object { $null -ne $_ }
        if (-not $frameworks -and $AllowInstalledStandaloneRuntime -and $name -ceq 'runtime\CodexMobile.Server' -and $options.includedFrameworks) {
            Assert-CodexMobileStandaloneServer (Split-Path -Parent $file) $options
            $serverIsStandalone = $true
            continue
        }
        if (-not $frameworks) { throw 'The Setup payload is missing its framework-dependent runtime requirements.' }
        foreach ($framework in $frameworks) {
            if ($framework.name -notin 'Microsoft.NETCore.App', 'Microsoft.WindowsDesktop.App', 'Microsoft.AspNetCore.App' -or
                $framework.version -notmatch '^10\.0\.\d+$') { throw 'The Setup payload contains an unsupported .NET runtime requirement.' }
            $version = [Version]$framework.version
            if (-not $requirements.ContainsKey($framework.name) -or $version -gt $requirements[$framework.name]) {
                $requirements[$framework.name] = $version
            }
        }
    }
    $expected = @('Microsoft.NETCore.App', 'Microsoft.WindowsDesktop.App')
    if (-not $serverIsStandalone) { $expected += 'Microsoft.AspNetCore.App' }
    foreach ($name in $expected) {
        if (-not $requirements.ContainsKey($name)) { throw "The Setup payload is missing the $name runtime requirement." }
    }
    return $requirements
}

function Get-CodexMobileRuntimeVersion([string]$Directory, [Version]$Minimum, [string]$RequiredFile) {
    $versions = foreach ($item in Get-ChildItem -LiteralPath $Directory -Directory -ErrorAction SilentlyContinue) {
        if ($item.Name -match '^10\.0\.\d+$' -and [Version]$item.Name -ge $Minimum -and
            [IO.File]::Exists((Join-Path $item.FullName $RequiredFile))) { [Version]$item.Name }
    }
    return $versions | Sort-Object -Descending | Select-Object -First 1
}

function Assert-WindowsRuntimePrerequisites {
    param([Parameter(Mandatory)][string]$PayloadDirectory, [switch]$AllowInstalledStandaloneRuntime)

    $requirements = Get-CodexMobileRuntimeRequirements $PayloadDirectory -AllowInstalledStandaloneRuntime:$AllowInstalledStandaloneRuntime
    $location = Get-CodexMobileDotnetRoot
    $shared = Join-Path $location.Path 'shared'
    $desktop = Get-CodexMobileRuntimeVersion (Join-Path $shared 'Microsoft.WindowsDesktop.App') ($requirements['Microsoft.WindowsDesktop.App']) 'System.Windows.Forms.dll'
    $needsAspnet = $requirements.ContainsKey('Microsoft.AspNetCore.App')
    $aspnet = if ($needsAspnet) {
        Get-CodexMobileRuntimeVersion (Join-Path $shared 'Microsoft.AspNetCore.App') ($requirements['Microsoft.AspNetCore.App']) 'Microsoft.AspNetCore.Hosting.dll'
    }
    # Desktop and ASP.NET Core shared frameworks require the corresponding base runtime patch or a later patch.
    $minimumCore = @($requirements['Microsoft.NETCore.App']; $desktop; $aspnet) | Sort-Object -Descending | Select-Object -First 1
    $coreDirectory = Join-Path $shared 'Microsoft.NETCore.App'
    $core = Get-CodexMobileRuntimeVersion $coreDirectory $minimumCore 'coreclr.dll'
    $coreX64 = $core -and (Test-CodexMobileAmd64Binary (Join-Path $coreDirectory "$core\coreclr.dll"))
    $hostDirectory = Join-Path $location.Path 'host\fxr'
    $nativeHost = Get-ChildItem -LiteralPath $hostDirectory -Directory -ErrorAction SilentlyContinue |
        Where-Object Name -Match '^\d+\.\d+\.\d+$' | Sort-Object { [Version]$_.Name } -Descending | Select-Object -First 1
    $hostX64 = $nativeHost -and (Test-CodexMobileAmd64Binary (Join-Path $nativeHost.FullName 'hostfxr.dll'))
    if ($desktop -and (-not $needsAspnet -or $aspnet) -and $coreX64 -and $hostX64) { return }

    $missing = @()
    if (-not $desktop -or -not $coreX64 -or -not $hostX64) {
        $missing += '.NET Desktop Runtime 10.0 for Windows x64 (includes the base .NET Runtime)'
    }
    if ($needsAspnet -and (-not $aspnet -or -not $coreX64 -or -not $hostX64)) { $missing += 'ASP.NET Core Runtime 10.0 for Windows x64' }
    $official = 'https://dotnet.microsoft.com/en-us/download/dotnet/10.0'
    $guidance = if ($location.Source -like 'DOTNET_ROOT*') {
        "Windows will use $($location.Source) for this launch. Install the runtimes there or correct that override before reopening Setup."
    } else { 'Install the listed runtimes in the Windows x64 .NET location, then rerun Setup.' }
    throw ("Codex Mobile needs these Microsoft runtimes in $($location.Path).`n" +
        ($missing -join "`n") + "`n$official`n$guidance")
}
