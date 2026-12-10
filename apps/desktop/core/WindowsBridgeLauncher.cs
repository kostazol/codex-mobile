using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace CodexMobile.Host;

[SupportedOSPlatform("windows")]
public static class WindowsBridgeLauncher
{
    public static void Start(string settingsFile, HostSettings settings) => Start(settingsFile, settings, startBackend: false);

    private static void Start(string settingsFile, HostSettings settings, bool startBackend)
    {
        var executable = Path.Combine(AppContext.BaseDirectory, "CodexMobileBridge.exe");
        if (!File.Exists(executable)) throw new FileNotFoundException("Packaged Bridge is unavailable.");
        if (new WindowsBridgeStartup(executable, settingsFile, settings).TryRun()) return;
        StartDesktop(settingsFile, supervise: false, startBackend);
    }

    public static async Task OpenAsync(string settingsFile, HostSettings settings)
    {
        var executable = Path.Combine(AppContext.BaseDirectory, "CodexMobileBridge.exe");
        var windows = new BridgeSupervisionClient.WindowsSupervisionPlatform();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(40));
        if (await TryOpenAsync(settings, executable, windows, deadline.Token).ConfigureAwait(false)) return;

        Start(settingsFile, settings, startBackend: true);
        while (!await TryOpenAsync(settings, executable, windows, deadline.Token).ConfigureAwait(false))
            await Task.Delay(100, deadline.Token).ConfigureAwait(false);
    }

    private static async Task<bool> TryOpenAsync(HostSettings settings, string executable,
        BridgeSupervisionClient.WindowsSupervisionPlatform windows, CancellationToken ct)
    {
        var name = BridgeControlWire.PipeName(settings.StateDirectory);
        await using var probe = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        using (var connecting = CancellationTokenSource.CreateLinkedTokenSource(ct))
        {
            connecting.CancelAfter(TimeSpan.FromMilliseconds(500));
            try { await probe.ConnectAsync(connecting.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return false; }
        }

        var session = windows.CurrentSessionId;
        using var probePeer = windows.OpenPeer(probe);
        var reply = await BridgeControlClient.ExchangeAsync(probe, new("status", Guid.NewGuid().ToString("D")), ct).ConfigureAwait(false);
        if (reply.Error is not null || reply.Status is not { Schema: 1 } status ||
            status.Preview != settings.Preview || status.ProfileId != settings.ProfileId || status.HostPid <= 0 ||
            !Guid.TryParseExact(status.HostInstance, "D", out _) ||
            probePeer.Verify(status.HostPid, executable, session) != BridgeProcessVerification.Verified)
            throw new IOException("The local Bridge owner could not be verified.");

        await using var activation = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        await activation.ConnectAsync(ct).ConfigureAwait(false);
        using var activationPeer = windows.OpenPeer(activation);
        if (activationPeer.Verify(status.HostPid, executable, session) != BridgeProcessVerification.Verified)
            throw new IOException("The local Bridge owner changed.");

        // Transfer the Start menu click's foreground permission to the verified tray.
        _ = AllowSetForegroundWindow(status.HostPid);
        var opened = await BridgeControlClient.ExchangeAsync(activation,
            new("open", Guid.NewGuid().ToString("D"), status.HostInstance), ct).ConfigureAwait(false);
        if (opened.Error is not null || opened.Status?.HostInstance != status.HostInstance)
            throw new IOException("The Bridge window could not open.");
        return true;
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AllowSetForegroundWindow(int processId);

    public static void StartDesktop(string settingsFile, bool supervise = false) => StartDesktop(settingsFile, supervise, startBackend: false);

    private static void StartDesktop(string settingsFile, bool supervise, bool startBackend)
    {
        var executable = Path.Combine(AppContext.BaseDirectory, "CodexMobileBridge.exe");
        if (!File.Exists(executable)) throw new FileNotFoundException("Packaged Bridge is unavailable.");
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                // The desktop Shell broker creates the host outside the caller's
                // kill-on-close job. Process.Start(UseShellExecute) does not do this.
                dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application", true)!)!;
                dynamic windows = shell.Windows();
                object location = 0, root = 0; int window = 0;
                dynamic desktop = windows.FindWindowSW(ref location, ref root, 8, ref window, 1);
                var absoluteSettings = Path.GetFullPath(settingsFile);
                if (absoluteSettings.Contains('"') || absoluteSettings.Any(char.IsControl)) throw new InvalidOperationException("Invalid Bridge settings path.");
                var mode = supervise ? "--supervise " : startBackend ? "" : "--controlled ";
                desktop.Document.Application.ShellExecute(executable,
                    "--background " + mode + "--settings \"" + absoluteSettings + "\"", Path.GetDirectoryName(executable), "open", 0);
            }
            catch (Exception error) { failure = error; }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        if (!thread.Join(TimeSpan.FromSeconds(10))) throw new IOException("Desktop Shell launch outcome is unconfirmed.");
        if (failure is not null) throw new IOException("Desktop Shell could not launch Bridge.", failure);
    }
}
