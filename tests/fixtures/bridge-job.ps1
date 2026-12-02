param(
    [Parameter(Mandatory=$true)][string]$NodePath,
    [Parameter(Mandatory=$true)][string]$WorkerPath,
    [Parameter(Mandatory=$true)][string]$CliPath,
    [Parameter(Mandatory=$true)][string]$SettingsPath,
    [Parameter(Mandatory=$true)][ValidateSet('legacy','cli')][string]$Mode,
    [Parameter(Mandatory=$true)][string]$ReceiptPath
)
$ErrorActionPreference = 'Stop'
Add-Type @'
using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
public sealed class BridgeTestJob : IDisposable {
    [StructLayout(LayoutKind.Sequential)] struct BasicLimits {
        public long ProcessTime, JobTime; public uint Flags;
        public UIntPtr MinWorkingSet, MaxWorkingSet; public uint ActiveProcesses;
        public UIntPtr Affinity; public uint Priority, Scheduling;
    }
    [StructLayout(LayoutKind.Sequential)] struct IoCounters {
        public ulong ReadOperations, WriteOperations, OtherOperations, ReadBytes, WriteBytes, OtherBytes;
    }
    [StructLayout(LayoutKind.Sequential)] struct ExtendedLimits {
        public BasicLimits Basic; public IoCounters Io;
        public UIntPtr ProcessMemory, JobMemory, PeakProcessMemory, PeakJobMemory;
    }
    [StructLayout(LayoutKind.Sequential, CharSet=CharSet.Unicode)] struct StartupInfo {
        public uint Size; public string Reserved, Desktop, Title;
        public uint X, Y, Width, Height, XChars, YChars, Fill, Flags;
        public ushort Show, ReservedSize; public IntPtr ReservedBytes, Input, Output, Error;
    }
    [StructLayout(LayoutKind.Sequential)] struct ProcessInfo {
        public IntPtr Process, Thread; public uint ProcessId, ThreadId;
    }
    [DllImport("kernel32.dll", SetLastError=true)] static extern IntPtr CreateJobObject(IntPtr attributes, string name);
    [DllImport("kernel32.dll", SetLastError=true)] static extern bool SetInformationJobObject(IntPtr job, int kind, ref ExtendedLimits limits, uint size);
    [DllImport("kernel32.dll", SetLastError=true, CharSet=CharSet.Unicode)] static extern bool CreateProcess(string app, StringBuilder command, IntPtr processAttributes, IntPtr threadAttributes, bool inherit, uint flags, IntPtr environment, string directory, ref StartupInfo startup, out ProcessInfo process);
    [DllImport("kernel32.dll", SetLastError=true)] static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);
    [DllImport("kernel32.dll", SetLastError=true)] static extern uint ResumeThread(IntPtr thread);
    [DllImport("kernel32.dll", SetLastError=true)] static extern IntPtr OpenProcess(uint access, bool inherit, int id);
    [DllImport("kernel32.dll", SetLastError=true)] static extern bool IsProcessInJob(IntPtr process, IntPtr job, out bool inside);
    [DllImport("kernel32.dll")] static extern bool TerminateProcess(IntPtr process, uint exit);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr handle);
    IntPtr job;
    public BridgeTestJob() {
        job = CreateJobObject(IntPtr.Zero, null);
        if (job == IntPtr.Zero) throw new Win32Exception();
        var limits = new ExtendedLimits(); limits.Basic.Flags = 0x2000;
        if (!SetInformationJobObject(job, 9, ref limits, (uint)Marshal.SizeOf(limits))) { Dispose(); throw new Win32Exception(); }
    }
    public void Start(string app, string command, string directory) {
        var startup = new StartupInfo(); startup.Size = (uint)Marshal.SizeOf(startup);
        ProcessInfo process;
        if (!CreateProcess(app, new StringBuilder(command), IntPtr.Zero, IntPtr.Zero, false, 0x08000004, IntPtr.Zero, directory, ref startup, out process)) throw new Win32Exception();
        try {
            if (!AssignProcessToJobObject(job, process.Process)) throw new Win32Exception();
            if (ResumeThread(process.Thread) == uint.MaxValue) throw new Win32Exception();
        } catch { TerminateProcess(process.Process, 1); throw; }
        finally { CloseHandle(process.Thread); CloseHandle(process.Process); }
    }
    public bool Contains(int id) {
        var process = OpenProcess(0x1000, false, id);
        if (process == IntPtr.Zero) throw new Win32Exception();
        try { bool inside; if (!IsProcessInJob(process, job, out inside)) throw new Win32Exception(); return inside; }
        finally { CloseHandle(process); }
    }
    public void Dispose() { if (job != IntPtr.Zero) { CloseHandle(job); job = IntPtr.Zero; } }
}
'@
function Quote-Argument([string]$Value) {
    if ($Value.Contains('"') -or $Value -match '[\x00-\x1f]') { throw 'Invalid synthetic process argument.' }
    return '"' + $Value + '"'
}
$job = New-Object BridgeTestJob
try {
    $arguments = @($NodePath, $WorkerPath, $CliPath, $SettingsPath, $Mode, $ReceiptPath)
    $command = ($arguments | ForEach-Object { Quote-Argument $_ }) -join ' '
    $job.Start($NodePath, $command, (Split-Path -Parent $ReceiptPath))
    $deadline = [datetime]::UtcNow.AddSeconds(22)
    while (!(Test-Path -LiteralPath $ReceiptPath)) {
        if ([datetime]::UtcNow -gt $deadline) { throw 'Synthetic launcher did not publish a result.' }
        Start-Sleep -Milliseconds 50
    }
    $receipt = Get-Content -LiteralPath $ReceiptPath -Raw | ConvertFrom-Json
    if ($receipt.exitCode -ne 0 -or $receipt.reply.error) { throw 'Synthetic CLI bootstrap failed.' }
    $hostId = [int]$receipt.reply.status.hostPid
    $inherited = $job.Contains($hostId)
    $job.Dispose()
    Start-Sleep -Milliseconds 600
    $alive = $null -ne (Get-Process -Id $hostId -ErrorAction SilentlyContinue)
    [pscustomobject]@{ inheritedLauncherJob=$inherited; aliveAfterLauncherExit=$alive } | ConvertTo-Json -Compress
} finally { $job.Dispose() }
