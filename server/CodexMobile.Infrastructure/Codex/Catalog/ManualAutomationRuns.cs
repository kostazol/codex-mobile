using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CodexMobile.Contracts;
using CodexMobile.Core;
using CodexMobile.Core.Commands;
using CodexMobile.Core.Persistence;

namespace CodexMobile.Infrastructure.Codex.Catalog;

public sealed record ManualAutomationRun(string TaskId, string ThreadId, long CreatedAt)
{
    public override string ToString() => nameof(ManualAutomationRun);
}

/// <summary>One Bridge-owned index per private state directory. Only accepted manual runs have a link.</summary>
public sealed class ManualAutomationRuns(IPrivateDocuments documents)
{
    public const string DocumentPath = "manual-automation-runs.json";
    private const int MaximumRows = 10_000;
    // The compact encoding of 10,000 rows with all identifiers at their ASCII limits fits this budget.
    private const int MaximumBytes = 5 * 1024 * 1024;
    private static readonly JsonSerializerOptions Strict = new(ApiJson.Requests) { AllowDuplicateProperties = false, MaxDepth = 4 };
    private sealed record Entry(string Source, string TaskId, string ThreadId, long CreatedAt, Guid OperationId);
    private sealed record Document(int Schema, Entry[] Rows);

    private readonly SemaphoreSlim gate = new(1, 1);
    private Entry[]? cached;

    public async Task<ManualAutomationRun[]> ReadAsync(string epoch, CancellationToken ct)
    {
        var source = Source(epoch);
        await gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var rows = await LoadAsync(ct).ConfigureAwait(false);
            return rows.Where(row => row.Source == source)
                .Select(row => new ManualAutomationRun(row.TaskId, row.ThreadId, row.CreatedAt)).ToArray();
        }
        finally { gate.Release(); }
    }

    // The caller serializes preflight, create_thread and AddAsync under its mutation gate.
    public async Task RequireCapacityAsync(string epoch, CancellationToken ct)
    {
        _ = Source(epoch);
        await gate.WaitAsync(ct).ConfigureAwait(false);
        try { RequireRoom(await LoadAsync(ct).ConfigureAwait(false)); }
        finally { gate.Release(); }
    }

    public async Task AddAsync(string epoch, string taskId, string threadId, long createdAt, string operationId, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(operationId)) throw ApiFault.InvalidRequest();
        OperationIdentifier.Validate(operationId);
        var entry = new Entry(Source(epoch), taskId, threadId, createdAt, Guid.ParseExact(operationId[^36..], "D"));
        if (!Valid(entry)) throw ApiFault.InvalidRequest();

        await gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var rows = await LoadAsync(ct).ConfigureAwait(false);
            foreach (var row in rows)
            {
                if (row.Source != entry.Source || row.ThreadId != entry.ThreadId && row.OperationId != entry.OperationId) continue;
                if (row == entry) return;
                throw Unavailable();
            }
            RequireRoom(rows);
            Entry[] next = [.. rows, entry];
            var bytes = JsonSerializer.SerializeToUtf8Bytes(new Document(1, next), ApiJson.Wire);
            if (bytes.Length > MaximumBytes) throw Unavailable();

            // WriteAsync can fail after publication. Reload before using or replacing an uncertain index.
            cached = null;
            try { await documents.WriteAsync(DocumentPath, bytes, ct).ConfigureAwait(false); }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch { throw Unavailable(); }
            cached = next;
        }
        finally { gate.Release(); }
    }

    private async Task<Entry[]> LoadAsync(CancellationToken ct)
    {
        if (cached is not null) return cached;
        try
        {
            var bytes = await documents.ReadAsync(DocumentPath, MaximumBytes, ct).ConfigureAwait(false);
            if (bytes is null) return cached = [];
            var document = JsonSerializer.Deserialize<Document>(bytes, Strict);
            if (document is not { Schema: 1, Rows.Length: <= MaximumRows }) throw Unavailable();
            var threads = new HashSet<(string, string)>();
            var operations = new HashSet<(string, Guid)>();
            foreach (var row in document.Rows)
            {
                if (row is null || !Valid(row) || !threads.Add((row.Source, row.ThreadId)) ||
                    !operations.Add((row.Source, row.OperationId))) throw Unavailable();
            }
            return cached = document.Rows;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch { throw Unavailable(); }
    }

    private static bool Valid(Entry row) =>
        row.Source is { Length: 64 } && row.Source.All(char.IsAsciiHexDigitLower) &&
        row.TaskId is not null && CatalogCodec.Identifier(row.TaskId) &&
        row.ThreadId is not null && CatalogCodec.Identifier(row.ThreadId) &&
        row.CreatedAt is > 0 and <= 253402300799999L;

    private static string Source(string epoch)
    {
        if (string.IsNullOrEmpty(epoch) || !CatalogCodec.Identifier(epoch)) throw ApiFault.InvalidRequest();
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(epoch)));
    }

    private static void RequireRoom(Entry[] rows)
    {
        if (rows.Length >= MaximumRows)
            throw new ApiFault(503, "automation_runs_full", "The PC has no space left in its manual run index.");
    }

    private static ApiFault Unavailable() =>
        new(503, "automation_runs_unavailable", "The PC could not verify its manual run index.");
}
