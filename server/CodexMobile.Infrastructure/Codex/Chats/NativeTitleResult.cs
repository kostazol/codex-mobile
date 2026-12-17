using System.Text.Json;
using static CodexMobile.Infrastructure.Codex.NativeReadJson;

namespace CodexMobile.Infrastructure.Codex.Chats;

/// <summary>One bounded final structured message, fenced to its temporary thread and turn.</summary>
internal sealed class NativeTitleResult(string threadId, string field, int maxLength, bool rejectToolActivity)
{
    private readonly TaskCompletionSource<string?> completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly object gate = new();
    private string? turnId, text;
    private bool terminal;
    public Task<string?> Completion => completion.Task;
    public string? TurnId { get { lock (gate) return turnId; } }
    public bool Terminal { get { lock (gate) return terminal; } }
    public void Fail(Exception error) => completion.TrySetResult(null);
    public bool Confirm(string id) { lock (gate) { if (turnId is not null && turnId != id) return false; turnId = id; return true; } }
    public void Receive(RpcNotification notice)
    {
        if (notice.Method is not ("turn/started" or "item/started" or "item/completed" or "turn/plan/updated" or "turn/completed") ||
            notice.Parameters is not { } parameters || Text(Field(parameters, "threadId")) != threadId) return;
        if (!rejectToolActivity && notice.Method is ("item/started" or "turn/plan/updated")) return;
        lock (gate)
        {
            var turn = Field(parameters, "turn"); var id = Text(Field(parameters, "turnId")) ?? Text(Field(turn, "id"));
            if (string.IsNullOrEmpty(id) || turnId is not null && id != turnId) return;
            turnId = id;
            var item = Field(parameters, "item");
            var type = Text(Field(item, "type"));
            if (rejectToolActivity &&
                (notice.Method == "turn/plan/updated" ||
                 notice.Method is ("item/started" or "item/completed") && type is not ("userMessage" or "agentMessage" or "reasoning")))
            {
                completion.TrySetResult(null);
                return;
            }
            if (notice.Method == "item/completed" && type == "agentMessage")
            {
                var candidate = Text(Field(item, "text"));
                text = candidate?.Length <= Math.Max(1024, 8 * maxLength) ? candidate : null;
            }
            if (notice.Method != "turn/completed") return;
            terminal = true;
            if (Text(Field(turn, "status")) != "completed") { completion.TrySetResult(null); return; }
            try
            {
                using var json = JsonDocument.Parse(text ?? "", new JsonDocumentOptions { MaxDepth = 4 }); var value = Text(Field(json.RootElement, field));
                completion.TrySetResult(!string.IsNullOrWhiteSpace(value) && value.Length <= maxLength && !value.Any(char.IsControl) ? value.Trim() : null);
            }
            catch (JsonException) { completion.TrySetResult(null); }
        }
    }
}
