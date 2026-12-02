using System.Text.Json.Nodes;
using CodexMobile.Core;
using CodexMobile.Core.Commands;

namespace CodexMobile.Infrastructure.Codex;

/// <summary>Audited owner acknowledgements, separate from connection and caches.</summary>
public sealed class DesktopOwnerCommands(DesktopIpcClient client, Func<string, IDisposable>? mutationAdmission = null)
{
    private static string? Text(JsonNode? value) => DesktopStatusProjection.Text(value);
    private static JsonNode? Field(JsonNode? value, string name) => DesktopStatusProjection.Field(value, name);
    private static bool Success(JsonObject response, string method) => Text(response["resultType"]) == "success" && Text(response["method"]) == method;
    private static ApiFault Unknown(string message, string? diagnostic = null) => new(504, "command_outcome_unknown", message) { OwnerDiagnostic = diagnostic };
    private static bool LocalRefusal(ApiFault failure) => failure.Status == 401 || failure.Code is "source_changed" or "server_closing" or "archive_in_progress";
    private static void Admit(DesktopOwnerObservation scope, Func<bool>? guard = null)
    { if (!scope.IsCurrent || guard is not null && !guard()) throw ApiFault.SourceChanged(); }
    private async Task<JsonObject> SendAsync(DesktopOwnerObservation scope, DesktopOperation operation, JsonObject parameters, CancellationToken cancellationToken, Func<bool>? guard = null, Action? wireAdmission = null)
    {
        using var admission = mutationAdmission?.Invoke(scope.ThreadId);
        Admit(scope, guard); var input = (JsonObject)parameters.DeepClone();
        if (input.TryGetPropertyValue("conversationId", out var id) && Text(id) != scope.ThreadId) throw ApiFault.SourceChanged();
        input["conversationId"] = scope.ThreadId;
        return await client.RequestAsync(operation, input, scope.Owner, cancellationToken, scope.Generation, () => { Admit(scope, guard); wireAdmission?.Invoke(); }).ConfigureAwait(false);
    }
    private async Task<bool> ConfirmQueueHandlerMismatch(DesktopOwnerObservation scope, CancellationToken ct)
    {
        try
        {
            Admit(scope);
            var discovery = await client.RequestAsync(DesktopOperation.DiscoverOwner,
                new { hostId = "local", conversationId = scope.ThreadId }, null, ct, scope.Generation).ConfigureAwait(false);
            if (!scope.IsCurrent || Text(discovery["resultType"]) != "success" || Text(discovery["handledByClientId"]) != scope.Owner) return false;
            var settings = await client.RequestAsync(DesktopOperation.ReadModelSettings,
                new { conversationId = scope.ThreadId }, scope.Owner, ct, scope.Generation).ConfigureAwait(false);
            return scope.IsCurrent && Text(settings["resultType"]) == "success" && Field(settings["result"], "settings") is JsonObject;
        }
        // This optional read-only diagnosis follows a proven broker refusal.
        // Its cancellation cannot turn known non-delivery into uncertainty.
        catch { return false; }
    }
    public async Task StartTurnAsync(DesktopOwnerObservation scope, JsonObject parameters, CancellationToken cancellationToken, Func<bool>? guard = null, bool retryBeforeDispatch = false) => await TurnAsync(scope, DesktopOperation.StartTurn, parameters, cancellationToken, guard, retryBeforeDispatch).ConfigureAwait(false);
    public async Task InterruptTurnAsync(DesktopOwnerObservation scope, JsonObject parameters, CancellationToken cancellationToken, Action? verify = null)
    { bool Guard() { verify?.Invoke(); return true; } await TurnAsync(scope, DesktopOperation.InterruptTurn, parameters, cancellationToken, Guard).ConfigureAwait(false); }
    private async Task TurnAsync(DesktopOwnerObservation scope, DesktopOperation operation, JsonObject parameters, CancellationToken cancellationToken, Func<bool>? guard = null, bool retryBeforeDispatch = false)
    {
        parameters = (JsonObject)parameters.DeepClone();
        var diagnostic = "owner_transport"; var admitted = false;
        var method = operation == DesktopOperation.StartTurn ? "thread-follower-start-turn" : "thread-follower-interrupt-turn";
        try
        {
            Admit(scope, guard);
            var response = await SendAsync(scope, operation, parameters, cancellationToken, guard, () => admitted = true).ConfigureAwait(false);
            diagnostic = Text(response["resultType"]) == "error" ? "owner_error" : "owner_ack_invalid";
            if (operation == DesktopOperation.StartTurn && Text(response["method"]) == method && Text(response["resultType"]) == "error")
            {
                if (Text(response["error"]) == "User-message admission is unavailable on this app-server transport") throw new ApiFault(422, "command_rejected", "Desktop rejected this message before sending. Update the PC backend and try again.");
                if (Text(response["error"]) == "An earlier turn submission is not yet confirmed") throw new ApiFault(422, "command_rejected", "Desktop rejected this message before sending because an earlier submission is unresolved. Check that submission in Desktop first.");
            }
            var result = response["result"];
            if (!Success(response, method) || operation == DesktopOperation.StartTurn && Text(Field(Field(Field(result, "result"), "turn"), "id")) is null ||
                operation == DesktopOperation.InterruptTurn && (DesktopStatusProjection.Boolean(Field(result, "ok")) != true || Field(result, "goalPauseError") is not null || Text(parameters["expectedTurnId"]) is not { } expected || Text(Field(result, "interruptedTurnId")) != expected)) throw Unknown("Invalid acknowledgement.");
        }
        catch (Exception failure) when (retryBeforeDispatch && !admitted) { throw PreDispatchRetry.From(failure); }
        catch (ApiFault failure) when (failure is PreDispatchRetry || failure.Code is "command_rejected" or "source_changed" || !admitted && LocalRefusal(failure)) { throw; }
        catch { throw Unknown("Delivery could not be confirmed. Check the chat in Desktop before sending again.", diagnostic); }
    }
    public async Task ReplyMcpElicitationAsync(DesktopOwnerObservation scope, DesktopPendingObservation pending, JsonNode requestId, JsonObject response, CancellationToken cancellationToken, Action? verify = null)
    {
        bool Guard() { verify?.Invoke(); return pending.IsCurrent && pending.Owner == scope.Owner; }
        Admit(scope, Guard); JsonObject result; var admitted = false;
        try { result = await SendAsync(scope, DesktopOperation.SubmitMcpElicitation, new() { ["requestId"] = requestId.DeepClone(), ["response"] = response.DeepClone() }, cancellationToken, Guard, () => admitted = true).ConfigureAwait(false); }
        // These faults can only come from local pre-wire admission, not a native
        // ACK. Preserve revoked/expired-device refusals as known non-delivery.
        catch (ApiFault failure) when (!admitted && LocalRefusal(failure)) { throw; }
        catch { throw Unknown("The confirmation response could not be confirmed. Refresh before retrying."); }
        if (Text(result["resultType"]) == "error") throw new ApiFault(422, "command_rejected", "The session rejected this confirmation. Refresh the request before responding.");
        if (!Success(result, "thread-follower-submit-mcp-server-elicitation-response") || DesktopStatusProjection.Boolean(Field(result["result"], "ok")) != true) throw Unknown("The session did not acknowledge this confirmation. Refresh before retrying.");
    }
    public async Task UpdateQueueSettingsAsync(DesktopOwnerObservation scope, JsonObject settings, string? expectedEffort, CancellationToken cancellationToken, Action? verify = null)
    {
        JsonObject response; var admitted = false;
        bool Guard() { verify?.Invoke(); return true; }
        try { response = await SendAsync(scope, DesktopOperation.UpdateThreadSettings, new() { ["threadSettings"] = settings.DeepClone(), ["condition"] = new JsonObject { ["ifEffortEquals"] = expectedEffort } }, cancellationToken, Guard, () => admitted = true).ConfigureAwait(false); }
        catch (ApiFault failure) when (!admitted && LocalRefusal(failure)) { throw; }
        catch { throw Unknown("The shared queue model selection could not be confirmed. Review the chat settings."); }
        if (Text(response["resultType"]) != "success") throw Unknown("The shared queue model selection could not be confirmed. Review the chat settings.");
        if (DesktopStatusProjection.Boolean(Field(response["result"], "applied")) is not { } applied) throw Unknown("The shared queue model selection could not be confirmed. Review the chat settings.");
        if (!applied) throw new ApiFault(409, "queue_conflict", "The chat settings changed. Refresh before queueing.");
    }
    public async Task UpdateComposerSettingsAsync(DesktopOwnerObservation scope, JsonObject settings, string expectedModel, string? expectedEffort, CancellationToken cancellationToken, Action? verify = null)
    {
        var selected = new JsonObject { ["model"] = settings["model"]?.DeepClone(), ["effort"] = settings["effort"]?.DeepClone() };
        if (settings.TryGetPropertyValue("serviceTier", out var speed)) selected["serviceTier"] = speed?.DeepClone();
        JsonObject response; var admitted = false;
        bool Guard() { verify?.Invoke(); return true; }
        try { response = await SendAsync(scope, DesktopOperation.UpdateThreadSettings, new() { ["threadSettings"] = selected, ["condition"] = new JsonObject { ["ifModelEquals"] = expectedModel, ["ifEffortEquals"] = expectedEffort } }, cancellationToken, Guard, () => admitted = true).ConfigureAwait(false); }
        catch (ApiFault failure) when (!admitted && LocalRefusal(failure)) { throw; }
        catch { throw Unknown("The model setting change could not be confirmed. Check this chat in Desktop before retrying."); }
        if (!Success(response, "thread-follower-update-thread-settings") || DesktopStatusProjection.Boolean(Field(response["result"], "applied")) is not { } applied) throw Unknown("The model setting change could not be confirmed. Check this chat in Desktop before retrying.");
        if (!applied) throw new ApiFault(409, "composer_settings_conflict", "The chat model or reasoning setting changed. Refresh before sending. No message was sent.");
    }
    public async Task<JsonNode?> ClaimQueuedAsync(DesktopOwnerObservation scope, string itemId, CancellationToken cancellationToken, Action? verify = null)
    {
        var admitted = false;
        bool Guard() { verify?.Invoke(); return true; }
        try
        {
            var response = await SendAsync(scope, DesktopOperation.RemoveQueuedMessage, new() { ["messageId"] = itemId }, cancellationToken, Guard, () => admitted = true).ConfigureAwait(false);
            if (!Success(response, "thread-follower-remove-queued-message") || response["result"] is not JsonObject result || !result.TryGetPropertyValue("removed", out var removed)) throw Unknown("Invalid queue claim.");
            return removed?.DeepClone();
        }
        catch (ApiFault failure) when (!admitted && LocalRefusal(failure)) { throw; }
        catch { throw Unknown("The Desktop queue claim could not be confirmed. Check the queue before retrying."); }
    }
    public async Task SetQueuedAsync(DesktopOwnerObservation scope, JsonArray messages, string[] discardedMessageIds, CancellationToken cancellationToken, Action? verify = null)
    {
        var admitted = false; var diagnostic = "owner_transport";
        static ApiFault ProtocolUnavailable() => new(422, "command_rejected", "The current Desktop queue protocol could not be confirmed. No message was queued. Refresh before sending again.", true);
        bool Guard()
        {
            verify?.Invoke();
            if (scope.IsQueueProtocolCurrent) return true;
            if (!scope.IsCurrent) throw ApiFault.SourceChanged();
            // Only queue provenance failed before the first header. Preserve
            // the installed APK's known-refusal path rather than source_changed.
            throw ProtocolUnavailable();
        }
        try
        {
            Admit(scope, Guard);
            var operation = scope.StreamVersion switch
            {
                11 => DesktopOperation.SetQueuedFollowUps,
                13 => DesktopOperation.SetQueuedFollowUpsV3,
                _ => throw ProtocolUnavailable()
            };
            var response = await SendAsync(scope, operation, new() { ["state"] = new JsonObject { [scope.ThreadId] = messages.DeepClone() }, ["discardedMessageIds"] = new JsonArray(discardedMessageIds.Select(id => (JsonNode)JsonValue.Create(id)!).ToArray()) }, cancellationToken, Guard, () => admitted = true).ConfigureAwait(false);
            diagnostic = Text(response["resultType"]) == "error" ? "owner_error" : "owner_ack_invalid";
            if (!Success(response, "thread-follower-set-queued-follow-ups-state") || DesktopStatusProjection.Boolean(Field(response["result"], "ok")) != true) throw Unknown("Invalid queue acknowledgement.");
        }
        // The installed APK releases a refused queue PendingCommand on this
        // existing422 contract. A durable503 receipt would keep its exact retry
        // pending forever. These local transients prove no queue bytes were sent.
        catch (ApiFault failure) when (!admitted && failure.Status is >= 500 and <= 599 && (failure.Code is "source_busy" or "desktop_unavailable"))
        { throw new ApiFault(422, "command_rejected", failure.Message, failure.Retryable, failure); }
        catch (DesktopQueueHandlerUnavailable)
        {
            // A missing handler alone can be an owner shutdown race. Only a
            // fresh read from the same owner/generation establishes drift.
            var confirmed = false;
            try
            {
                confirmed = await ConfirmQueueHandlerMismatch(scope, cancellationToken).ConfigureAwait(false);
                if (confirmed) { verify?.Invoke(); Admit(scope); }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { confirmed = false; }
            if (confirmed) throw new DesktopQueueHandlerUnavailable(confirmedIncompatibility: true);
            throw;
        }
        catch (ApiFault failure) when (!admitted || failure is DesktopQueueHandlerUnavailable) { throw; }
        catch { throw Unknown("The queue change could not be confirmed. Refresh and review before retrying.", diagnostic); }
    }
    public async Task SteerClaimedAsync(DesktopOwnerObservation scope, JsonObject removed, CancellationToken cancellationToken, Action? verify = null)
    {
        var admitted = false;
        bool Guard() { verify?.Invoke(); return true; }
        try
        {
            if (removed["serverSubmission"] is not JsonObject item || removed["message"] is not JsonObject message) throw Unknown("Invalid claimed input.");
            var restore = (JsonObject)message.DeepClone(); restore["serverQueuedMessageId"] = item["id"]?.DeepClone();
            var response = await SendAsync(scope, DesktopOperation.SteerTurn, new() { ["input"] = item["input"]?.DeepClone(), ["clientUserMessageId"] = item["clientUserMessageId"]?.DeepClone(), ["restoreMessage"] = restore, ["attachments"] = new JsonArray() }, cancellationToken, Guard, () => admitted = true).ConfigureAwait(false);
            if (!Success(response, "thread-follower-steer-turn") || Text(Field(Field(response["result"], "result"), "turnId")) is null) throw Unknown("Invalid steering acknowledgement.");
        }
        catch (ApiFault failure) when (!admitted && LocalRefusal(failure)) { throw; }
        catch { throw Unknown("Queued delivery could not be confirmed. Check the chat before sending again."); }
    }
}
