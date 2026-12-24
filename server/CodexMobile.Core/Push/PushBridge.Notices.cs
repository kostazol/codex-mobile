using System.Text.Json.Nodes;

namespace CodexMobile.Core.Push;

public sealed partial class PushBridge
{
    private const int NoticeCapacity = 2048;

    // Each entry belongs to a concrete registration and source identity. The
    // same state commit contains its encrypted outbox admission, so a restart
    // can still retire an alert whose relay call had already completed.
    private JsonArray? NoticeRows => State["notices"] as JsonArray;
    private JsonObject[] Notices() => NoticeRows?.OfType<JsonObject>().ToArray() ?? [];

    private void RemoveNotices(Func<JsonObject, bool> predicate)
    {
        if (NoticeRows is not { } rows) return;
        foreach (var row in Notices().Where(predicate)) rows.Remove(row);
        if (rows.Count == 0) State.Remove("notices");
    }

    private static string NoticeKey(JsonObject device) => PushProtocol.Digest(Text(device["key"])!);

    private JsonObject NewDelivery(string id, string binding, JsonObject device, PushEvent value) => new()
    {
        ["deviceId"] = id, ["bindingId"] = binding, ["eventId"] = value.EventId,
        ["sealed"] = PushSealing.Seal(Text(device["key"])!, binding, value, serverId(), Now),
        ["expiresAt"] = Now + 3600000, ["retryAt"] = 0, ["attempts"] = 0
    };

    private void TrackNotice(string id, JsonObject device, PushEvent value)
    {
        if (NoticeRows is not { } rows) State["notices"] = rows = new JsonArray();
        if (Notices().Any(row => Text(row["deviceId"]) == id && Text(row["eventId"]) == value.EventId)) return;
        if (rows.Count >= NoticeCapacity) rows.RemoveAt(0);
        rows.Add(new JsonObject
        {
            ["deviceId"] = id, ["registration"] = NoticeKey(device), ["kind"] = value.Kind, ["threadId"] = value.ThreadId,
            ["eventId"] = value.EventId, ["turnId"] = value.TurnId, ["questionId"] = value.QuestionId,
            ["accountEpoch"] = value.AccountEpoch, ["sourceEpoch"] = value.SourceEpoch ?? sourceEpoch?.Invoke() ?? serverId(), ["admittedAt"] = Now
        });
    }

    private bool CurrentNotice(JsonObject row) => Text(row["deviceId"]) is { } id && authorized(id) &&
        Device(Devices, id) is { } device && NoticeKey(device) == Text(row["registration"]);

    private bool PendingNotice(JsonObject row, string epoch) => Text(row["sourceEpoch"]) == epoch && CurrentNotice(row)
        && row["retired"] is null && diagnosticChats?.Suppresses(Text(row["threadId"])) != true;

    private static PushEvent NoticeEvent(JsonObject row) => new(Text(row["kind"])!, Text(row["threadId"]), Text(row["eventId"])!,
        TurnId: Text(row["turnId"]), QuestionId: Text(row["questionId"]), AccountEpoch: Text(row["accountEpoch"]));

    public Task<PushEvent[]> QuestionNoticesAsync(string sourceEpoch) => !Configured ? Task.FromResult(Array.Empty<PushEvent>()) : Own(() => Serialized(() =>
        Task.FromResult(Notices().Where(row => PendingNotice(row, sourceEpoch) && Text(row["kind"]) == "input" && Text(row["questionId"]) is not null)
            .Select(NoticeEvent).Distinct().ToArray())));

    public Task RetireAsync(string threadId, string sourceEpoch, long observedAt, Func<PushEvent, bool> retired, Func<Task<bool>> admit) =>
        !Configured ? Task.CompletedTask : Own(() => Serialized(async () =>
        {
            var selected = Notices().Where(row => Text(row["threadId"]) == threadId && PendingNotice(row, sourceEpoch) &&
                Number(row["admittedAt"]) <= observedAt && retired(NoticeEvent(row))).ToArray();
            if (selected.Length == 0 || !await admit().ConfigureAwait(false)) return true;
            foreach (var row in selected) row["retired"] = true;
            FlushDismissals();
            await Save().ConfigureAwait(false);
            return true;
        }));

    private void FlushDismissals()
    {
        RemoveNotices(row => !CurrentNotice(row) || diagnosticChats?.Suppresses(Text(row["threadId"])) == true);
        if (NoticeRows is null) return;
        foreach (var id in Seen.Where(row => Number(row.Value) < Now).Select(row => row.Key).ToArray()) Seen.Remove(id);
        foreach (var row in Notices().Where(row => row["retired"] is not null))
        {
            var id = Text(row["deviceId"])!; var target = Text(row["eventId"])!; var device = Device(Devices, id)!;
            // Cancel local retries even when there is no immediate room for
            // the control event. An in-flight FCM event can still arrive, so
            // the phone also gets the exact target ID as a tombstone.
            RemoveOutbox(item => Text(item["deviceId"]) == id && Text(item["eventId"]) == target);
            var dismissal = PushProtocol.Digest("dismiss:" + target);
            var hash = PushProtocol.Digest(id + ":" + dismissal);
            if (Number(Seen[hash]) == 0)
            {
                if (Outbox.Count >= 256 || Seen.Count >= 10000) continue;
                var value = new PushEvent("dismiss", Text(row["threadId"]), dismissal, TargetEventId: target, AccountEpoch: Text(row["accountEpoch"]));
                var delivery = NewDelivery(id, Text(device["bindingId"])!, device, value);
                delivery["kind"] = "dismiss";
                if (diagnosticChats is not null) delivery["threadKey"] = DiagnosticChats.ThreadKey(value.ThreadId!);
                Outbox.Add(delivery);
                Seen[hash] = Now + 2L * 86400000;
            }
            NoticeRows!.Remove(row);
        }
        if (NoticeRows is { Count: 0 }) State.Remove("notices");
    }
}
