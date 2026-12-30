using System.Text.Json;
using System.Text.Json.Nodes;
using CodexMobile.Contracts;
using CodexMobile.Core;
using CodexMobile.Core.Attachments;
using CodexMobile.Core.Commands;
using CodexMobile.Core.Observation;
using CodexMobile.Infrastructure.Codex.Observation;
using CodexMobile.Infrastructure.Codex.Subagents;
using CodexMobile.Infrastructure.Codex.Chats;
using CodexMobile.Infrastructure.Codex.Queues;
using static CodexMobile.Infrastructure.Codex.NativeReadJson;
using static CodexMobile.Infrastructure.Codex.Composer.NativeMessageInput;

namespace CodexMobile.Infrastructure.Codex.Composer;

/// <summary>One native message engine for ordinary sends, deferred sends and question replies.</summary>
public sealed partial class NativeMessages(NativeSourceContext source, IThreadObservations observations, NativeComposerCatalog catalog, NativeSessionConnection sessions, INativeMessageOwner? owners = null, Action<string, string>? invalidate = null, TimeProvider? time = null, NativeThreadTitles? titles = null, IDesktopQueueWake? desktopWake = null, IDesktopPendingQueue? desktopPending = null, bool preferLoadedSession = false, NativeStoredContext? predictionContext = null,
    IDesktopSpeedTools? desktopSpeed = null, DesktopSavedSpeed? savedSpeed = null) : INativeAnswerSender, IAsyncDisposable
{
    private readonly NativeActionLifetime actions = new();
    private readonly TimeProvider clock = time ?? TimeProvider.System;
    private readonly NativeReadCache<ComposerOptions> composerReads = new(source, time ?? TimeProvider.System, 4, TimeSpan.Zero);
    private readonly NativeReadCache<bool> connects = new(source, time ?? TimeProvider.System, 16, TimeSpan.Zero);
    private readonly object disposalGate = new();
    private Task? disposal;
    public Task<CommandAction> SendAsync(string id, MessageRequest input, ResolvedUpload[] attachments, CommandContext authority, bool idleOnly, CancellationToken ct) =>
        SendCoreAsync(id, input, attachments, authority, idleOnly, null, ct);

    private Task<CommandAction> SendCoreAsync(string id, MessageRequest input, ResolvedUpload[] attachments, CommandContext authority, bool idleOnly, string? answerTurnId, CancellationToken ct) => actions.Run(async owned =>
    {
        QuestionQuery.Validate(id); var scope = source.Capture(authority.Epoch);
        await source.RequireAsync(scope, owned).ConfigureAwait(false);
        var thread = await NativeThreadReads.Metadata(source, scope, id, owned).ConfigureAwait(false); SubagentProjection.RequireWritable(thread);
        var choices = answerTurnId is null ? await catalog.ReadAsync(scope.Epoch, owned).ConfigureAwait(false) : null;
        var (owner, fallback) = await NativeOwnerRouting.HoldForMutationAsync(source, observations, owners, sessions, id, scope, thread, authority, owned).ConfigureAwait(false);
        using var hold = fallback;
        if (input.PredictionTurnId is { } predictionTurnId)
        {
            if (owner is not null || predictionContext is null)
                throw new ApiFault(422, "prediction_send_unavailable", "This conversation cannot send the suggestion directly.");
            if (Field(thread, "archived").ValueKind == JsonValueKind.True || Field(thread, "ephemeral").ValueKind == JsonValueKind.True ||
                !(NativeThreadReads.QuietRuntime(thread, "idle") || NativeThreadReads.QuietRuntime(thread, "notLoaded")) ||
                !await NativeComposerPredictions.IsLatestCompletedTurnAsync(source, id, predictionTurnId, scope, owned).ConfigureAwait(false))
                throw PredictionTurnChanged();
            var settings = await predictionContext.ReadTurnSettingsAsync(id, thread, predictionTurnId, owned).ConfigureAwait(false);
            if (settings is null || settings.Model != input.Model || settings.Effort != input.Effort)
                throw new ApiFault(422, "prediction_send_unavailable", "The model and reasoning level for that reply could not be verified.");
            if (choices?.Models.Any(model => model.Id == settings.Model && model.Efforts.Contains(settings.Effort, StringComparer.Ordinal)) != true)
                throw new ApiFault(422, "prediction_send_unavailable", "The model or reasoning level for that reply is no longer available.");
        }
        CommandAction result;
        if (owner is null && answerTurnId is not null)
        {
            await SendSessionAnswerAsync(id, input, answerTurnId, scope, authority, owned).ConfigureAwait(false);
            result = CommandAction.Steer;
        }
        else
        {
            choices ??= await catalog.ReadAsync(scope.Epoch, owned).ConfigureAwait(false);
            result = owner is null ? await SendSession(id, input, attachments, choices, scope, authority, idleOnly, owned).ConfigureAwait(false)
                : await SendDesktop(id, input, attachments, choices, owner, thread, scope, authority, idleOnly, answerTurnId, owned).ConfigureAwait(false);
        }
        invalidate?.Invoke(id, scope.Epoch);
        if (titles is not null && result == CommandAction.Send && NativeReadJson.Text(Field(thread, "name")) == "New chat" && NativeReadJson.Text(Field(thread, "preview")) == "")
            _ = titles.ScheduleAsync(scope, id, input.Text, attachments.Select(file => file.File.Name).ToArray(), owner is null ? Title(input.Text) : null, authority);
        return result;
    }, ct);
    public async Task SendAnswerAsync(string id, string turnId, string operationId, string text, string epoch, Func<Task> admit, Action verify, CancellationToken ct) =>
        _ = await SendCoreAsync(id, new(operationId, text, null, null, [], []), [], new(epoch, "", admit, verify), false, turnId, ct).ConfigureAwait(false);
    private Task<DesktopOwnerObservation?> CurrentOwner(string id, NativeReadScope scope, JsonElement thread, CancellationToken ct) =>
        NativeOwnerRouting.ReadAsync(source, observations, owners, id, scope, thread, ct);
    private Task<JsonElement> Requirements(NativeReadScope scope, CancellationToken ct) => NativeSessionSubmission.Requirements(source, scope, ct);
    private async Task Admit(NativeReadScope scope, CommandContext authority, CancellationToken ct)
    { await source.RequireAsync(scope, ct).ConfigureAwait(false); await authority.Admit().ConfigureAwait(false); source.Check(scope); authority.Check(); }
    private async Task<bool> DesktopIdle(string id, NativeReadScope scope, CancellationToken ct)
    {
        var thread = await NativeThreadReads.Metadata(source, scope, id, ct).ConfigureAwait(false); SubagentProjection.RequireWritable(thread);
        var owner = await CurrentOwner(id, scope, thread, ct).ConfigureAwait(false); var observed = observations.Observed().FirstOrDefault(value => value.Id == id);
        return owner is not null && Text(owner.Settings, "resumeState") == "resumed" && string.IsNullOrEmpty(owner.ActiveTurnId) && observed?.Phase == "idle" && !observed.Queued;
    }
    private static ApiFault PredictionTurnChanged() =>
        new(422, "prediction_turn_changed", "The conversation has changed. Request a suggestion for its latest reply.");
    private static ApiFault QuestionTurnChanged() => new(409, "question_changed", "The question turn ended or changed. Refresh before answering.");
    private async Task<CommandAction> SendDesktop(string id, MessageRequest input, ResolvedUpload[] attachments, ComposerCatalog choices, DesktopOwnerObservation owner, JsonElement thread, NativeReadScope scope, CommandContext authority, bool idleOnly, string? answerTurnId, CancellationToken ct)
    {
        void CheckAnswerTurn(DesktopOwnerObservation current)
        { if (answerTurnId is not null && current.ActiveTurnId != answerTurnId) throw QuestionTurnChanged(); }
        CheckAnswerTurn(owner);
        if (Text(owner.Settings, "resumeState") != "resumed") throw new ApiFault(409, "session_unavailable", "The session connection is not ready. Refresh before sending.");
        async Task<JsonObject> Permissions(DesktopOwnerObservation current)
        {
            if (input.Permission is null) return new(); var observation = current.Settings["permissionObservation"] as JsonObject;
            var result = NativePermissions.Overrides(input.Permission, Field(thread, "cwd"), Element(observation?["current"]), Element(observation?["latest"]), await Requirements(scope, ct).ConfigureAwait(false));
            if (result.Count != 0 && !string.IsNullOrEmpty(current.ActiveTurnId)) throw new ApiFault(409, idleOnly ? "queue_waiting" : "permission_requires_idle", "Queue this message to apply the selected permissions after the current turn. No message was sent.");
            return result;
        }
        var overrides = await Permissions(owner).ConfigureAwait(false);
        var model = string.IsNullOrEmpty(input.Model) ? Text(owner.Settings, "model") : input.Model;
        var choice = choices.Models.FirstOrDefault(value => value.Id == model) ?? throw new ApiFault(400, "model_unavailable", "Choose a model from the current catalog.");
        var effort = !string.IsNullOrEmpty(input.Effort) ? input.Effort : !string.IsNullOrEmpty(Text(owner.Settings, "reasoningEffort")) ? Text(owner.Settings, "reasoningEffort")! : choice.DefaultEffort;
        if (!choice.Efforts.Contains(effort, StringComparer.Ordinal)) throw new ApiFault(400, "effort_unavailable", "Choose a supported reasoning effort for this model.");
        var native = Build(input, attachments, choices, true); await source.RequireAsync(scope, ct).ConfigureAwait(false);
        if (idleOnly && !await DesktopIdle(id, scope, ct).ConfigureAwait(false)) throw new ApiFault(409, "queue_waiting", "Waiting for the Desktop owner to become idle.");
        void Verify() { source.Check(scope); authority.RequireDispatch(); CheckAnswerTurn(owner); }
        if (input.Mode is null && (model != Text(owner.Settings, "model") || effort != Text(owner.Settings, "reasoningEffort")))
        {
            if (Text(owner.Settings, "model") is not { } previousModel) throw new ApiFault(409, "composer_settings_conflict", "The current chat model is unavailable. Refresh before sending. No message was sent.");
            await Admit(scope, authority, ct).ConfigureAwait(false);
            var settings = new JsonObject { ["model"] = model, ["effort"] = effort };
            if (ApplySpeedFallback(settings, choice, owner.Settings))
                await owners!.UpdateComposerAsync(owner, settings, previousModel, Text(owner.Settings, "reasoningEffort"), Verify, ct).ConfigureAwait(false);
            else
                await owners!.UpdateModelAsync(owner, model!, effort, previousModel, Text(owner.Settings, "reasoningEffort"), Verify, ct).ConfigureAwait(false);
            await source.RequireAsync(scope, ct).ConfigureAwait(false); var updated = await CurrentOwner(id, scope, thread, ct).ConfigureAwait(false);
            if (updated is null || updated.Owner != owner.Owner || Text(updated.Settings, "resumeState") != "resumed" || Text(updated.Settings, "model") != model || Text(updated.Settings, "reasoningEffort") != effort || !SpeedFallbackConfirmed(settings, updated.Settings)) throw new ApiFault(409, "composer_settings_conflict", "The chat owner or composer settings changed. Refresh before sending. No message was sent.");
            owner = updated; await source.RequireAsync(scope, ct).ConfigureAwait(false);
            if (idleOnly && !await DesktopIdle(id, scope, ct).ConfigureAwait(false)) throw new ApiFault(409, "queue_waiting", "Waiting for the Desktop owner to become idle.");
        }
        if (input.Permission is not null)
        {
            var updated = await CurrentOwner(id, scope, thread, ct).ConfigureAwait(false);
            if (updated is null || updated.Owner != owner.Owner || Text(updated.Settings, "resumeState") != "resumed") throw new ApiFault(409, "permission_unavailable", "The execution owner changed. Refresh before sending. No message was sent.");
            overrides = await Permissions(updated).ConfigureAwait(false); await source.RequireAsync(scope, ct).ConfigureAwait(false); owner = updated;
        }
        if (answerTurnId is not null)
        {
            var current = await CurrentOwner(id, scope, thread, ct).ConfigureAwait(false);
            if (current is null || current.Owner != owner.Owner) throw ApiFault.SourceChanged();
            CheckAnswerTurn(current);
            owner = current;
        }
        await Admit(scope, authority, ct).ConfigureAwait(false);
        var request = new JsonObject { ["threadId"] = id, ["input"] = native, ["model"] = model, ["effort"] = effort };
        foreach (var pair in overrides) request[pair.Key] = pair.Value?.DeepClone(); request["clientUserMessageId"] = input.OperationId;
        if (input.Mode is not null) request["collaborationMode"] = Mode(input.Mode, model!, effort);
        await owners!.StartMessageAsync(owner, new() { ["conversationId"] = id, ["turnStart"] = new JsonObject { ["request"] = request, ["context"] = new JsonObject { ["inheritThreadSettings"] = true } } }, Verify, ct).ConfigureAwait(false);
        return string.IsNullOrEmpty(owner.ActiveTurnId) ? CommandAction.Send : CommandAction.Steer;
    }
    public ValueTask DisposeAsync()
    {
        lock (disposalGate)
        {
            var closing = actions.DisposeAsync().AsTask();
            return new(disposal ??= Task.WhenAll(closing, titles?.DisposeAsync().AsTask() ?? Task.CompletedTask, composerReads.DisposeAsync().AsTask(), connects.DisposeAsync().AsTask(), catalog.DisposeAsync().AsTask(), sessions.DisposeAsync().AsTask()));
        }
    }
}
