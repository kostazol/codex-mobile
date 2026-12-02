using System.Text.Json;
using static CodexMobile.Infrastructure.Codex.NativeReadJson;

namespace CodexMobile.Infrastructure.Codex.Chats;

/// <summary>One bounded final structured message, fenced to its temporary thread and turn.</summary>
internal sealed class NativeTitleResult(string threadId)
{
    private readonly TaskCompletionSource<string?> completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly object gate = new();
    private string? turnId, text;
    public Task<string?> Completion => completion.Task;
    public string? TurnId { get { lock (gate) return turnId; } }
    public void Fail(Exception error) => completion.TrySetResult(null);
    public bool Confirm(string id) { lock (gate) { if (turnId is not null && turnId != id) return false; turnId = id; return true; } }
    public void Receive(RpcNotification notice)
    {
        if (notice.Method is not ("turn/started" or "item/completed" or "turn/completed") || notice.Parameters is not { } parameters || Text(Field(parameters, "threadId")) != threadId) return;
        lock (gate)
        {
            var turn = Field(parameters, "turn"); var id = Text(Field(parameters, "turnId")) ?? Text(Field(turn, "id"));
            if (string.IsNullOrEmpty(id) || turnId is not null && id != turnId) return;
            turnId = id;
            if (notice.Method == "item/completed" && Text(Field(Field(parameters, "item"), "type")) == "agentMessage")
            { var candidate = Text(Field(Field(parameters, "item"), "text")); text = candidate?.Length <= 1024 ? candidate : null; }
            if (notice.Method != "turn/completed") return;
            if (Text(Field(turn, "status")) != "completed") { completion.TrySetResult(null); return; }
            try
            {
                using var json = JsonDocument.Parse(text ?? "", new JsonDocumentOptions { MaxDepth = 4 }); var title = Text(Field(json.RootElement, "title"));
                completion.TrySetResult(!string.IsNullOrWhiteSpace(title) && title.Length <= 60 && !title.Any(char.IsControl) ? title.Trim() : null);
            }
            catch (JsonException) { completion.TrySetResult(null); }
        }
    }
}
