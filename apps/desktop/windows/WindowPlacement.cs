using System.Text.Json;
using CodexMobile.Host;

namespace CodexMobile.Bridge;

// Coordinates are relative to the monitor's working area in 96-DPI units.
internal sealed record WindowPlacement(string Monitor, int X, int Y, int Width, int Height, bool Maximized)
{
    internal static WindowPlacement? Load(string path)
    {
        try
        {
            using var stream = File.OpenRead(path);
            if (stream.Length is > 0 and <= 4096 &&
                JsonSerializer.Deserialize<WindowPlacement>(stream) is
                { Monitor.Length: < 128, Width: > 0 and < 65536, Height: > 0 and < 65536,
                    X: > -65536 and < 65536, Y: > -65536 and < 65536 } value) return value;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
        return null;
    }

    internal void Save(string path)
    {
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        bool created = false;
        try
        {
            for (var directory = new FileInfo(path).Directory; directory is not null; directory = directory.Parent)
                if (directory.Attributes.HasFlag(FileAttributes.ReparsePoint)) return;
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                created = true;
                JsonSerializer.Serialize(stream, this);
            }
            File.Move(temp, path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            // A read-only installation must still be able to hide and quit.
            if (created)
                try { File.Delete(temp); } catch (Exception cleanup) when (cleanup is IOException or UnauthorizedAccessException) { }
        }
    }

    internal static Rectangle Fit(Rectangle area, Rectangle window, Size minimum)
    {
        int width = Math.Clamp(window.Width, Math.Min(area.Width, minimum.Width), area.Width);
        int height = Math.Clamp(window.Height, Math.Min(area.Height, minimum.Height), area.Height);
        return new Rectangle(Math.Clamp(window.X, area.Left, area.Right - width),
            Math.Clamp(window.Y, area.Top, area.Bottom - height), width, height);
    }
}

internal sealed partial class StatusWindow
{
    private WindowPlacement? saved;
    private string? placementFile;
    private bool maximized;
    private bool opened;

    private void PreparePlacement(HostSettings settings)
    {
        if (!settings.Preview)
        {
            placementFile = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(settingsFile))!, "bridge.window.json");
            saved = WindowPlacement.Load(placementFile);
        }
        StartPosition = FormStartPosition.Manual;
        var screen = Screen.AllScreens.FirstOrDefault(s => s.DeviceName == saved?.Monitor) ?? Screen.FromPoint(Cursor.Position);
        Location = screen.WorkingArea.Location;
        ClientSize = new Size(960, 640);
    }

    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        var area = Screen.FromControl(this).WorkingArea;
        UpdateMinimumSize(area);
        var preferred = SizeFromClientSize(LogicalToDeviceUnits(new Size(960, 640)));
        var initial = saved is { } p
            ? new Rectangle(area.X + P(p.X), area.Y + P(p.Y), P(p.Width), P(p.Height))
            : new Rectangle(area.X + (area.Width - preferred.Width) / 2, area.Y + (area.Height - preferred.Height) / 2,
                preferred.Width, preferred.Height);
        Bounds = WindowPlacement.Fit(area, initial, MinimumSize);
        opened = true;
        if (saved?.Maximized == true) WindowState = FormWindowState.Maximized;
        PerformLayout();
    }

    private void UpdateMinimumSize(Rectangle area)
    {
        var min = SizeFromClientSize(LogicalToDeviceUnits(new Size(445, 392)));
        MinimumSize = new Size(Math.Min(area.Width, min.Width), Math.Min(area.Height, min.Height));
    }

    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        base.OnDpiChanged(e);
        var area = Screen.FromRectangle(e.SuggestedRectangle).WorkingArea;
        UpdateMinimumSize(area);
        if (WindowState == FormWindowState.Normal) Bounds = WindowPlacement.Fit(area, Bounds, MinimumSize);
        PerformLayout();
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        if (opened && WindowState != FormWindowState.Minimized)
            maximized = WindowState == FormWindowState.Maximized;
    }

    private void SavePlacement()
    {
        if (!opened || placementFile is null || IsDisposed) return;
        var bounds = WindowState == FormWindowState.Normal ? Bounds : RestoreBounds;
        if (bounds.IsEmpty) return;
        var screen = Screen.FromRectangle(bounds);
        int Logical(int pixels) => (int)Math.Round(pixels * 96d / DeviceDpi);
        var placement = new WindowPlacement(screen.DeviceName, Logical(bounds.X - screen.WorkingArea.X),
            Logical(bounds.Y - screen.WorkingArea.Y), Logical(bounds.Width), Logical(bounds.Height), maximized);
        if (placement == saved) return;
        placement.Save(placementFile);
        saved = placement;
    }

    public void Reopen()
    {
        if (WindowState == FormWindowState.Minimized) WindowState = maximized ? FormWindowState.Maximized : FormWindowState.Normal;
        Show();
        if (WindowState == FormWindowState.Normal)
        {
            var area = Screen.FromControl(this).WorkingArea;
            UpdateMinimumSize(area);
            Bounds = WindowPlacement.Fit(area, Bounds, MinimumSize);
        }
        Activate();
    }
}
