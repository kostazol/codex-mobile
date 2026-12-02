$ErrorActionPreference = 'Stop'
$repository = Split-Path -Parent $PSScriptRoot
. (Join-Path $repository 'scripts/windows-installer/prerequisites.ps1')

function Assert-Runtime([bool]$Condition, [string]$Message) {
    if (-not $Condition) { throw $Message }
}

function Get-PrerequisiteFailure([string]$PayloadDirectory) {
    try { Assert-WindowsRuntimePrerequisites -PayloadDirectory $PayloadDirectory }
    catch { return $_.Exception.Message }
    throw 'Expected Setup to refuse an incomplete runtime.'
}

function Write-RuntimeFixture([string]$Root, [string]$Relative, [int]$Machine = 0x8664) {
    $file = Join-Path $Root $Relative
    [void][IO.Directory]::CreateDirectory((Split-Path -Parent $file))
    $pe = [byte[]]::new(70)
    [BitConverter]::GetBytes([uint16]0x5a4d).CopyTo($pe, 0)
    [BitConverter]::GetBytes([int]64).CopyTo($pe, 60)
    [BitConverter]::GetBytes([uint32]0x4550).CopyTo($pe, 64)
    [BitConverter]::GetBytes([uint16]$Machine).CopyTo($pe, 68)
    [IO.File]::WriteAllBytes($file, $pe)
}

$prefix = Join-Path $repository '.local\installer-runtime-test-'
$root = $prefix + [guid]::NewGuid().ToString('N')
$dotnet = Join-Path $root 'dotnet'
$override = Join-Path $root 'override'
$payload = Join-Path $root 'payload'
$oldX64 = $env:DOTNET_ROOT_X64
$oldDefault = $env:DOTNET_ROOT
try {
    $configs = @{
        'app\CodexMobileBridge' = '{"runtimeOptions":{"frameworks":[{"name":"Microsoft.NETCore.App","version":"10.0.0"},{"name":"Microsoft.WindowsDesktop.App","version":"10.0.12"}]}}'
        'app\CodexMobileBridge.Cli' = '{"runtimeOptions":{"framework":{"name":"Microsoft.NETCore.App","version":"10.0.0"}}}'
        'runtime\CodexMobile.Server' = '{"runtimeOptions":{"frameworks":[{"name":"Microsoft.NETCore.App","version":"10.0.0"},{"name":"Microsoft.AspNetCore.App","version":"10.0.0"}]}}'
        'shared-launcher\SharedDesktopLauncher' = '{"runtimeOptions":{"framework":{"name":"Microsoft.NETCore.App","version":"10.0.0"}}}'
    }
    foreach ($relative in $configs.Keys) {
        $file = Join-Path $payload ($relative + '.runtimeconfig.json')
        [void][IO.Directory]::CreateDirectory((Split-Path -Parent $file))
        [IO.File]::WriteAllText($file, $configs[$relative])
    }

    Write-RuntimeFixture $dotnet 'host\fxr\10.0.12\hostfxr.dll'
    Write-RuntimeFixture $dotnet 'shared\Microsoft.NETCore.App\10.0.12\coreclr.dll'
    Write-RuntimeFixture $dotnet 'shared\Microsoft.WindowsDesktop.App\10.0.1\System.Windows.Forms.dll'
    Write-RuntimeFixture $dotnet 'shared\Microsoft.WindowsDesktop.App\10.0.15-preview.1\System.Windows.Forms.dll'
    Write-RuntimeFixture $dotnet 'shared\Microsoft.WindowsDesktop.App\11.0.0\System.Windows.Forms.dll'
    $env:DOTNET_ROOT_X64 = $null
    $env:DOTNET_ROOT = $dotnet
    $missing = Get-PrerequisiteFailure $payload
    Assert-Runtime ($missing.Contains('.NET Desktop Runtime 10.0 for Windows x64') -and
        $missing.Contains('ASP.NET Core Runtime 10.0 for Windows x64') -and
        $missing.Contains('https://dotnet.microsoft.com/en-us/download/dotnet/10.0')) 'Missing supported runtimes did not produce actionable guidance.'

    Write-RuntimeFixture $dotnet 'shared\Microsoft.WindowsDesktop.App\10.0.12\System.Windows.Forms.dll'
    $missing = Get-PrerequisiteFailure $payload
    Assert-Runtime ($missing.Contains('ASP.NET Core Runtime 10.0 for Windows x64') -and
        -not $missing.Contains('.NET Desktop Runtime 10.0 for Windows x64')) 'Setup did not identify ASP.NET Core as the only missing runtime.'
    Write-RuntimeFixture $dotnet 'shared\Microsoft.AspNetCore.App\10.0.15\Microsoft.AspNetCore.Hosting.dll'
    $missing = Get-PrerequisiteFailure $payload
    Assert-Runtime ($missing.Contains('.NET Desktop Runtime 10.0 for Windows x64')) 'An older base runtime passed a newer framework requirement.'
    Write-RuntimeFixture $dotnet 'shared\Microsoft.NETCore.App\10.0.15\coreclr.dll'
    Assert-WindowsRuntimePrerequisites -PayloadDirectory $payload

    [void][IO.Directory]::CreateDirectory($override)
    $env:DOTNET_ROOT_X64 = $override
    $missing = Get-PrerequisiteFailure $payload
    Assert-Runtime ($missing.Contains("in $override") -and $missing.Contains('DOTNET_ROOT_X64')) 'An explicit x64 root did not take precedence.'
    $env:DOTNET_ROOT_X64 = $dotnet
    Assert-WindowsRuntimePrerequisites -PayloadDirectory $payload
    Write-RuntimeFixture $dotnet 'host\fxr\10.0.15\hostfxr.dll' 0x014c
    $missing = Get-PrerequisiteFailure $payload
    Assert-Runtime ($missing.Contains('.NET Desktop Runtime 10.0 for Windows x64')) 'An x86 host was accepted as an x64 installation.'
    Write-RuntimeFixture $dotnet 'host\fxr\10.0.15\hostfxr.dll'
    Assert-WindowsRuntimePrerequisites -PayloadDirectory $payload

    Write-Output '{"passed":true,"supportedFrameworks":true,"patchRequirements":true,"missingRuntimeGuidance":true,"apphostRootPrecedence":true,"x64Architecture":true}'
} finally {
    $env:DOTNET_ROOT_X64 = $oldX64
    $env:DOTNET_ROOT = $oldDefault
    $resolved = [IO.Path]::GetFullPath($root)
    if (-not $resolved.StartsWith($prefix, [StringComparison]::OrdinalIgnoreCase)) { throw 'Unsafe runtime fixture cleanup target.' }
    if (Test-Path -LiteralPath $resolved) { Remove-Item -LiteralPath $resolved -Recurse -Force }
}
