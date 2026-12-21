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
if ($ExpectedAppServerSha256 -eq 'success') { exit 0 }
if ($ExpectedAppServerSha256 -eq 'fixture') { [Console]::Error.WriteLine('Synthetic shutdown refusal') }
if ($ExpectedAppServerSha256 -eq 'flood') {
    $line = 'x' * 5000
    for ($i = 0; $i -lt 270; $i++) { Write-Host $line }
    Write-Host 'Synthetic terminal detail after long output'
}
exit 23
'@)
    & (Join-Path $env:SystemRoot 'System32\tar.exe') -acf $zip -C $payload install.ps1
    if ($LASTEXITCODE -ne 0) { throw 'The Setup UI fixture could not create the bundled payload.' }
    & (Join-Path $framework 'csc.exe') /nologo /target:exe /platform:x64 /warnaserror+ /codepage:65001 "/out:$exe" `
        "/r:$framework\System.IO.Compression.dll" "/r:$framework\System.IO.Compression.FileSystem.dll" `
        "/r:$framework\System.Windows.Forms.dll" "/r:$framework\System.Drawing.dll" "/resource:$zip,CodexMobileSetup.Payload.zip" $bootstrap
    if ($LASTEXITCODE -ne 0) { throw 'The Windows Framework compiler could not build the Setup bootstrap.' }

    $probeSource = Join-Path $area 'SetupConsoleProbe.cs'
    $probe = Join-Path $area 'SetupConsoleProbe.exe'
    [IO.File]::WriteAllText($probeSource, @'
using System;
using System.Runtime.InteropServices;

internal static class SetupConsoleProbe
{
    [DllImport("kernel32.dll")]
    private static extern IntPtr GetConsoleWindow();

    public static int Main() { return GetConsoleWindow() == IntPtr.Zero ? 0 : 1; }
}
'@)
    & (Join-Path $framework 'csc.exe') /nologo /target:exe /platform:x64 /warnaserror+ "/out:$probe" $probeSource
    if ($LASTEXITCODE -ne 0) { throw 'The Windows Framework compiler could not build the Setup console probe.' }
    $launch = [Diagnostics.ProcessStartInfo]::new($probe, '-ShowUpdateUi -Update')
    $launch.UseShellExecute = $false
    $launch.CreateNoWindow = $true
    $process = [Diagnostics.Process]::Start($launch)
    try {
        if (-not $process.WaitForExit(5000) -or $process.ExitCode -ne 0) {
            throw 'The Bridge launch flags allocated a console for the Setup executable.'
        }
    }
    finally { $process.Dispose() }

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
        var constructor = type.GetConstructor(Instance, null, new[] { typeof(string), typeof(string[]), typeof(string) }, null);
        var choice = type.GetField("choice", Instance);
        var exitCode = type.GetProperty("ExitCode", Instance);
        var dispatched = Path.Combine(payload, "dispatch.txt");
        var logs = Path.Combine(Path.GetDirectoryName(payload), "logs");
        using (var form = (Form)constructor.Invoke(new object[] { payload, new string[0], logs }))
        {
            form.CreateControl();
            var choices = (ComboBox)choice.GetValue(form);
            var selected = choices.SelectedItem;
            var arguments = (string[])selected.GetType().GetField("Arguments", Instance).GetValue(selected);
            var installed = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CodexMobile", "Windows");
            if (choices.SelectedIndex != 0 || (Directory.Exists(installed) ? arguments.Length != 1 || arguments[0] != "-Update" : arguments.Length != 0))
                throw new InvalidOperationException("The default screen did not select the appropriate first action.");
            form.Close();
            if ((int)exitCode.GetValue(form, null) != 1223 || File.Exists(dispatched) || Directory.Exists(logs))
                throw new InvalidOperationException("Cancelling Setup dispatched a child, created a log or reported success.");
        }

        var choicesMethod = type.GetMethod("Choices", BindingFlags.Static | BindingFlags.NonPublic);
        var installedFixture = Path.Combine(Path.GetDirectoryName(payload), "installed");
        var homeFixture = Path.Combine(Path.GetDirectoryName(payload), "native");
        var pin = Path.Combine(payload, "app", "app-server-compatibility.json");
        Directory.CreateDirectory(Path.GetDirectoryName(pin));
        File.WriteAllText(pin, "{}");
        var firstInstall = (Array)choicesMethod.Invoke(null, new object[] { payload, new string[0], installedFixture, homeFixture });
        if (firstInstall.Length != 1 || string.Join(" ", ActionArguments(firstInstall.GetValue(0))) != "-UpdateAppServer")
            throw new InvalidOperationException("Fresh Setup did not offer to install the missing App Server prerequisite.");
        var selection = Path.Combine(homeFixture, "packages", "app-server-daemon", "current", "bin", "codex.exe");
        Directory.CreateDirectory(Path.GetDirectoryName(selection));
        File.WriteAllText(selection, "installed native executable");
        firstInstall = (Array)choicesMethod.Invoke(null, new object[] { payload, new string[0], installedFixture, homeFixture });
        if (firstInstall.Length != 1 || ActionArguments(firstInstall.GetValue(0)).Length != 0)
            throw new InvalidOperationException("Fresh Setup offered to replace an already installed App Server.");
        Directory.CreateDirectory(installedFixture);
        var installedActions = (Array)choicesMethod.Invoke(null, new object[] { payload, new string[0], installedFixture, homeFixture });
        if (installedActions.Length != 3 || string.Join(" ", ActionArguments(installedActions.GetValue(0))) != "-Update" ||
            ActionArguments(installedActions.GetValue(1)).Length != 0 || ActionArguments(installedActions.GetValue(2)).Length != 0)
            throw new InvalidOperationException("Existing Setup offered an App Server replacement operation.");
        var expectedUpdateName = installedActions.GetValue(0).ToString();
        var paired = (Array)choicesMethod.Invoke(null, new object[] { payload, new[] { "-Update", "-UpdateAppServer" }, installedFixture, homeFixture });
        if (paired.Length != 1 || paired.GetValue(0).ToString() != expectedUpdateName)
            throw new InvalidOperationException("Legacy paired launcher flags offered an App Server update.");

        var update = new[] { "-Update", "-UpdateAppServer", "-ExpectedAppServerVersion", "0.175.0", "-ExpectedAppServerSha256", "fixture" };
        string logPath;
        using (var form = (Form)constructor.Invoke(new object[] { payload, update, logs }))
        {
            ShowWithoutTopLevelWindow(form);
            if (form.Handle == IntPtr.Zero || ((ComboBox)choice.GetValue(form)).Items.Count != 1 || File.Exists(dispatched) || Directory.Exists(logs))
                throw new InvalidOperationException("Setup dispatched before confirmation or changed the requested operation.");
            var details = Confirm(type, form, expectedExitCode: 23, checkDisclosure: true);
            logPath = (string)type.GetField("logPath", Instance).GetValue(form);
            if (!details.Contains(expected) || !details.Contains("Synthetic shutdown refusal") ||
                logPath == null || !details.Contains(logPath) || File.ReadAllLines(dispatched).Length != 1)
                throw new InvalidOperationException("Confirmed Setup failed to report progress, refusal or the saved log after exactly one child invocation.");
        }
        var log = File.ReadAllText(logPath);
        if (Path.GetDirectoryName(logPath) != logs || Directory.GetFiles(logs, "setup-*.log").Length != 1 ||
            !log.Contains("[setup] Setup version") || !log.Contains("[setup] Operation:") ||
            !log.Contains("[stdout] " + expected) || !log.Contains("[stderr] Synthetic shutdown refusal") ||
            !log.Contains("[setup] Exit code: 23"))
            throw new InvalidOperationException("The persisted report did not retain the selected Setup operation, child output and result.");

        update[update.Length - 1] = "flood";
        using (var form = (Form)constructor.Invoke(new object[] { payload, update, logs }))
        {
            ShowWithoutTopLevelWindow(form);
            if (form.Handle == IntPtr.Zero) throw new InvalidOperationException("Setup did not create its diagnostics window.");
            var details = Confirm(type, form, expectedExitCode: 23);
            var nextLogPath = (string)type.GetField("logPath", Instance).GetValue(form);
            var terminal = "Synthetic terminal detail after long output";
            log = File.ReadAllText(nextLogPath);
            if (nextLogPath == logPath || Directory.GetFiles(logs, "setup-*.log").Length != 2 ||
                log.Length > 1200000 || details.Length > 200000 ||
                !details.Contains(terminal) || !log.Contains("[stdout] " + terminal) || !log.Contains("[setup] Exit code: 23"))
                throw new InvalidOperationException("Setup did not retain the terminal reason and exit code inside its output limits.");
        }

        update[update.Length - 1] = "fixture";
        var unavailable = Path.Combine(Path.GetDirectoryName(payload), "log-path-is-a-file");
        File.WriteAllText(unavailable, "retained");
        using (var form = (Form)constructor.Invoke(new object[] { payload, update, unavailable }))
        {
            ShowWithoutTopLevelWindow(form);
            if (form.Handle == IntPtr.Zero || !Confirm(type, form, expectedExitCode: 23).Contains("Synthetic shutdown refusal") ||
                type.GetField("logPath", Instance).GetValue(form) != null || File.ReadAllText(unavailable) != "retained")
                throw new InvalidOperationException("An unavailable log directory changed the installer result or its diagnostic output.");
        }

        update[update.Length - 1] = "success";
        using (var form = (Form)constructor.Invoke(new object[] { payload, update, logs }))
        {
            ShowWithoutTopLevelWindow(form);
            if (!Confirm(type, form, expectedExitCode: 0).Contains(expected))
                throw new InvalidOperationException("Successful Setup discarded output while diagnostics were collapsed.");
        }
    }

    private static string[] ActionArguments(object action)
    {
        return (string[])action.GetType().GetField("Arguments", Instance).GetValue(action);
    }

    private static void ShowWithoutTopLevelWindow(Form form)
    {
        form.TopLevel = false;
        form.ShowInTaskbar = false;
        form.Show();
    }

    private static string Confirm(Type type, Form form, int expectedExitCode, bool checkDisclosure = false)
    {
        var details = (TextBox)type.GetField("details", Instance).GetValue(form);
        var openLog = (Button)type.GetField("openLog", Instance).GetValue(form);
        var apply = (Button)type.GetField("apply", Instance).GetValue(form);
        var notice = (Label)type.GetField("notice", Instance).GetValue(form);
        var running = type.GetField("running", Instance);
        if (details.Visible || openLog.Visible || !apply.CanSelect || form.AcceptButton != apply || !notice.Visible)
            throw new InvalidOperationException("Setup must show its confirmation with diagnostics collapsed.");
        var confirmation = notice.Text;
        var toggleField = type.GetField("toggleDetails", Instance);
        var toggle = toggleField == null ? null : (Button)toggleField.GetValue(form);
        string progress;
        try
        {
            apply.PerformClick();
            if (!(bool)running.GetValue(form) || details.Visible || openLog.Visible || !notice.Visible || notice.Text == confirmation)
                throw new InvalidOperationException("Setup must show progress with diagnostics collapsed by default.");
            if (toggle == null || !toggle.CanSelect || !toggle.TabStop)
                throw new InvalidOperationException("Setup diagnostics must be reachable by keyboard during installation.");
            if (checkDisclosure)
                CheckDisclosure(form, toggle, details, openLog, hasSavedLog: false);
            progress = notice.Text;
        }
        finally
        {
            var clock = Stopwatch.StartNew();
            while ((bool)running.GetValue(form) && clock.Elapsed < TimeSpan.FromSeconds(12))
            {
                Application.DoEvents();
                Thread.Sleep(20);
            }
        }
        if ((bool)running.GetValue(form) || (int)type.GetProperty("ExitCode", Instance).GetValue(form, null) != expectedExitCode)
            throw new InvalidOperationException("Setup failed to return the installer exit code.");
        var close = (Button)type.GetField("close", Instance).GetValue(form);
        if (!notice.Visible || string.IsNullOrWhiteSpace(notice.Text) || notice.Text == progress ||
            notice.Text.Contains("Synthetic shutdown refusal") || details.Visible || openLog.Visible ||
            !close.CanSelect || form.AcceptButton != close || !toggle.CanSelect)
            throw new InvalidOperationException("The Setup result must remain readable and diagnostics must stay collapsed.");

        if (checkDisclosure)
            CheckDisclosure(form, toggle, details, openLog, hasSavedLog: true);
        return details.Text;
    }

    private static void CheckDisclosure(Form form, Button toggle, TextBox details, Button openLog, bool hasSavedLog)
    {
        var collapsedHeight = form.ClientSize.Height;
        var collapsedLabel = toggle.Text;
        var capturedOutput = details.Text;
        toggle.PerformClick();
        if (!details.Visible || !details.ReadOnly || openLog.Visible != hasSavedLog ||
            form.ClientSize.Height <= collapsedHeight || toggle.Text == collapsedLabel || details.Text != capturedOutput)
            throw new InvalidOperationException("Opening Setup diagnostics must reveal the captured text and the saved log action when available.");
        toggle.PerformClick();
        if (details.Visible || openLog.Visible || form.ClientSize.Height > collapsedHeight || toggle.Text != collapsedLabel || details.Text != capturedOutput)
            throw new InvalidOperationException("Closing Setup diagnostics must restore a compact view and preserve the captured output.");
    }
}
'@
    [SetupUiFixture]::Check($exe, $payload, $expected)
    Write-Host 'Windows Setup UI default, cancel, confirmation, progress, diagnostics and CLI contracts passed.'
}
finally {
    if ([IO.Path]::GetFullPath($area).StartsWith($temp, [StringComparison]::OrdinalIgnoreCase)) {
        Remove-Item -LiteralPath $area -Recurse -Force
    }
}
