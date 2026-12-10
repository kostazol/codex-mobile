$ErrorActionPreference = 'Stop'
$bootstrap = Join-Path (Split-Path -Parent $PSScriptRoot) 'bootstrap\Program.cs'
$framework = Join-Path $env:SystemRoot 'Microsoft.NET\Framework64\v4.0.30319'
$temp = [IO.Path]::GetFullPath([IO.Path]::GetTempPath())
$area = Join-Path $temp ('Codex Mobile Setup UI Tests-' + [guid]::NewGuid().ToString('N'))
$payload = Join-Path $area 'payload'
$zip = Join-Path $area 'payload.zip'
$exe = Join-Path $area 'CodexMobileSetup.exe'
[void][IO.Directory]::CreateDirectory($payload)
try {
    [IO.File]::WriteAllText((Join-Path $payload 'install.ps1'), @'
param([switch]$ValidateOnly, [switch]$NonInteractive, [switch]$Update, [switch]$UpdateAppServer,
    [string]$ExpectedAppServerVersion, [switch]$PrepareAppServer, [string]$PreparedAppServerDirectory,
    [string]$ExpectedAppServerSha256, [string]$PreparationCancelEvent)
if ($ValidateOnly) { Write-Host 'Fake payload validated'; exit 0 }
if ($PrepareAppServer) {
    if (-not $NonInteractive -or $Update -or $UpdateAppServer) { exit 1 }
    [IO.File]::WriteAllText((Join-Path $PreparedAppServerDirectory 'readback.txt'),
        "$ExpectedAppServerVersion $ExpectedAppServerSha256 $PreparationCancelEvent")
    exit 0
}
[IO.File]::AppendAllText((Join-Path $PSScriptRoot 'dispatch.txt'), "dispatched`r`n")
Write-Host "NonInteractive=$NonInteractive Update=$Update UpdateAppServer=$UpdateAppServer Version=$ExpectedAppServerVersion"
exit 23
'@)
    & (Join-Path $env:SystemRoot 'System32\tar.exe') -acf $zip -C $payload install.ps1
    if ($LASTEXITCODE -ne 0) { throw 'The Setup UI fixture could not create the bundled payload.' }
    & (Join-Path $framework 'csc.exe') /nologo /target:exe /platform:x64 /warnaserror+ /codepage:65001 "/out:$exe" `
        "/r:$framework\System.IO.Compression.dll" "/r:$framework\System.IO.Compression.FileSystem.dll" `
        "/r:$framework\System.Windows.Forms.dll" "/r:$framework\System.Drawing.dll" "/resource:$zip,CodexMobileSetup.Payload.zip" $bootstrap
    if ($LASTEXITCODE -ne 0) { throw 'The Windows Framework compiler could not build the Setup bootstrap.' }

    $result = & $exe -ValidateOnly
    if ($LASTEXITCODE -ne 0 -or $result -ne 'Fake payload validated') { throw 'Setup did not preserve payload validation.' }
    $result = & $exe -NonInteractive -Update -UpdateAppServer -ExpectedAppServerVersion 0.175.0
    $expected = 'NonInteractive=True Update=True UpdateAppServer=True Version=0.175.0'
    if ($LASTEXITCODE -ne 23 -or $result -ne $expected) { throw 'Setup changed CLI arguments or replaced the CLI exit code.' }

    $prepared = Join-Path $area 'AppServer'
    $pinSha = 'a' * 64
    $cancelEvent = 'Local\CodexMobile.AppServerPrepare.'+[guid]::NewGuid().ToString('N')
    [void][IO.Directory]::CreateDirectory($prepared)
    & $exe -PrepareAppServer -NonInteractive -PreparedAppServerDirectory $prepared -PreparationCancelEvent $cancelEvent `
        -ExpectedAppServerVersion 0.175.0 -ExpectedAppServerSha256 $pinSha
    if ($LASTEXITCODE -ne 0 -or [IO.File]::ReadAllText((Join-Path $prepared 'readback.txt')) -ne "0.175.0 $pinSha $cancelEvent") {
        throw "Setup did not forward headless preparation independently of installation (exit $LASTEXITCODE)."
    }

    Add-Type -ReferencedAssemblies 'System.Windows.Forms.dll', 'System.Drawing.dll' -TypeDefinition @'
using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Windows.Forms;

public static class SetupUiFixture
{
    private const BindingFlags Instance = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;

    public static void Check(string executable, string payload, string expected)
    {
        var type = Assembly.Load(File.ReadAllBytes(executable)).GetType("Program+SetupWindow", true);
        var constructor = type.GetConstructor(Instance, null, new[] { typeof(string), typeof(string[]) }, null);
        var choice = type.GetField("choice", Instance);
        var exitCode = type.GetProperty("ExitCode", Instance);
        var dispatched = Path.Combine(payload, "dispatch.txt");
        using (var form = (Form)constructor.Invoke(new object[] { payload, new string[0] }))
        {
            form.CreateControl();
            var choices = (ComboBox)choice.GetValue(form);
            var selected = choices.SelectedItem;
            var arguments = (string[])selected.GetType().GetField("Arguments", Instance).GetValue(selected);
            var installed = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CodexMobile", "Windows");
            if (choices.SelectedIndex != 0 || (Directory.Exists(installed) ? arguments.Length != 1 || arguments[0] != "-Update" : arguments.Length != 0))
                throw new InvalidOperationException("The default screen did not select the appropriate first action.");
            form.Close();
            if ((int)exitCode.GetValue(form, null) != 1223 || File.Exists(dispatched))
                throw new InvalidOperationException("Cancelling Setup dispatched a child or reported success.");
        }

        var update = new[] { "-Update", "-UpdateAppServer", "-ExpectedAppServerVersion", "0.175.0" };
        using (var form = (Form)constructor.Invoke(new object[] { payload, update }))
        {
            if (form.Handle == IntPtr.Zero || ((ComboBox)choice.GetValue(form)).Items.Count != 1 || File.Exists(dispatched))
                throw new InvalidOperationException("Setup dispatched before confirmation or changed the requested operation.");
            type.GetMethod("Apply", Instance).Invoke(form, new object[] { null, EventArgs.Empty });
            var running = type.GetField("running", Instance);
            var clock = Stopwatch.StartNew();
            while ((bool)running.GetValue(form) && clock.Elapsed < TimeSpan.FromSeconds(12))
            {
                Application.DoEvents();
                Thread.Sleep(20);
            }
            var details = (TextBox)type.GetField("details", Instance).GetValue(form);
            if ((bool)running.GetValue(form) || (int)exitCode.GetValue(form, null) != 23 ||
                !details.Text.Contains(expected) || File.ReadAllLines(dispatched).Length != 1)
                throw new InvalidOperationException("Confirmed Setup failed to report progress and exit after exactly one child invocation.");
        }
    }
}
'@
    [SetupUiFixture]::Check($exe, $payload, $expected)
    Write-Host 'Windows Setup UI default, cancel, confirmation, progress and CLI contracts passed.'
}
finally {
    if ([IO.Path]::GetFullPath($area).StartsWith($temp, [StringComparison]::OrdinalIgnoreCase)) {
        Remove-Item -LiteralPath $area -Recurse -Force
    }
}
