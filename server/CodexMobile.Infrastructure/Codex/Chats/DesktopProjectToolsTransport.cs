using System.IO.Pipes;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using CodexMobile.Core;
using Microsoft.Win32.SafeHandles;

namespace CodexMobile.Infrastructure.Codex.Chats;

internal sealed record SharedDesktopProjectOwner(int ProcessId, DateTime StartedAtUtc, int SessionId);

internal interface IDesktopProjectEndpointSource
{
    // Null means that this profile does not use the installed shared launcher.
    SharedDesktopProjectOwner? ReadSharedOwner();
    string[] Discover();
    Task<Stream> ConnectAsync(string name, CancellationToken ct);
    int ServerProcessId(Stream stream);
}

/// <summary>Current-user Desktop endpoint selection. No request is sent during discovery.</summary>
public sealed class DesktopProjectToolsTransport : IDesktopIpcTransportFactory
{
    internal const int MaximumEndpoints = 8;
    private readonly IDesktopProjectEndpointSource endpoints;
    private readonly bool shared;
    private sealed record HistoryOwner(SharedDesktopProjectOwner? Value);
    private readonly HistoryOwner? historyOwner;
    private readonly ConditionalWeakTable<Stream, SharedDesktopProjectOwner> owners = new();

    public DesktopProjectToolsTransport(string codexHome, bool requireSharedDesktopOwner = false)
        : this(new WindowsDesktopProjectEndpointSource(codexHome), requireSharedDesktopOwner) { }

    internal DesktopProjectToolsTransport(IDesktopProjectEndpointSource endpoints, bool requireSharedDesktopOwner)
    { this.endpoints = endpoints; shared = requireSharedDesktopOwner; }

    private DesktopProjectToolsTransport(IDesktopProjectEndpointSource endpoints, HistoryOwner owner)
        : this(endpoints, true) => historyOwner = owner;

    // All pages must belong to one Desktop instance. Each pipe still verifies
    // its live server and launcher receipt before writing and after reading.
    internal DesktopProjectToolsTransport ForHistory() =>
        shared ? new(endpoints, new HistoryOwner(endpoints.ReadSharedOwner())) : this;
    internal bool HasPinnedHistoryOwner => historyOwner?.Value is not null;

    internal static ApiFault Unavailable() =>
        new(503, "desktop_projects_unavailable", "Could not verify the current local Codex Desktop endpoint for project synchronization.", true);

    public async Task<Stream> ConnectAsync(CancellationToken ct)
    {
        Stream? selected = null;
        try
        {
            var owner = historyOwner is not null ? historyOwner.Value : shared ? endpoints.ReadSharedOwner() : null;
            var names = endpoints.Discover();
            if (owner is null)
            {
                if (names.Length != 1) throw Unavailable();
                return await endpoints.ConnectAsync(names[0], ct).ConfigureAwait(false);
            }
            if (names.Length is 0 or > MaximumEndpoints) throw Unavailable();
            foreach (var name in names)
            {
                Stream? candidate = await endpoints.ConnectAsync(name, ct).ConfigureAwait(false);
                try
                {
                    if (endpoints.ServerProcessId(candidate) != owner.ProcessId) continue;
                    if (selected is not null) throw Unavailable();
                    selected = candidate;
                    candidate = null;
                }
                finally { if (candidate is not null) await candidate.DisposeAsync().ConfigureAwait(false); }
            }
            if (selected is null) throw Unavailable();
            owners.Add(selected, owner);
            VerifyConnection(selected);
            var connection = selected;
            selected = null;
            return connection;
        }
        finally { if (selected is not null) await selected.DisposeAsync().ConfigureAwait(false); }
    }

    internal void VerifyConnection(Stream stream)
    {
        if (!shared) return;
        var current = endpoints.ReadSharedOwner();
        if (owners.TryGetValue(stream, out var owner))
        {
            if (current != owner || endpoints.ServerProcessId(stream) != owner.ProcessId) throw Unavailable();
        }
        else if (current is not null) throw Unavailable();
    }
}

internal sealed class WindowsDesktopProjectEndpointSource(string codexHome) : IDesktopProjectEndpointSource
{
    private const string Prefix = "codex-app-tools-";

    public SharedDesktopProjectOwner? ReadSharedOwner() =>
        OperatingSystem.IsWindows() ? ManagedDesktopProjectOwner.Read(codexHome) : throw DesktopProjectToolsTransport.Unavailable();

    public string[] Discover()
    {
        if (!OperatingSystem.IsWindows()) throw DesktopProjectToolsTransport.Unavailable();
        try
        {
            return Directory.EnumerateFiles(@"\\.\pipe\", Prefix + "*")
                .Select(Path.GetFileName)
                .OfType<string>()
                .Where(name => name.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase) && Guid.TryParseExact(name.AsSpan(Prefix.Length), "D", out _))
                .Take(DesktopProjectToolsTransport.MaximumEndpoints + 1)
                .ToArray();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        { throw DesktopProjectToolsTransport.Unavailable(); }
    }

    public Task<Stream> ConnectAsync(string name, CancellationToken ct) =>
        new DesktopIpcTransportFactory(codexHome, name).ConnectAsync(ct);

    public int ServerProcessId(Stream stream)
    {
        if (!OperatingSystem.IsWindows() || stream is not NamedPipeClientStream pipe ||
            !GetNamedPipeServerProcessId(pipe.SafePipeHandle, out var pid) || pid is 0 or > int.MaxValue)
            throw DesktopProjectToolsTransport.Unavailable();
        return (int)pid;
    }

    [DllImport("kernel32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetNamedPipeServerProcessId(SafePipeHandle pipe, out uint serverProcessId);
}
