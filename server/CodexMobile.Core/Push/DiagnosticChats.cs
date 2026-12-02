using System.Globalization;
using System.Text.Json;
using CodexMobile.Contracts;
using CodexMobile.Core.Persistence;

namespace CodexMobile.Core.Push;

public sealed record DiagnosticChatRegistration(string ThreadId, string RunId, string Title);

/// <summary>Durable, exact chat exclusions. A title alone never mutes a user's conversation.</summary>
public sealed class DiagnosticChats(IPrivateDocuments documents)
{
    public const string DocumentPath = "diagnostic-chats.json";
    private const int MaximumChats = 10000;
    private readonly SemaphoreSlim writes = new(1, 1);
    private readonly object publication = new();
    private Dictionary<string, DiagnosticChatRegistration>? entries;
    private HashSet<string> suppressed = new(StringComparer.Ordinal);

    public static string ThreadKey(string threadId) => PushProtocol.Digest("diagnostic-chat:" +
        (Guid.TryParseExact(threadId, "D", out var id) ? id.ToString("D") : threadId));

    public bool Suppresses(string? threadId) => threadId is not null && SuppressesKey(ThreadKey(threadId));
    public bool SuppressesKey(string? key)
    {
        lock (publication)
        {
            if (entries is null) throw new InvalidOperationException("Diagnostic chat exclusions are not initialized.");
            return key is not null && suppressed.Contains(key);
        }
    }

    // The final check and beginning of the relay operation share registration's
    // publication gate. A registration acknowledgement cannot precede a later
    // outbound admission for that chat. Already dispatched traffic is not replayed.
    public Task<T>? DispatchAsync<T>(string? key, Func<Task<T>> send)
    {
        lock (publication) return SuppressesKey(key) ? null : send();
    }

    public async Task InitializeAsync(CancellationToken ct = default)
    {
        await writes.WaitAsync(ct).ConfigureAwait(false);
        try { await Load(ct).ConfigureAwait(false); }
        finally { writes.Release(); }
    }

    private async Task Load(CancellationToken ct)
    {
        if (entries is not null) return;
        var bytes = await documents.ReadAsync(DocumentPath, 4 * 1024 * 1024, ct).ConfigureAwait(false);
        var loaded = new Dictionary<string, DiagnosticChatRegistration>(StringComparer.Ordinal);
        if (bytes is not null)
        {
            try
            {
                using var document = JsonDocument.Parse(bytes, new JsonDocumentOptions { MaxDepth = 5 });
                var root = document.RootElement;
                if (root.ValueKind != JsonValueKind.Object || root.EnumerateObject().Count() != 2
                    || root.GetProperty("schema").GetInt32() != 1 || root.GetProperty("chats").ValueKind != JsonValueKind.Array)
                    throw new InvalidDataException();
                foreach (var row in root.GetProperty("chats").EnumerateArray())
                {
                    if (row.ValueKind != JsonValueKind.Object || row.EnumerateObject().Count() != 3 || loaded.Count >= MaximumChats)
                        throw new InvalidDataException();
                    var registration = Validate(row.GetProperty("threadId").GetString()!, row.GetProperty("runId").GetString()!, row.GetProperty("title").GetString()!);
                    if (!loaded.TryAdd(registration.ThreadId, registration)) throw new InvalidDataException();
                }
            }
            catch (Exception error) when (error is JsonException or InvalidOperationException or KeyNotFoundException or FormatException or ApiFault or ArgumentNullException)
            { throw new InvalidDataException("Invalid diagnostic chat exclusions; preserve the private registry for recovery.", error); }
        }
        Publish(loaded);
    }

    public async Task<DiagnosticChatRegistration> RegisterAsync(string threadId, string runId, string title, CancellationToken ct = default)
    {
        var registration = Validate(threadId, runId, title);
        await writes.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await Load(ct).ConfigureAwait(false);
            if (entries!.TryGetValue(registration.ThreadId, out var prior))
                return prior == registration ? prior : throw new ApiFault(409, "diagnostic_chat_conflict", "This diagnostic chat is already bound to another registration.");
            if (entries.Count >= MaximumChats) throw new ApiFault(503, "diagnostic_chats_full", "Diagnostic chat registration storage is full.");
            var next = new Dictionary<string, DiagnosticChatRegistration>(entries, StringComparer.Ordinal) { [registration.ThreadId] = registration };
            await documents.WriteAsync(DocumentPath, JsonSerializer.SerializeToUtf8Bytes(new { schema = 1, chats = next.Values.ToArray() }, ApiJson.Wire), ct).ConfigureAwait(false);
            Publish(next);
            return registration;
        }
        finally { writes.Release(); }
    }

    private void Publish(Dictionary<string, DiagnosticChatRegistration> next)
    {
        lock (publication)
        {
            suppressed = next.Keys.Select(ThreadKey).ToHashSet(StringComparer.Ordinal);
            entries = next;
        }
    }

    private static DiagnosticChatRegistration Validate(string threadId, string runId, string title)
    {
        if (!Guid.TryParseExact(threadId, "D", out var thread) || !Guid.TryParseExact(runId, "D", out var run)
            || string.IsNullOrEmpty(title) || title.EnumerateRunes().Take(161).Count() > 160 || title.Any(char.IsControl)
            || !title.StartsWith("TEST ", StringComparison.Ordinal) || title.Length < 30
            || !DateOnly.TryParseExact(title.AsSpan(5, 10), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _)
            || !title.AsSpan(15).StartsWith(" — ", StringComparison.Ordinal)
            || !title.EndsWith(" — " + run.ToString("D")[..8], StringComparison.Ordinal)
            || string.IsNullOrWhiteSpace(title[18..^11])) throw ApiFault.InvalidRequest();
        return new(thread.ToString("D"), run.ToString("D"), title);
    }
}
