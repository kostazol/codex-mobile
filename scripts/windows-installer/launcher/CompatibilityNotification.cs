using System.Runtime.InteropServices;
using Timer = System.Windows.Forms.Timer;

internal static class CompatibilityNotification
{
    internal const string Title = "Codex Desktop — общий App Server";

    internal static void Post(string message)
    {
        // The launcher keeps serving the gateway while the shell shows its notice.
        try
        {
            var worker = new Thread(() => Show(message)) { IsBackground = true };
            worker.SetApartmentState(ApartmentState.STA);
            worker.Start();
        }
        catch (Exception error) when (error is InvalidOperationException or ExternalException) { }
    }

    private static void Show(string message)
    {
        try
        {
            using var context = new ApplicationContext();
            using var icon = new NotifyIcon { Icon = SystemIcons.Warning, Text = Title, Visible = true };
            using var lifetime = new Timer { Interval = 12_000 };
            lifetime.Tick += (_, _) => context.ExitThread();
            icon.BalloonTipClosed += (_, _) => context.ExitThread();
            icon.ShowBalloonTip(8_000, Title, message, ToolTipIcon.Warning);
            lifetime.Start();
            Application.Run(context);
        }
        catch (Exception error) when (error is InvalidOperationException or ExternalException)
        {
            // A notification failure is advisory. The warning still appears in the launch status.
        }
    }
}
