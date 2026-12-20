using System.Text.Json;
using System.Text.Json.Nodes;
using CodexMobile.Contracts;
using CodexMobile.Core.Attachments;
using CodexMobile.Core.Codex;
using CodexMobile.Core.History;
using CodexMobile.Core.Persistence;
using CodexMobile.Core.Queues;

namespace CodexMobile.Core.Commands;

/// <summary>The one send/queue admission path owns its body, journal and attachment outcome through disconnected callers.</summary>
public sealed class ChatMessages(ICodexSource source, CommandJournal journal, AttachmentDispatch attachments) : IAsyncDisposable
{
    private readonly QueueWork work = new();
    private static JsonElement Element(JsonNode? value) { using var doc = JsonDocument.Parse(LegacyJson.Stringify(value), new JsonDocumentOptions { MaxDepth = 128 }); return doc.RootElement.Clone(); }
    private static JsonElement Intent(string id, JsonElement body)
    {
        var payload = new JsonObject { ["thread"] = id, ["kind"] = "message" };
        foreach (var pair in QueueJson.Object(body)) payload[pair.Key] = pair.Value?.DeepClone();
        return Element(payload);
    }

    public async Task<CommandResult?> ReadReceiptAsync(string id, string operationId, JsonElement body, CommandContext context, CancellationToken ct)
    {
        HistoryQuery.Validate(id, null); OperationIdentifier.Validate(operationId);
        context.Check();
        var result = await journal.ReadMessageReceiptAsync(context.Scope, context.Epoch, operationId, Intent(id, body), ct).ConfigureAwait(false);
        context.Check();
        return result;
    }

    public Task<CommandResult> SendAsync(string id, MessageRequest message, JsonElement body, CommandContext context, CancellationToken ct) => work.Run(async () =>
    {
        var original = context;
        context = context with { Admit = Admit, Check = () => { work.RequireOpen(); original.Check(); } };
        HistoryQuery.Validate(id, null); OperationIdentifier.Validate(message.OperationId);
        if (!source.Capabilities.Commands || source is not IChatMessageSource sender) throw new ApiFault(501, "not_supported", "Sending is not supported by this backend.");
        if (QueueJson.Trim(message.Text).Length == 0 && message.AttachmentIds.Length == 0) throw new ApiFault(400, "empty_message", "Write a message or attach a file.");
        var fromPrediction = message.Delivery == "prediction";
        if (fromPrediction != (message.PredictionTurnId is not null) ||
            fromPrediction && (string.IsNullOrWhiteSpace(message.PredictionTurnId) || string.IsNullOrWhiteSpace(message.Model) ||
                string.IsNullOrWhiteSpace(message.Effort) || message.Mode is not null || message.Permission is not null ||
                message.PluginIds.Length != 0 || message.AttachmentIds.Length != 0))
            throw ApiFault.InvalidRequest();
        if (fromPrediction && !source.Capabilities.ComposerPredictions)
            throw new ApiFault(422, "prediction_send_unavailable", "This PC server cannot send the suggestion directly.");
        var intent = Intent(id, body); var origin = new AttachmentPinOrigin(message.OperationId, LegacyJson.Revision(intent));
        return await journal.ExecuteAsync(context.Scope, message.OperationId, intent, message.Delivery == "queue" ? CommandAction.Queue : CommandAction.Send, async () =>
        {
            var files = await attachments.Resolve(context.Scope, message.AttachmentIds).ConfigureAwait(false); await Admit().ConfigureAwait(false);
            if (message.Delivery == "queue")
            {
                if (!source.Capabilities.MessageQueue || source is not IChatQueueSource native) throw new ApiFault(501, "not_supported", "The Codex queue is unavailable.");
                return new(await Enqueue(native, id, message, files, context, origin).ConfigureAwait(false));
            }
            return new(await attachments.Retained(context.Scope, id, message, async () => { await Admit().ConfigureAwait(false); return await sender.SendAsync(id, message, files, context, fromPrediction, CancellationToken.None).ConfigureAwait(false); }, origin).ConfigureAwait(false));
        }, Admit, messageSourceEpoch: context.Epoch).ConfigureAwait(false);
        async Task Admit() { work.RequireOpen(); await original.Admit().ConfigureAwait(false); work.RequireOpen(); }
    }, ct, () => { message = message with { PluginIds = message.PluginIds.ToArray(), AttachmentIds = message.AttachmentIds.ToArray() }; body = body.Clone(); });
    internal Task<CommandAction> Enqueue(IChatQueueSource native, string id, MessageRequest message, ResolvedUpload[] files, CommandContext context, AttachmentPinOrigin? origin = null)
    {
        work.RequireOpen(); context.Check();
        var original = context;
        context = context with { Admit = async () => { work.RequireOpen(); await original.Admit().ConfigureAwait(false); work.RequireOpen(); }, Check = () => { work.RequireOpen(); original.Check(); } };
        if (message.Permission is not null && !source.Capabilities.SessionConnect) throw new ApiFault(409, "permission_unavailable", "Permission choices are not supported by this queue adapter. No message was queued.");
        return attachments.Enqueued(context.Scope, id, message, async () => { work.RequireOpen(); await context.Admit().ConfigureAwait(false); work.RequireOpen(); return await native.EnqueueAsync(id, message, files, context, CancellationToken.None).ConfigureAwait(false); }, origin);
    }
    public ValueTask DisposeAsync() => work.CloseAsync();
}
