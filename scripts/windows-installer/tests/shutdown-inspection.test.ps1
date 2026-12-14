$ErrorActionPreference = 'Stop'
$installer = Split-Path -Parent $PSScriptRoot
. (Join-Path $installer 'shutdown.ps1')

$framework = Join-Path $env:SystemRoot 'Microsoft.NET\Framework64\v4.0.30319'
$temp = [IO.Path]::GetFullPath([IO.Path]::GetTempPath())
$payload = Join-Path $temp ('Codex Mobile shutdown test-' + [guid]::NewGuid().ToString('N'))
$inspectorFolder = Join-Path $payload 'setup-inspector'
$inspector = Join-Path $inspectorFolder 'CodexMobileSetupInspector.exe'
$launcherFolder = Join-Path $payload 'installed copy\shared-launcher'
[void][IO.Directory]::CreateDirectory($inspectorFolder)
try {
    $fixture = Join-Path $payload 'Fixture.cs'
    [IO.File]::WriteAllText($fixture, @'
using System;
using System.IO;

internal static class Fixture
{
    public static int Main(string[] args)
    {
        string directory = AppDomain.CurrentDomain.BaseDirectory;
        if (File.Exists(Path.Combine(directory, "refuse")))
        {
            Console.Error.WriteLine("The verified desktop has active work.");
            return 1;
        }
        if (File.Exists(Path.Combine(directory, "silent-failure"))) return 7;
        File.WriteAllLines(Path.Combine(directory, "arguments.txt"), args);
        return 0;
    }
}
'@)
    & (Join-Path $framework 'csc.exe') /nologo /target:winexe /platform:x64 /warnaserror+ "/out:$inspector" $fixture
    if ($LASTEXITCODE -ne 0) { throw 'The Windows GUI helper fixture could not be built.' }

    function Test-SetupManagedDaemonStarting { return $false }
    if (-not (Test-SetupAppServerStopped -PayloadDirectory $payload)) {
        throw 'Setup treated a successful stopped-server check as a failure.'
    }

    Close-SetupUpdateBlockers -PayloadDirectory $payload -AppServerUpdate -AppServerStopped
    $received = Get-Content -LiteralPath (Join-Path $inspectorFolder 'arguments.txt')
    $expected = @('--close-update-blockers', (Join-Path $launcherFolder 'launcher.json'), 'app-server', 'stopped', 'none', '-')
    if (($received -join "`n") -cne ($expected -join "`n")) { throw 'Setup changed the launched helper arguments.' }

    Assert-SetupDesktopPreflight -PayloadDirectory $payload
    $received = Get-Content -LiteralPath (Join-Path $inspectorFolder 'arguments.txt')
    $expected = @('--preflight', (Join-Path $launcherFolder 'launcher.json'))
    if (($received -join '|') -cne ($expected -join '|')) { throw 'Setup did not pass the installed launcher configuration to preflight.' }

    [IO.File]::WriteAllText((Join-Path $inspectorFolder 'refuse'), '')
    $failure = $null
    try { Close-SetupUpdateBlockers -PayloadDirectory $payload -AppServerUpdate }
    catch { $failure = $_.Exception.Message }
    if ($failure -cne 'The verified desktop has active work.') { throw 'Setup did not preserve the helper refusal.' }
    [IO.File]::Delete((Join-Path $inspectorFolder 'refuse'))

    [IO.File]::WriteAllText((Join-Path $inspectorFolder 'silent-failure'), '')
    $failure = $null
    try { Close-SetupUpdateBlockers -PayloadDirectory $payload -AppServerUpdate }
    catch { $failure = $_.Exception.Message }
    if ($failure -cnotmatch 'exited with code 7\b') { throw 'Setup did not report the silent helper failure code.' }
    Write-Host 'Windows Setup read the GUI helper exit code and its exact refusal.'
}
finally {
    if ([IO.Path]::GetFullPath($payload).StartsWith($temp, [StringComparison]::OrdinalIgnoreCase)) {
        Remove-Item -LiteralPath $payload -Recurse -Force
    }
}
