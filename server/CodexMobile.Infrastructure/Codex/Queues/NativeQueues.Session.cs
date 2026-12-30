using System.Text.Json;
using System.Text.Json.Nodes;
using CodexMobile.Contracts;
using CodexMobile.Core;
using CodexMobile.Core.Attachments;
using CodexMobile.Core.Commands;
using CodexMobile.Core.Queues;
using CodexMobile.Infrastructure.Codex.Composer;
using CodexMobile.Infrastructure.Codex.Observation;
using CodexMobile.Infrastructure.Codex.Subagents;
using static CodexMobile.Infrastructure.Codex.NativeReadJson;
using static CodexMobile.Infrastructure.Codex.Composer.NativeMessageInput;

namespace CodexMobile.Infrastructure.Codex.Queues;

public sealed partial class NativeQueues
{
    private async Task<CommandAction> EnqueueSharedDesktop(string id, MessageRequest input, ResolvedUpload[] attachments,
        NativeReadScope scope, CommandContext authority, CancellationToken ct)
    {
        if (input.Model is not null || input.Effort is not null || input.Mode is not null || input.Permission is not null)
            throw new ApiFault(422, "composer_settings_unavailable", "Choose the current Desktop settings before queueing. No message was queued. Your draft has been kept.");
        var choices = await catalog.ReadAsync(scope.Epoch, ct).ConfigureAwait(false);
        var items = await PrepareUploadedQueueInput(BuildSharedQueue(input, attachments, choices), ct).ConfigureAwait(false);
        var textOnly = attachments.Length == 0 && input.AttachmentIds.Length == 0 && input.PluginIds.Length == 0 &&
            items.Count > 0 && items.All(part => part is JsonObject value && Text(value, "type") == "text");
        var nativeId = textOnly ? NativeQueueClientId.ForAppend(input.OperationId) : input.OperationId;
        return await SubmitSharedDesktopItem(id, nativeId, items, null, scope, authority, ct, inspectConsumed: textOnly).ConfigureAwait(false);
    }

    private async Task<JsonArray> PrepareUploadedQueueInput(JsonArray items, CancellationToken ct)
    {
        if (!items.OfType<JsonObject>().Any(part => Text(part, "type") == "localImage")) return items;
        try
        {
            if (prepareQueueInput is not null) return await prepareQueueInput.PrepareAsync(items, ct).ConfigureAwait(false);
        }
        catch (ApiFault failure) when (failure.Code == "queue_context_unavailable") { }
        throw new ApiFault(503, "attachment_admission_failed", "The PC could not prepare the attached images. No message was queued. Your draft and uploads have been kept.", true);
    }

    private static void RequireNativeAppendBudget(JsonElement queue, string operationId, JsonNode items, JsonNode? metadata)
    {
        var rows = Field(queue, "data").GetArrayLength();
        if (rows >= DesktopQueueProjection.MaximumMessages || UsageProjection.Truthy(Field(queue, "nextCursor")))
            throw new ApiFault(409, "queue_full", "The queue is full.");
        // The native queue generates a UUID for the row. Include all fields and
        // the array separator in the same canonical representation as reads.
        var appended = NativeJson.Serialize(new { id = Guid.Empty.ToString(), clientUserMessageId = operationId, input = items, responsesapiClientMetadata = metadata });
        if (Bytes(queue) + appended.LongLength + (rows == 0 ? 0 : 1) > NativeQueueProjection.ContextBytes) throw ContextFull();
    }

    private async Task RecoverSharedDesktop(string id, JsonElement item, NativeReadScope scope, CommandContext authority, CancellationToken ct)
    {
        // Desktop-local drafts retain their original owner context. A standalone
        // native claim can be restored with its full native input and attribution.
        if (!QueueClaims.CanRestoreNativeInput(item) || NativeReadJson.Text(Field(item, "recoveryClientId")) is not { Length: > 0 } recoveryId)
            throw new ApiFault(409, "queue_context_unavailable", "This saved message still needs its original Desktop context.");
        await SubmitSharedDesktopItem(id, recoveryId, NativeJson.Own(Field(item, "input"))!, NativeJson.Own(Field(item, "responsesapiClientMetadata")),
            scope, authority, ct).ConfigureAwait(false);
    }

    private async Task<CommandAction> SubmitSharedDesktopItem(string id, string operationId, JsonNode items, JsonNode? metadata,
        NativeReadScope scope, CommandContext authority, CancellationToken ct, bool inspectConsumed = false)
    {
        var phase = await ReadExternalPhase().ConfigureAwait(false);
        if (phase is null)
            throw new ApiFault(422, "desktop_owner_changed", "Desktop chat activity changed before sending. Refresh before sending your draft.");
        if (phase == "idle" && (desktopWake is null || !await desktopWake.AvailableAsync(id, ct).ConfigureAwait(false)))
            throw DesktopCompatibilityFault.ExternalOwner(422);
        await Admit(scope, authority, ct).ConfigureAwait(false);
        // Take the complete, single native snapshot after preparation, since
        // Desktop can append or consume its own entries during image decoding.
        var snapshot = await ReadSnapshot(id, scope, ct).ConfigureAwait(false);
        if (snapshot.Count >= DesktopQueueProjection.MaximumMessages)
            throw new ApiFault(409, "queue_full", "The queue is full.");
        RequireNativeAppendBudget(snapshot.Source, operationId, items, metadata);
        var consumed = await AddNativeItem(id, operationId, items, scope, authority, ct, metadata, inspectConsumed).ConfigureAwait(false);
        // Queue acceptance is already certain. A wake failure cannot turn that
        // into send failure or cause a second queue write. The URI carries the
        // thread ID only, so Desktop preserves storage order and item identity.
        if (!consumed && desktopWake is not null)
        {
            try
            {
                if (phase == "idle" || await ReadExternalPhase().ConfigureAwait(false) is null or "idle")
                {
                    if (!await desktopWake.RequestAsync(id, Verify(scope, authority, ct), ct).ConfigureAwait(false)) wakeFailed?.Invoke();
                }
            }
            catch (Exception) { wakeFailed?.Invoke(); }
        }
        return CommandAction.Queue;

        async Task<string?> ReadExternalPhase()
        {
            var thread = await NativeThreadReads.Metadata(source, scope, id, ct).ConfigureAwait(false);
            return owners is null ? null : await owners.ExternalPhaseAsync(id, scope, thread, null, ct).ConfigureAwait(false);
        }
    }

    private enum AppendReadback { Unknown, Missing, Queued }
    private async Task<AppendReadback> ConfirmNativeQueueItem(string id, string operationId, JsonNode items, JsonNode? metadata,
        NativeReadScope scope, CommandContext authority, CancellationToken ct)
    {
        try
        {
            authority.Check();
            var queue = await NativeQueue(id, scope, ct).ConfigureAwait(false);
            authority.Check();
            if (Field(queue, "nextCursor").ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined)) return AppendReadback.Unknown;
            var matches = Field(queue, "data").EnumerateArray()
                .Where(row => NativeReadJson.Text(Field(row, "clientUserMessageId")) == operationId).ToArray();
            if (matches.Length == 0) return AppendReadback.Missing;
            if (matches.Length != 1 || !JsonElement.DeepEquals(Field(matches[0], "input"), Element(items))) return AppendReadback.Unknown;
            var observedMetadata = Field(matches[0], "responsesapiClientMetadata");
            var matchesMetadata = metadata is null ? observedMetadata.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined
                : observedMetadata.ValueKind == JsonValueKind.Object && JsonElement.DeepEquals(observedMetadata, Element(metadata));
            return matchesMetadata ? AppendReadback.Queued : AppendReadback.Unknown;
        }
        catch (Exception failure) when (failure is ApiFault or IOException or JsonException or InvalidOperationException or OperationCanceledException)
        {
            // A failed read cannot settle an already admitted write.
            return AppendReadback.Unknown;
        }
    }

    private async Task<CommandAction> EnqueueSession(string id, MessageRequest input, ResolvedUpload[] attachments, JsonElement metadata, NativeReadScope scope, CommandContext authority, CancellationToken ct)
    {
        if (owners is not null && await owners.ExternalReleasedTurnAsync(id, scope, metadata, ct).ConfigureAwait(false) is { } releasedTurn)
            return await StartReleasedDesktopSession(id, releasedTurn, input, attachments, scope, authority, ct).ConfigureAwait(false);

        try { await sessions.PrepareMessageAsync(id, scope, authority, ct).ConfigureAwait(false); }
        catch (ApiFault refusal) when (refusal.Code == "session_in_use" && owners is not null)
        {
            // A native resume explicitly refused by an existing writer has
            // changed neither settings nor queue. Classify that new owner
            // before considering the shared queue, exactly once.
            var thread = await NativeThreadReads.Metadata(source, scope, id, ct).ConfigureAwait(false);
            if (await owners.ExternalPhaseAsync(id, scope, thread, null, ct).ConfigureAwait(false) is null) throw;
            return await EnqueueSharedDesktop(id, input, attachments, scope, authority, ct).ConfigureAwait(false);
        }
        var session = await sessions.ReadAsync(id, scope, ct).ConfigureAwait(false); var choices = await catalog.ReadAsync(scope.Epoch, ct).ConfigureAwait(false);
        var inheritSettings = sessions.InheritsSharedSettings(input);
        var parameters = await NativeSessionSubmission.BuildAsync(id, input, attachments, choices, session, source, scope,
            forQueue: true, inheritSettings, ct).ConfigureAwait(false);
        var queue = await NativeQueue(id, scope, ct).ConfigureAwait(false);
        var idle = Field(queue, "data").GetArrayLength() == 0 && !UsageProjection.Truthy(Field(queue, "nextCursor")) &&
            SessionThreadObservations.Phase((await sessions.ReadAsync(id, scope, ct).ConfigureAwait(false)).Thread) == "idle";
        if (idle)
        {
            try { return await messages.SendAsync(id, input, attachments, authority, true, ct).ConfigureAwait(false); }
            catch (ApiFault error) when (error.Code == "queue_waiting") { }
        }
        var originalItems = (JsonArray)parameters["input"]!;
        var items = await PrepareUploadedQueueInput(originalItems, ct).ConfigureAwait(false);
        // The idle fast path and image preparation may have outlived this read.
        if (idle || !ReferenceEquals(items, originalItems)) queue = await NativeQueue(id, scope, ct).ConfigureAwait(false);
        RequireNativeAppendBudget(queue, input.OperationId, items, null);
        if (parameters.Any(pair => pair.Key is not ("input" or "clientUserMessageId" or "threadId")))
        {
            var settings = (JsonObject)parameters.DeepClone(); settings.Remove("input"); settings.Remove("clientUserMessageId");
            await Admit(scope, authority, ct).ConfigureAwait(false); await source.CommandAsync(scope, NativeCommand.UpdateSettings, settings, Verify(scope, authority, ct), ct).ConfigureAwait(false);
        }
        await Admit(scope, authority, ct).ConfigureAwait(false);
        await AddNativeItem(id, input.OperationId, items, scope, authority, ct).ConfigureAwait(false);
        return CommandAction.Queue;
    }


    private async Task<CommandAction> StartReleasedDesktopSession(string id, string releasedTurn, MessageRequest input,
        ResolvedUpload[] attachments, NativeReadScope scope, CommandContext authority, CancellationToken ct)
    {
        using var exclusive = sessions.HoldReleasedSend(id, scope);
        // The app tool confirms that Desktop released this exact turn. Verify
        // persisted work before acquiring the writer, then let resume arbitrate
        // a concurrent open in Desktop. Never reroute this submission.
        await sessions.RequireHandoffTerminalAsync(id, releasedTurn, scope, ct).ConfigureAwait(false);

        if ((await Pending(id, scope, ct).ConfigureAwait(false)).GetArrayLength() != 0) throw NativeSessionConnection.HandoffWaiting();
        await sessions.RequireHandoffGoalInactiveAsync(id, scope, ct).ConfigureAwait(false);

        var choices = await catalog.ReadAsync(scope.Epoch, ct).ConfigureAwait(false);
        await sessions.RequireHandoffQueueEmptyAsync(id, scope, ct).ConfigureAwait(false);
        try { await sessions.PrepareAsync(id, scope, authority, ct).ConfigureAwait(false); }
        catch (ApiFault refusal) when (refusal.Code == "session_in_use") { throw NativeSessionConnection.HandoffWaiting(); }
        await sessions.RequireHandoffTerminalAsync(id, releasedTurn, scope, ct).ConfigureAwait(false);
        await sessions.RequireHandoffGoalInactiveAsync(id, scope, ct).ConfigureAwait(false);
        await sessions.RequireHandoffQueueEmptyAsync(id, scope, ct).ConfigureAwait(false);
        try { return await messages.StartPreparedIdleSessionAsync(id, input, attachments, choices, scope, authority, ct).ConfigureAwait(false); }
        catch (ApiFault refusal) when (refusal.Code is "queue_waiting" or "session_state_changed") { throw NativeSessionConnection.HandoffWaiting(); }
    }

    private async Task<bool> AddNativeItem(string id, string operationId, JsonNode items, NativeReadScope scope, CommandContext authority, CancellationToken ct,
        JsonNode? metadata = null, bool inspectConsumed = false, bool confirmUnknown = true)
    {
        var request = new JsonObject { ["threadId"] = id, ["input"] = items.DeepClone(), ["clientUserMessageId"] = operationId };
        if (metadata is not null) request["responsesapiClientMetadata"] = metadata.DeepClone();
        var verify = Verify(scope, authority, ct);
        long? dispatchedAt = null;
        try
        {
            var result = await source.CommandAsync(scope, NativeCommand.AddQueueItem, request, () =>
            {
                verify();
                if (inspectConsumed) dispatchedAt = clock.GetUtcNow().ToUnixTimeMilliseconds();
            }, ct).ConfigureAwait(false);
            var item = Field(result, "queuedSubmission");
            if (NativeReadJson.Text(Field(item, "id")) is not { Length: > 0 and <= 128 } || NativeReadJson.Text(Field(item, "clientUserMessageId")) != operationId)
                throw Unknown("Queue acceptance could not be confirmed.");
        }
        catch (ApiFault failure) when (confirmUnknown && failure.Code == "command_outcome_unknown" && !ct.IsCancellationRequested)
        {
            var queue = await ConfirmNativeQueueItem(id, operationId, items, metadata, scope, authority, ct).ConfigureAwait(false);
            if (queue == AppendReadback.Missing && metadata is null && dispatchedAt is { } timestamp &&
                await ConfirmConsumedAppend(id, operationId, items, timestamp, scope, authority, ct).ConfigureAwait(false)) return true;
            if (queue != AppendReadback.Queued) throw;
        }
        return false;
    }

    private async Task RequireSessionQueueOwnerAsync(string id, NativeReadScope scope, JsonElement thread, bool separateDesktop, CancellationToken ct)
    {
        SubagentProjection.RequireWritable(thread);
        var owner = await Owner(id, scope, thread, ct).ConfigureAwait(false);
        var external = owners is not null && await owners.ExternalPhaseAsync(id, scope, thread, null, ct).ConfigureAwait(false) is not null;
        if (owner is not null || external != separateDesktop) throw new ApiFault(409, "queue_conflict", "The queue owner changed. Refresh it.");
    }

    private async Task MutateSession(string id, QueueMutationRequest input, NativeReadScope scope, CommandContext authority, CancellationToken ct, bool separateDesktop)
    {
        if (!separateDesktop) await sessions.PrepareAsync(id, scope, authority, ct).ConfigureAwait(false);
        var snapshot = await Read(id, scope, ct).ConfigureAwait(false);
        if (snapshot.Revision != input.ExpectedRevision) throw new ApiFault(409, "queue_conflict", "The queue changed. Refresh it.");
        // Complete admission and the potentially slow owner/context reads before the final queue comparison.
        // Desktop can change the queue independently of this local write lane.
        await Admit(scope, authority, ct).ConfigureAwait(false);
        var thread = await NativeThreadReads.Metadata(source, scope, id, ct).ConfigureAwait(false);
        await RequireSessionQueueOwnerAsync(id, scope, thread, separateDesktop, ct).ConfigureAwait(false);
        var current = separateDesktop ? await ReadSnapshot(id, scope, ct).ConfigureAwait(false) : null;
        var queue = current?.Source ?? await NativeQueue(id, scope, ct).ConfigureAwait(false);
        var rows = NativeQueueProjection.Source(queue);
        var revision = current is null ? NativeQueueProjection.QueueRevision(queue, true, null) : DesktopQueueProjection.QueueRevision(queue, current.Pending, false, canMutateLegacy: false);
        if (revision != snapshot.Revision) throw new ApiFault(409, "queue_conflict", "The queue changed. Refresh it.");
        if (current is not null && current.Pending.EnumerateArray().Any(row => NativeReadJson.Text(Field(row, "id")) == input.ItemId))
            throw DesktopCompatibilityFault.ExternalOwner(422);
        var item = rows.FirstOrDefault(row => NativeReadJson.Text(Field(row, "id")) == input.ItemId);
        if (item.ValueKind == JsonValueKind.Undefined) throw new ApiFault(409, "queue_item_unavailable", "The queued message was already removed or consumed.");
        if (input.Action == "remove")
        {
            var result = await source.CommandAsync(scope, NativeCommand.DeleteQueueItem, new { threadId = id, queuedSubmissionId = input.ItemId }, Verify(scope, authority, ct), ct).ConfigureAwait(false);
            var deleted = Field(result, "deleted"); if (deleted.ValueKind is not (JsonValueKind.True or JsonValueKind.False)) throw Unknown("Queue removal was not confirmed.");
            if (deleted.ValueKind == JsonValueKind.False) throw new ApiFault(409, "queue_item_unavailable", "The message was already consumed.");
        }
        else if (input.Action == "edit" && snapshot.Items.FirstOrDefault(row => row.Id == input.ItemId)?.Editable == true && NativeQueueProjection.Editable(Field(item, "input")) && input.Text is not null && Trim(input.Text).Length != 0)
        {
            var originalInput = Field(item, "input");
            var editedInput = NativeQueueProjection.Edit(originalInput, input.Text, Context(thread));
            var updatedBytes = Bytes(queue) - Bytes(originalInput) + NativeJson.Serialize(editedInput).LongLength;
            if (updatedBytes > NativeQueueProjection.ContextBytes) throw ContextFull();
            var result = await source.CommandAsync(scope, NativeCommand.UpdateQueueItem, new JsonObject { ["threadId"] = id, ["queuedSubmissionId"] = input.ItemId, ["input"] = editedInput }, Verify(scope, authority, ct), ct).ConfigureAwait(false);
            if (NativeReadJson.Text(Field(Field(result, "queuedSubmission"), "id")) != input.ItemId) throw Unknown("Queue editing was not confirmed.");
        }
        else if (input.Action == "move" && NativeQueueProjection.HasCompleteOrder(queue) && input.Index is >= 0 && input.Index < rows.Length)
        {
            var ids = rows.Select(row => NativeReadJson.Text(Field(row, "id"))!).ToList(); ids.Remove(input.ItemId!); ids.Insert(input.Index.Value, input.ItemId!);
            await source.CommandAsync(scope, NativeCommand.ReorderQueue, new { threadId = id, queuedSubmissionIds = ids }, Verify(scope, authority, ct), ct).ConfigureAwait(false);
        }
        else throw new ApiFault(400, "invalid_request", "Unsupported queue action.");
    }
    private async Task SendNowSession(string id, string itemId, string expectedRevision, NativeReadScope scope, CommandContext authority, IQueueClaimCheckpoints hooks, CancellationToken ct)
    {
        await sessions.PrepareAsync(id, scope, authority, ct).ConfigureAwait(false);
        var queue = await NativeQueue(id, scope, ct).ConfigureAwait(false);
        if (NativeQueueProjection.QueueRevision(queue, true, null) != expectedRevision) throw new ApiFault(409, "queue_conflict", "The queue changed. Refresh it.");
        var item = NativeQueueProjection.Source(queue).FirstOrDefault(row => NativeReadJson.Text(Field(row, "id")) == itemId);
        if (item.ValueKind == JsonValueKind.Undefined) throw new ApiFault(409, "queue_item_unavailable", "The queued message was already consumed.");
        var session = await sessions.ReadAsync(id, scope, ct).ConfigureAwait(false);
        await hooks.ReserveAsync(item).ConfigureAwait(false); await Admit(scope, authority, ct).ConfigureAwait(false);
        NativeSessionReading fresh;
        try { fresh = await sessions.ReadAsync(id, scope, ct).ConfigureAwait(false); }
        catch (ApiFault error) when (error.Code == "session_state_changed") { throw new ApiFault(409, "queue_conflict", "The running turn changed. Refresh the queue.", inner: error); }
        if (fresh.TurnId != session.TurnId) throw new ApiFault(409, "queue_conflict", "The running turn changed. Refresh the queue.");
        await RequireSessionQueueOwnerAsync(id, scope, fresh.Thread, false, ct).ConfigureAwait(false);
        var current = await NativeQueue(id, scope, ct).ConfigureAwait(false);
        if (NativeQueueProjection.QueueRevision(current, true, null) != expectedRevision)
            throw new ApiFault(409, "queue_conflict", "The message changed before delivery. Refresh the queue.");
        // The native queue/start RPC can start a turn before its row deletion fails.
        // Require a confirmed removal before transferring the original input.
        var result = await source.CommandAsync(scope, NativeCommand.DeleteQueueItem, new { threadId = id, queuedSubmissionId = itemId }, Verify(scope, authority, ct), ct).ConfigureAwait(false);
        if (Field(result, "deleted").ValueKind == JsonValueKind.False) throw new ApiFault(409, "queue_item_unavailable", "The queued message was already consumed.");
        // A malformed ACK cannot prove that deletion did not happen. Keep the
        // durable reserved original instead of turning ambiguity into its loss.
        if (Field(result, "deleted").ValueKind != JsonValueKind.True) throw Unknown("Queue removal was not confirmed. The original message is saved.");
        await hooks.ClaimedAsync().ConfigureAwait(false); await RecoverSession(id, item, true, scope, authority, ct, session).ConfigureAwait(false);
    }
    private async Task RecoverSession(string id, JsonElement item, bool immediate, NativeReadScope scope, CommandContext authority, CancellationToken ct, NativeSessionReading? captured = null)
    {
        await sessions.PrepareAsync(id, scope, authority, ct).ConfigureAwait(false);
        NativeSessionReading session;
        try { session = await sessions.ReadAsync(id, scope, ct).ConfigureAwait(false); }
        catch (ApiFault error) when (captured is not null && error.Code == "session_state_changed") { throw QueueTurnChanged(error); }
        if (captured is not null && session.TurnId != captured.TurnId)
            throw QueueTurnChanged();
        var clientId = Field(item, "recoveryClientId"); if (clientId.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined) clientId = Field(item, "clientUserMessageId");
        var parameters = new JsonObject { ["threadId"] = id, ["input"] = NativeJson.Own(Field(item, "input")), ["clientUserMessageId"] = NativeJson.Own(clientId) };
        await Admit(scope, authority, ct).ConfigureAwait(false);
        if (!immediate)
        {
            var recoveryId = NativeReadJson.Text(clientId) ?? throw new ApiFault(409, "queue_recovery_unavailable", "The saved message has no client identity.");
            var input = parameters["input"]!;
            var metadata = NativeJson.Own(Field(item, "responsesapiClientMetadata"));
            var queue = await NativeQueue(id, scope, ct).ConfigureAwait(false);
            RequireNativeAppendBudget(queue, recoveryId, input, metadata);
            // A row already present under this identity cannot prove this append was accepted.
            var freshIdentity = !NativeQueueProjection.Source(queue).Any(row => NativeReadJson.Text(Field(row, "clientUserMessageId")) == recoveryId);
            await AddNativeItem(id, recoveryId, input, scope, authority, ct, metadata, confirmUnknown: freshIdentity).ConfigureAwait(false);
        }
        else if (session.TurnId is { } turn)
        {
            parameters["expectedTurnId"] = turn;
            JsonElement result;
            try { result = await source.CommandAsync(scope, NativeCommand.SteerTurn, parameters, Verify(scope, authority, ct), ct).ConfigureAwait(false); }
            catch (ApiFault error) when (captured is not null && error.Code == "session_state_changed") { throw QueueTurnChanged(error); }
            if (NativeReadJson.Text(Field(result, "turnId")) != turn) throw Unknown("Delivery was not confirmed.");
        }
        else
        {
            var result = await source.CommandAsync(scope, NativeCommand.StartTurn, parameters, Verify(scope, authority, ct), ct).ConfigureAwait(false);
            if (NativeReadJson.Text(Field(Field(result, "turn"), "id")) is null) throw Unknown("Delivery was not confirmed.");
        }
    }

    private static ApiFault QueueTurnChanged(ApiFault? cause = null) =>
        new(409, "queue_conflict", "The running turn changed. The original message is saved.", false, cause);
}
