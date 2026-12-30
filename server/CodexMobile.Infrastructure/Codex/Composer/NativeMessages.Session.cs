using System.Text.Json;
using System.Text.Json.Nodes;
using CodexMobile.Contracts;
using CodexMobile.Core;
using CodexMobile.Core.Attachments;
using CodexMobile.Core.Commands;
using CodexMobile.Infrastructure.Codex.Subagents;
using static CodexMobile.Infrastructure.Codex.NativeReadJson;
using static CodexMobile.Infrastructure.Codex.Composer.NativeMessageInput;

namespace CodexMobile.Infrastructure.Codex.Composer;

public sealed partial class NativeMessages
{
    private async Task<CommandAction> SendSession(string id, MessageRequest input, ResolvedUpload[] attachments, ComposerCatalog choices, NativeReadScope scope, CommandContext authority, bool idleOnly, CancellationToken ct)
    {
        await sessions.PrepareMessageAsync(id, scope, authority, ct).ConfigureAwait(false);
        return await SendPreparedSession(id, input, attachments, choices, scope, authority, idleOnly, ct).ConfigureAwait(false);
    }

    private async Task SendSessionAnswerAsync(string id, MessageRequest input, string turnId, NativeReadScope scope, CommandContext authority, CancellationToken ct)
    {
        // A text answer uses the current writer and cannot resume the thread or change its settings.
        try
        {
            var session = await sessions.ReadAsync(id, scope, ct).ConfigureAwait(false);
            SubagentProjection.RequireWritable(session.Thread);
            if (session.TurnId != turnId) throw QuestionTurnChanged();
            await Admit(scope, authority, ct).ConfigureAwait(false);
            await SteerSessionAsync(id, turnId, input.OperationId, [TextInput(input.Text)], scope, authority, ct).ConfigureAwait(false);
        }
        catch (ApiFault error) when (error.Code == "session_state_changed") { throw QuestionTurnChanged(); }
    }

    internal Task<CommandAction> StartPreparedIdleSessionAsync(string id, MessageRequest input, ResolvedUpload[] attachments,
        ComposerCatalog choices, NativeReadScope scope, CommandContext authority, CancellationToken ct) =>
        actions.Run(owned => SendPreparedSession(id, input, attachments, choices, scope, authority, true, owned), ct);

    private async Task<CommandAction> SendPreparedSession(string id, MessageRequest input, ResolvedUpload[] attachments,
        ComposerCatalog choices, NativeReadScope scope, CommandContext authority, bool idleOnly, CancellationToken ct)
    {
        var session = await sessions.ReadAsync(id, scope, ct).ConfigureAwait(false); SubagentProjection.RequireWritable(session.Thread);
        var inheritSettings = sessions.InheritsSharedSettings(input);
        var request = await NativeSessionSubmission.BuildAsync(id, input, attachments, choices, session, source, scope,
            forQueue: false, inheritSettings, ct).ConfigureAwait(false);
        var model = Text(request, "model"); var effort = Text(request, "effort"); var native = (JsonArray)request["input"]!; var mode = request["collaborationMode"];
        await source.RequireAsync(scope, ct).ConfigureAwait(false); session = await sessions.ReadAsync(id, scope, ct).ConfigureAwait(false); await source.RequireAsync(scope, ct).ConfigureAwait(false);
        if (!inheritSettings && input.Mode is null)
        {
            request.Remove("serviceTier");
            ApplySpeedFallback(request, choices.Models.First(choice => choice.Id == model), session.Settings);
        }
        if (input.PredictionTurnId is { } predictionTurnId &&
            (session.TurnId is not null || Field(session.Thread, "archived").ValueKind == JsonValueKind.True ||
                !Observation.NativeThreadReads.QuietRuntime(session.Thread, "idle") ||
                !await NativeComposerPredictions.IsLatestCompletedTurnAsync(source, id, predictionTurnId, scope, ct).ConfigureAwait(false)))
            throw PredictionTurnChanged();
        if (idleOnly && session.TurnId is not null) throw new ApiFault(409, "queue_waiting", "Waiting for the current turn to finish.");
        void Verify() { source.Check(scope); authority.RequireDispatch(); }
        if (!inheritSettings && session.TurnId is not null && (model != Text(session.Settings, "model") || effort != Text(session.Settings, "effort") || input.Mode is not null || request.ContainsKey("serviceTier")))
        {
            var settings = new JsonObject { ["threadId"] = id, ["model"] = model, ["effort"] = effort }; if (mode is not null) settings["collaborationMode"] = mode.DeepClone();
            if (request.TryGetPropertyValue("serviceTier", out var tier)) settings["serviceTier"] = tier?.DeepClone();
            await Admit(scope, authority, ct).ConfigureAwait(false); await source.CommandAsync(scope, NativeCommand.UpdateSettings, settings, Verify, ct).ConfigureAwait(false); await source.RequireAsync(scope, ct).ConfigureAwait(false);
        }
        var firstTitle = session.TurnId is null && NativeReadJson.Text(Field(session.Thread, "name")) == "New chat" && NativeReadJson.Text(Field(session.Thread, "preview")) == "" ? Title(input.Text) : null;
        await Admit(scope, authority, ct).ConfigureAwait(false);
        if (session.TurnId is { } turnId)
        {
            await SteerSessionAsync(id, turnId, input.OperationId, native, scope, authority, ct).ConfigureAwait(false);
            return CommandAction.Steer;
        }
        var result = await source.CommandAsync(scope, NativeCommand.StartTurn, request, Verify, ct).ConfigureAwait(false);
        if (NativeReadJson.Text(Field(Field(result, "turn"), "id")) is null) throw DeliveryNotAcknowledged();
        if (!string.IsNullOrEmpty(firstTitle))
        {
            try
            {
                var fresh = await Observation.NativeThreadReads.Metadata(source, scope, id, ct).ConfigureAwait(false); await source.RequireAsync(scope, ct).ConfigureAwait(false);
                if (NativeReadJson.Text(Field(fresh, "name")) == "New chat") { await authority.Admit().ConfigureAwait(false); await source.CommandAsync(scope, NativeCommand.RenameThread, new { threadId = id, name = firstTitle }, Verify, ct).ConfigureAwait(false); }
            }
            catch { /* An optional title failure cannot invalidate acknowledged input. */ }
        }
        return CommandAction.Send;
    }
    private async Task SteerSessionAsync(string id, string turnId, string operationId, JsonArray input, NativeReadScope scope, CommandContext authority, CancellationToken ct)
    {
        void Verify() { source.Check(scope); authority.RequireDispatch(); }
        var result = await source.CommandAsync(scope, NativeCommand.SteerTurn,
            new JsonObject { ["threadId"] = id, ["expectedTurnId"] = turnId, ["input"] = input.DeepClone(), ["clientUserMessageId"] = operationId }, Verify, ct).ConfigureAwait(false);
        if (NativeReadJson.Text(Field(result, "turnId")) != turnId) throw DeliveryNotAcknowledged();
    }
    private static ApiFault DeliveryNotAcknowledged() => new(504, "command_outcome_unknown", "The server did not confirm delivery. Check the session before retrying.");
    private static string Title(string value)
    {
        var trimmed = Trim(value); var newline = trimmed.IndexOf('\n'); var first = newline < 0 ? trimmed : trimmed[..newline];
        if (newline >= 0 && first.EndsWith('\r')) first = first[..^1]; return first[..Math.Min(first.Length, 160)];
    }
}
