using System.Text.Json;
using CodexMobile.Contracts;
using CodexMobile.Core;
using CodexMobile.Core.Commands;
using CodexMobile.Infrastructure.Codex.Composer;
using CodexMobile.Infrastructure.Codex.History;
using CodexMobile.Infrastructure.Codex.Observation;
using CodexMobile.Infrastructure.Codex.Subagents;
using static CodexMobile.Infrastructure.Codex.NativeReadJson;

namespace CodexMobile.Infrastructure.Codex.Chats;

/// <summary>Edits a paginated chat controlled by the shared App Server.</summary>
public sealed class NativeEditMessage(NativeSourceContext context, NativeSessionConnection sessions, Action<string, string>? invalidate = null)
    : IEditMessageSource, IAsyncDisposable
{
    private const int PageSize = 25;
    private const int MaximumPages = 20;
    private const int ConfirmPageSize = 8;
    private const int ConfirmPages = 4;
    private const int ConfirmAttempts = 12;
    private readonly NativeActionLifetime actions = new();

    private sealed record Turn(string Id, string Fingerprint);
    private sealed record Target(EditMessagePreview Preview, JsonElement Content, Turn? Predecessor, string? PredecessorItem,
        Turn[] Removed, string? LatestItem);

    public Task<EditMessagePreview> PreviewEditMessageAsync(string id, string turnId, string messageId, string epoch, CancellationToken ct) =>
        actions.Run(async token => (await ReadTarget(id, turnId, messageId, context.Capture(epoch), token).ConfigureAwait(false)).Preview, ct);

    public Task<Func<Action, Task>> PrepareEditMessageAsync(string id, EditMessageRequest request, string epoch, CancellationToken ct) =>
        actions.Run(async token =>
        {
            var scope = context.Capture(epoch);
            try { await CheckTarget(token).ConfigureAwait(false); }
            catch (Exception failure) { throw PreDispatchRetry.From(failure); }
            return (Func<Action, Task>)(async check =>
            {
                var revertDispatched = false;
                try
                {
                    await actions.Run(async owned =>
                    {
                        using var exclusive = sessions.HoldMessageEdit(id, scope);
                        check();
                        await context.RequireAsync(scope, owned).ConfigureAwait(false);
                        var target = await CheckTarget(owned).ConfigureAwait(false);
                        if (await RequireQuiet(id, scope, allowUnloaded: true, owned).ConfigureAwait(false))
                        {
                            await context.CommandAsync(scope, NativeCommand.ResumeThread,
                                new { threadId = id, excludeTurns = true }, check, owned).ConfigureAwait(false);
                            await RequireQuiet(id, scope, allowUnloaded: false, owned).ConfigureAwait(false);
                            target = await CheckTarget(owned).ConfigureAwait(false);
                        }
                        var input = NativeEditInput.Replace(target.Content, request.Text);
                        await RequireQuiet(id, scope, allowUnloaded: false, owned).ConfigureAwait(false);
                        if (await LastItem(id, target.Removed[0].Id, scope, owned).ConfigureAwait(false) != target.LatestItem)
                            throw Stale();
                        await RequireLatest(id, scope, target.Removed[0], owned).ConfigureAwait(false);
                        var reverted = await context.CommandAsync(scope, NativeCommand.RevertThread,
                            new { threadId = id, beforeTurnId = request.TurnId }, () =>
                            {
                                check();
                                revertDispatched = true;
                            }, owned).ConfigureAwait(false);
                        if (!RevertAcknowledged(id, target, reverted)) throw Unknown();

                        await StartReplacement(id, request, input, target, scope, check, owned).ConfigureAwait(false);
                        return true;
                    }, CancellationToken.None).ConfigureAwait(false);
                }
                catch (ApiFault failure) when (failure.Code == "edit_revert_refused")
                { throw new ApiFault(501, "not_supported", failure.Message); }
                catch (Exception failure) when (!revertDispatched && failure is not PreDispatchRetry) { throw PreDispatchRetry.From(failure); }
                catch (Exception failure) when (revertDispatched && failure is not ApiFault { Code: "command_outcome_unknown" or "edit_message_resend_required" })
                { throw Unknown(); }
                finally
                {
                    if (revertDispatched)
                    {
                        try { invalidate?.Invoke(id, epoch); }
                        catch (ApiFault failure) when (failure.Code == "source_changed") { }
                    }
                }
            });

            async Task<Target> CheckTarget(CancellationToken token)
            {
                var target = await ReadTarget(id, request.TurnId, request.MessageId, scope, token).ConfigureAwait(false);
                if (!string.Equals(target.Preview.Revision, request.Revision, StringComparison.Ordinal)) throw Stale();
                return target;
            }
        }, ct);

    private async Task<Target> ReadTarget(string id, string targetId, string messageId, NativeReadScope scope, CancellationToken ct)
    {
        await RequireQuiet(id, scope, allowUnloaded: true, ct).ConfigureAwait(false);
        var (suffix, previous) = await ReadSuffix(id, targetId, scope, ct).ConfigureAwait(false);
        var first = await ReadItem(id, targetId, "asc", scope, ct).ConfigureAwait(false);
        if (Text(Field(first, "id")) != messageId || !NativeEditInput.TryRead(first, out var content))
            throw new ApiFault(409, "edit_message_unavailable", "Only the original supported user input in a finished turn can be edited.");
        var tail = await LastItem(id, suffix[0].Id, scope, ct).ConfigureAwait(false);
        var previousTail = previous is null ? null : await LastItem(id, previous.Id, scope, ct).ConfigureAwait(false);
        await RequireLatest(id, scope, suffix[0], ct).ConfigureAwait(false);
        var revision = Revision(new { scope.Epoch, id, targetId, messageId, suffix, previous, previousTail, tail, first = Revision(first) });
        return new(new(revision, suffix.Length - 1), content, previous, previousTail, suffix, tail);
    }

    private async Task<(Turn[] Suffix, Turn? Previous)> ReadSuffix(string id, string targetId, NativeReadScope scope, CancellationToken ct)
    {
        var result = new List<Turn>();
        var seenTurns = new HashSet<string>(StringComparer.Ordinal);
        var seenCursors = new HashSet<string>(StringComparer.Ordinal);
        string? cursor = null;
        var found = false;
        for (var page = 0; page < MaximumPages; page++)
        {
            var reply = await Turns(id, PageSize, cursor, scope, ct).ConfigureAwait(false);
            var rows = Page(reply, PageSize);
            foreach (var row in rows)
            {
                var turn = ReadTurn(row);
                if (!seenTurns.Add(turn.Id) || !NativeEditInput.Terminal(row)) throw Stale();
                if (found) return (result.ToArray(), turn);
                result.Add(turn);
                found = turn.Id == targetId;
            }
            cursor = Cursor(reply, "nextCursor");
            if (cursor is null)
                return found ? (result.ToArray(), null) : throw Stale();
            if (rows.Length == 0 || !seenCursors.Add(cursor)) throw Stale();
        }
        throw new ApiFault(409, "edit_message_unavailable", "The affected history is too large to verify for editing.");
    }

    // Returns true only for the unloaded case. An explicit, approved edit can
    // resume it through the App Server's own writer admission before any revert.
    private async Task<bool> RequireQuiet(string id, NativeReadScope scope, bool allowUnloaded, CancellationToken ct)
    {
        var thread = await NativeThreadReads.Metadata(context, scope, id, ct).ConfigureAwait(false);
        SubagentProjection.RequireWritable(thread);
        if (!NativeEditInput.SupportedThread(thread))
            throw new ApiFault(501, "not_supported", "Editing requires persistent paginated chat history.");
        var unloaded = allowUnloaded && NativeThreadReads.QuietRuntime(thread, "notLoaded");
        if (!unloaded && !NativeThreadReads.QuietRuntime(thread, "idle")) throw Busy();
        var queue = await context.ReadAsync(scope, "thread/queue/list", new { threadId = id, limit = 20 }, ct).ConfigureAwait(false);
        if (Page(queue, 20).Length != 0 || Cursor(queue, "nextCursor") is not null) throw Busy();
        var goal = GoalProjection.Project(id, await context.ReadAsync(scope, "thread/goal/get", new { threadId = id }, ct).ConfigureAwait(false));
        if (!goal.GoalKnown || goal.Goal?.Status == "active") throw Busy();
        return unloaded;
    }

    private Task<JsonElement> Turns(string id, int limit, string? cursor, NativeReadScope scope, CancellationToken ct) =>
        context.ReadAsync(scope, "thread/turns/list",
            new { threadId = id, limit, cursor, sortDirection = "desc", itemsView = "notLoaded" }, ct);

    private async Task RequireLatest(string id, NativeReadScope scope, Turn? expected, CancellationToken ct)
    {
        var reply = await Turns(id, 1, null, scope, ct).ConfigureAwait(false);
        var rows = Page(reply, 1);
        if (expected is null ? rows.Length != 0 || Cursor(reply, "nextCursor") is not null :
            rows.Length != 1 || ReadTurn(rows[0]) != expected || !NativeEditInput.Terminal(rows[0]))
            throw Stale();
    }

    private async Task<JsonElement> ReadItem(string id, string turnId, string order, NativeReadScope scope, CancellationToken ct)
    {
        var reply = await context.ReadAsync(scope, "thread/items/list",
            new { threadId = id, turnId, limit = 1, sortDirection = order }, ct).ConfigureAwait(false);
        var rows = Page(reply, 1);
        TimelineProjection.ValidateTurnScope(turnId, rows);
        return rows.Length == 0 ? default : LiveActivityProjection.Item(rows[0]);
    }

    private async Task<string?> LastItem(string id, string turnId, NativeReadScope scope, CancellationToken ct)
    {
        var item = await ReadItem(id, turnId, "desc", scope, ct).ConfigureAwait(false);
        if (item.ValueKind == JsonValueKind.Undefined) return null;
        if (!LiveActivityProjection.SourceId(Text(Field(item, "id")))) throw Stale();
        return Revision(item);
    }

    private static bool RevertAcknowledged(string id, Target target, JsonElement reply)
    {
        var thread = Field(reply, "thread");
        return Text(Field(thread, "id")) == id && Field(thread, "turns") is { ValueKind: JsonValueKind.Array } turns &&
            turns.GetArrayLength() == 0 &&
            (target.Predecessor is null ? Field(reply, "turnsBackwardsCursor").ValueKind == JsonValueKind.Null :
                IsCursor(Field(reply, "turnsBackwardsCursor"))) &&
            (Field(reply, "itemsBackwardsCursor").ValueKind == JsonValueKind.Null || IsCursor(Field(reply, "itemsBackwardsCursor")));
    }

    private async Task StartReplacement(string id, EditMessageRequest request, object input, Target target, NativeReadScope scope, Action check, CancellationToken ct)
    {
        var startDispatched = false;
        try
        {
            await context.RequireAsync(scope, ct).ConfigureAwait(false);
            await RequireQuiet(id, scope, allowUnloaded: false, ct).ConfigureAwait(false);
            if (target.Predecessor is { } predecessor &&
                await LastItem(id, predecessor.Id, scope, ct).ConfigureAwait(false) != target.PredecessorItem)
                throw Stale();
            await RequireLatest(id, scope, target.Predecessor, ct).ConfigureAwait(false);
            var response = await context.CommandAsync(scope, NativeCommand.StartTurn,
                new { threadId = id, input, clientUserMessageId = request.OperationId }, () =>
                {
                    check();
                    startDispatched = true;
                }, ct).ConfigureAwait(false);
            var turn = Field(response, "turn");
            var newId = Text(Field(turn, "id"));
            if (newId is null || !Identifier(newId) ||
                (Text(Field(turn, "status")) != "inProgress" && !NativeEditInput.Terminal(turn)) ||
                newId == target.Predecessor?.Id || target.Removed.Any(candidate => candidate.Id == newId))
                throw Unknown("owner_ack_invalid");
            await ConfirmStarted(id, newId, request, scope, ct).ConfigureAwait(false);
        }
        catch (Exception failure) when (!startDispatched || failure is ApiFault { OwnerDiagnostic: "native_start_refused" })
        {
            throw new ApiFault(409, "edit_message_resend_required", "The chat history was updated, but the replacement did not start. Refresh and keep your edited text.", inner: failure);
        }
        catch (Exception failure) when (failure is not ApiFault { Code: "command_outcome_unknown" }) { throw Unknown(); }
    }

    private async Task ConfirmStarted(string id, string turnId, EditMessageRequest request, NativeReadScope scope, CancellationToken ct)
    {
        // The native start response also represents a steer if another client
        // won the start race. Its new history can lag the acknowledgement.
        // Retrying reads is safe, but only the exact initiating item proves a send.
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(ct);
        budget.CancelAfter(TimeSpan.FromSeconds(8));
        try
        {
            for (var attempt = 0; attempt < ConfirmAttempts; attempt++)
            {
                budget.Token.ThrowIfCancellationRequested();
                try
                {
                    if (await HasInitiatingItem(id, turnId, request, scope, budget.Token).ConfigureAwait(false))
                        return;
                }
                catch (ApiFault failure) when (ConfirmReadPending(failure)) { context.Check(scope); }
                if (attempt + 1 == ConfirmAttempts) break;

                // The native turn summary can populate newly stored items that the
                // exact item page does not expose yet. Only the item page is proof.
                try
                {
                    await context.ReadAsync(scope, "thread/turns/list",
                        new { threadId = id, limit = 1, sortDirection = "desc", itemsView = "summary", deferImages = true },
                        budget.Token).ConfigureAwait(false);
                }
                catch (ApiFault failure) when (ConfirmReadPending(failure)) { context.Check(scope); }
                await Task.Delay(TimeSpan.FromMilliseconds(Math.Min(750, 150 * (attempt + 1))), budget.Token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw Unknown("owner_transport"); }
        throw Unknown("owner_transport");
    }

    private static bool ConfirmReadPending(ApiFault failure) =>
        failure is { Status: 503, Code: "codex_read_failed" or "source_busy" };

    private async Task<bool> HasInitiatingItem(string id, string turnId, EditMessageRequest request, NativeReadScope scope, CancellationToken ct)
    {
        string? cursor = null;
        var seenCursors = new HashSet<string>(StringComparer.Ordinal);
        var seenItems = new HashSet<string>(StringComparer.Ordinal);
        for (var page = 0; page < ConfirmPages; page++)
        {
            var reply = await context.ReadAsync(scope, "thread/items/list",
                new { threadId = id, turnId, limit = ConfirmPageSize, sortDirection = "asc", cursor }, ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            var rows = Page(reply, ConfirmPageSize);
            TimelineProjection.ValidateTurnScope(turnId, rows);
            foreach (var row in rows)
            {
                var item = LiveActivityProjection.Item(row);
                var itemId = Text(Field(item, "id"));
                var type = Text(Field(item, "type"));
                if (!LiveActivityProjection.SourceId(itemId) || type is null || !seenItems.Add(itemId!))
                    throw Unknown("owner_ack_invalid");
                if (type == "steeringUserMessage") throw Unknown("owner_ack_invalid");
                if (type != "userMessage") continue;
                var clientId = Text(Field(item, "clientId"));
                var content = Field(item, "content");
                if (clientId is not null && clientId != request.OperationId) throw Unknown("owner_ack_invalid");
                if (clientId is null || (content.ValueKind == JsonValueKind.Array && content.GetArrayLength() == 0)) return false;
                if (content.ValueKind != JsonValueKind.Array ||
                    Text(Field(content[0], "type")) != "text" || Text(Field(content[0], "text")) != request.Text)
                    throw Unknown("owner_ack_invalid");
                return true;
            }
            cursor = Cursor(reply, "nextCursor");
            if (cursor is null) return false;
            if (rows.Length == 0 || !seenCursors.Add(cursor)) throw Unknown("owner_ack_invalid");
        }
        // Additional leading rows would exceed the proof read budget.
        throw Unknown("owner_ack_invalid");
    }

    private static Turn ReadTurn(JsonElement item) =>
        Text(Field(item, "id")) is { } id && Identifier(id) ? new(id, Revision(item)) : throw Stale();

    private static JsonElement[] Page(JsonElement reply, int limit)
    {
        var rows = Field(reply, "data");
        if (rows.ValueKind != JsonValueKind.Array || rows.GetArrayLength() > limit || Bytes(reply) > 4 * 1024 * 1024) throw Stale();
        return rows.EnumerateArray().ToArray();
    }

    private static bool IsCursor(JsonElement value) => Text(value) is { Length: > 0 and <= 4096 } cursor && !cursor.Any(char.IsControl);
    private static string? Cursor(JsonElement reply, string name)
    {
        var cursor = Field(reply, name);
        return cursor.ValueKind == JsonValueKind.Null ? null : IsCursor(cursor) ? Text(cursor) : throw Stale();
    }

    private static ApiFault Stale() => new(409, "edit_message_stale", "The chat history changed or could not be verified. Refresh before editing.");
    private static ApiFault Busy() => new(409, "edit_message_busy", "Wait for the chat and its queue to become idle before editing.", true);
    private static ApiFault Unknown(string? diagnostic = null) =>
        new(504, "command_outcome_unknown", "The edit has an unknown outcome. Refresh the chat before taking another action.")
        { OwnerDiagnostic = diagnostic };
    public ValueTask DisposeAsync() => actions.DisposeAsync();
}
