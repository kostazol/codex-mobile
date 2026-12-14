using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;

internal sealed record DesktopOwner(int Id, DateTime StartedAtUtc, int SessionId, int ParentId);

internal static class DesktopRestartManager
{
    private const int MoreData = 234;

    internal static DesktopOwner[] FindOwnerCandidates(IReadOnlyDictionary<int, DesktopOwner> processes,
        Func<DesktopOwner, bool>? inScope = null) =>
        processes.Values.Where(owner => !processes.TryGetValue(owner.ParentId, out var parent) || parent.StartedAtUtc > owner.StartedAtUtc)
            .Where(owner => inScope is null || inScope(owner))
            .Take(2).ToArray();

    internal static void Shutdown(int processId, DateTime startedAtUtc, int sessionId)
    {
        var creation = startedAtUtc.ToFileTimeUtc();
        var target = new UniqueProcess
        {
            Id = (uint)processId,
            Created = new() { dwLowDateTime = unchecked((int)creation), dwHighDateTime = (int)(creation >> 32) }
        };
        Check(RmStartSession(out var session, 0, new StringBuilder(33)));
        try
        {
            Check(RmRegisterResources(session, 0, null, 1, [target], 0, null));
            uint supplied = 0, reboot = 0;
            var result = RmGetList(session, out var required, ref supplied, null, ref reboot);
            if (result != MoreData) Check(result);
            if (required != 1 || reboot != 0) throw Unverified();
            var apps = new ProcessInfo[1];
            supplied = 1;
            Check(RmGetList(session, out required, ref supplied, apps, ref reboot));
            var app = apps[0];
            if (required != 1 || supplied != 1 || reboot != 0 || app.SessionId != (uint)sessionId ||
                app.Process.Id != target.Id || !app.Process.Created.Equals(target.Created)) throw Unverified();

            // Windows can ask the app to save and close. A refusal must never escalate to a force shutdown.
            Check(RmShutdown(session, 0, IntPtr.Zero));
        }
        finally { _ = RmEndSession(session); }
    }

    private static void Check(int error)
    {
        if (error != 0) throw new Win32Exception(error);
    }

    private static InvalidOperationException Unverified() => new("Restart Manager could not verify the exact Desktop process.");

    [StructLayout(LayoutKind.Sequential)]
    private struct UniqueProcess
    {
        public uint Id;
        public System.Runtime.InteropServices.ComTypes.FILETIME Created;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ProcessInfo
    {
        public UniqueProcess Process;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string AppName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string ServiceName;
        public uint AppType;
        public uint AppStatus;
        public uint SessionId;
        [MarshalAs(UnmanagedType.Bool)] public bool Restartable;
    }

    [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int RmStartSession(out uint session, int flags, StringBuilder key);

    [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int RmRegisterResources(uint session, uint fileCount, string[]? files, uint appCount,
        [In] UniqueProcess[] apps, uint serviceCount, string[]? services);

    [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int RmGetList(uint session, out uint required, ref uint supplied, [In, Out] ProcessInfo[]? apps, ref uint reboot);

    [DllImport("rstrtmgr.dll", ExactSpelling = true)]
    private static extern int RmShutdown(uint session, int flags, IntPtr statusCallback);

    [DllImport("rstrtmgr.dll", ExactSpelling = true)]
    private static extern int RmEndSession(uint session);
}
