namespace CodexMobile.Core.Attachments;

public sealed partial class AttachmentStore
{
    private int nextPinGroup, nextRefusalPin, nextConfirmedPin;
    private static bool ValidOrigin(AttachmentPinOrigin origin) => origin.OperationId is not null && origin.PayloadHash is not null && Match(origin.OperationId, "^[a-fA-F0-9]{8}(?:-[a-fA-F0-9]{4}){3}-[a-fA-F0-9]{12}$") && Match(origin.PayloadHash, "^[a-f0-9]{24}$");
    public Task<string> PinAsync(string scope, string[] ids, string threadId, string clientId, AttachmentPinOrigin? origin = null) => Own(async () =>
    {
        var token = newId(); if (ids.Length == 0) return token;
        if (ids.Length > 8 || !Match(threadId, "^[a-zA-Z0-9_-]{1,128}$") || !Match(clientId, "^[a-zA-Z0-9_-]{1,128}$") || origin is not null && !ValidOrigin(origin)) throw new ApiFault(400, "invalid_attachment_pin", "Invalid queued attachment reference.");
        await InitializeAsync().ConfigureAwait(false);
        return await MutateAsync(async () =>
        {
            var owned = ids.Distinct(StringComparer.Ordinal).Select(id => entries.Values.FirstOrDefault(entry => entry.Scope == scope && entry.Data.Id == id)).ToArray();
            if (owned.Any(entry => entry is null || Expired(entry))) throw new ApiFault(404, "attachment_unavailable", "A queued attachment expired or belongs to another device.");
            foreach (var value in owned)
            {
                var entry = value!;
                if (entry.Pins?.Any(pin => pin.ThreadId == threadId && pin.ClientUserMessageId == clientId) != true && entry.Pins is { Count: >= 32 }) throw new ApiFault(507, "attachment_pin_limit", "This attachment is already retained by too many queued messages.");
            }
            foreach (var value in owned)
            {
                var entry = value!; entry.Pins ??= [];
                var index = entry.Pins.FindIndex(pin => pin.ThreadId == threadId && pin.ClientUserMessageId == clientId);
                var pin = new AttachmentPin(threadId, clientId, false, token) { Origin = origin };
                if (index >= 0) entry.Pins[index] = entry.Pins[index] with { Confirmed = false, Token = token, Origin = origin }; else entry.Pins.Add(pin);
            }
            await SaveAsync().ConfigureAwait(false); return token;
        }).ConfigureAwait(false);
    });
    public Task<string> RearmPinsAsync(string scope, string threadId, string clientId, string? recoveryClientId = null) => Own(async () =>
    {
        await InitializeAsync().ConfigureAwait(false); var token = newId();
        var restoredId = recoveryClientId ?? clientId;
        return await MutateAsync(async () =>
        {
            var changed = false;
            foreach (var entry in entries.Values.Where(entry => OwnsRecoveryPinScope(scope, entry.Scope, recoveryClientId is not null))) if (entry.Pins is { } pins)
                for (var index = 0; index < pins.Count; index++) if (pins[index] is { } pin && pin.ThreadId == threadId && (pin.ClientUserMessageId == clientId || pin.ClientUserMessageId == restoredId))
                {
                    pins[index] = pin with { ClientUserMessageId = restoredId, Confirmed = false, Token = token, Origin = null };
                    changed = true;
                }
            if (changed) await SaveAsync().ConfigureAwait(false); return token;
        }).ConfigureAwait(false);
    });
    public Task ConfirmPinAsync(string scope, string threadId, string clientId, string? reservation = null, bool recovered = false) => Own(async () =>
    {
        await InitializeAsync().ConfigureAwait(false);
        return await MutateAsync(async () =>
        {
            var changed = false;
            foreach (var entry in entries.Values.Where(entry => OwnsRecoveryPinScope(scope, entry.Scope, recovered && !string.IsNullOrEmpty(reservation)))) if (entry.Pins is { } pins)
                for (var index = 0; index < pins.Count; index++) if (pins[index] is { } pin && pin.ThreadId == threadId && pin.ClientUserMessageId == clientId && (string.IsNullOrEmpty(reservation) || pin.Token == reservation) && !pin.Confirmed) { pins[index] = pin with { Confirmed = true }; changed = true; }
            if (changed) await SaveAsync().ConfigureAwait(false); return true;
        }).ConfigureAwait(false);
    });
    // Recovery operates on an exact native submission in the paired account. Its
    // upload can still belong to the phone that originally queued the message.
    private static bool OwnsRecoveryPinScope(string scope, string entryScope, bool recovered)
    {
        if (!recovered) return scope == entryScope;
        var separator = scope.LastIndexOf(':');
        return scope == entryScope || separator > 0 && entryScope.StartsWith(scope[..(separator + 1)], StringComparison.Ordinal);
    }
    public Task UnpinAsync(string scope, string threadId, string clientId, string? reservation = null) => Own(async () =>
    {
        await InitializeAsync().ConfigureAwait(false);
        return await MutateAsync(async () =>
        {
            var changed = false;
            foreach (var entry in entries.Values.Where(entry => entry.Scope == scope)) if (entry.Pins is { Count: > 0 } pins)
            {
                var kept = pins.Where(pin => pin.ThreadId != threadId || pin.ClientUserMessageId != clientId || !string.IsNullOrEmpty(reservation) && pin.Token != reservation).ToList();
                if (kept.Count != pins.Count) { entry.Pins = kept; changed = true; }
            }
            if (changed) await SaveAsync().ConfigureAwait(false); return true;
        }).ConfigureAwait(false);
    });
    public Task RetainAsync(string scope, string[] ids) => Own(async () =>
    {
        if (ids.Length == 0) return true;
        await InitializeAsync().ConfigureAwait(false);
        return await MutateAsync(async () =>
        {
            var found = ids.Select(id => entries.Values.FirstOrDefault(entry => entry.Scope == scope && entry.Data.Id == id)).ToArray();
            if (ids.Length > 8 || found.Any(entry => entry is null)) throw new ApiFault(404, "attachment_unavailable", "An attachment is no longer available.");
            foreach (var entry in found) { entry!.Retained = true; retentionPending.Add(entry.Data.Id); }
            await SaveAsync().ConfigureAwait(false); return true;
        }).ConfigureAwait(false);
    });
    public Task RetainObservedAsync(string epoch, string[] paths) => Own(async () =>
    {
        await InitializeAsync().ConfigureAwait(false);
        var observed = new HashSet<string>(StringComparer.Ordinal);
        foreach (var path in paths.Where(value => value is not null && value.Length <= 4096).Take(256))
        {
            // Node's lexical resolve accepts strings that the platform path API
            // rejects. Such an unknown reference cannot identify a valid stored
            // file, and must not prevent retention of another exact known path.
            try { observed.Add(files.NormalizePath(path)); }
            catch (Exception error) when (error is ArgumentException or NotSupportedException or PathTooLongException) { }
        }
        return await MutateAsync(async () =>
        {
            var changed = false;
            foreach (var entry in entries.Values) if (entry.Retained != true && entry.Scope.StartsWith(epoch + ":", StringComparison.Ordinal) && observed.Contains(files.NormalizePath(entry.Data.Path))) { entry.Retained = true; retentionPending.Add(entry.Data.Id); changed = true; }
            if (changed) await SaveAsync().ConfigureAwait(false); return true;
        }).ConfigureAwait(false);
    });
    private sealed record PinReference(string Key, string Scope, AttachmentPin Pin);
    public Task ReconcilePinsAsync(Func<string, string, Task<AttachmentQueuePresence>> probe) => Own(async () =>
    {
        await InitializeAsync().ConfigureAwait(false);
        var references = await SerializeAsync(() => Task.FromResult(entries.SelectMany(pair => (pair.Value.Pins ?? []).Select(pin => new PinReference(pair.Key, pair.Value.Scope, pin))).ToArray())).ConfigureAwait(false);
        var groups = references.Select(value => (value.Scope, value.Pin.ThreadId)).Distinct().ToArray();
        var selected = Rotate(groups, ref nextPinGroup, 8);
        foreach (var (scope, thread) in selected)
        {
            AttachmentQueuePresence state;
            try { state = await probe(scope, thread).ConfigureAwait(false); if (state.ClientUserMessageIds is null || state.ClientUserMessageIds.Length > 1024 || state.ClientUserMessageIds.Any(id => id is null || id.Length > 128)) continue; } catch { continue; }
            var present = state.ClientUserMessageIds.ToHashSet(StringComparer.Ordinal);
            await MutateAsync(async () =>
            {
                var changed = false;
                foreach (var reference in references.Where(reference => reference.Scope == scope && reference.Pin.ThreadId == thread))
                {
                    if (!entries.TryGetValue(reference.Key, out var entry) || entry.Scope != scope || entry.Pins is not { } pins) continue;
                    var index = pins.FindIndex(pin => pin.Token == reference.Pin.Token); if (index < 0) continue;
                    var pin = pins[index];
                    if (present.Contains(pin.ClientUserMessageId)) { if (!pin.Confirmed) { pins[index] = pin with { Confirmed = true }; changed = true; } }
                    else if (state.SafeToRelease && reference.Pin.Confirmed && pin.Confirmed) { entry.Pins = pins.Where(value => value.Token != pin.Token).ToList(); changed = true; }
                }
                if (changed) await SaveAsync().ConfigureAwait(false); return true;
            }).ConfigureAwait(false);
        }
        return true;
    });
    public Task<RefusedPinResult> ReconcileRefusedPinsAsync(Func<string, AttachmentPinOrigin, Task<bool>> probe) => Own(async () =>
    {
        await InitializeAsync().ConfigureAwait(false);
        var references = await SerializeAsync(() => Task.FromResult(entries.SelectMany(pair => (pair.Value.Pins ?? []).Where(pin => !pin.Confirmed && pin.Origin is not null).Select(pin => new PinReference(pair.Key, pair.Value.Scope, pin))).ToArray())).ConfigureAwait(false);
        var selected = Rotate(references, ref nextRefusalPin, 64); var refused = new List<PinReference>(); var examined = 0;
        foreach (var reference in selected) { examined++; try { if (await probe(reference.Scope, reference.Pin.Origin!).ConfigureAwait(false)) refused.Add(reference); } catch { break; } }
        if (refused.Count == 0) return new(examined, 0);
        return await MutateAsync(async () =>
        {
            var released = 0;
            foreach (var reference in refused)
            {
                if (!entries.TryGetValue(reference.Key, out var entry) || entry.Scope != reference.Scope || entry.Pins is not { } pins) continue;
                var origin = reference.Pin.Origin!;
                var pin = pins.FirstOrDefault(pin => pin.Token == reference.Pin.Token && !pin.Confirmed && pin.Origin is { } current && current.OperationId == origin.OperationId && current.PayloadHash == origin.PayloadHash);
                if (pin is null) continue; pins.Remove(pin); released++;
            }
            if (released > 0) await SaveAsync().ConfigureAwait(false); return new RefusedPinResult(examined, released);
        }).ConfigureAwait(false);
    });
    public Task<ConfirmedPinResult> ReconcileConfirmedPinsAsync(Func<string, string, string, Task<AttachmentDeliveryEvidence>> probe) => Own<ConfirmedPinResult>(async () =>
    {
        await InitializeAsync().ConfigureAwait(false);
        var groups = await SerializeAsync(() => Task.FromResult(entries.SelectMany(pair => (pair.Value.Pins ?? []).Where(pin => pin.Confirmed).Select(pin => new PinReference(pair.Key, pair.Value.Scope, pin))).GroupBy(value => (value.Scope, value.Pin.ThreadId, value.Pin.ClientUserMessageId)).Select(group => group.ToArray()).ToArray())).ConfigureAwait(false);
        var selected = Rotate(groups, ref nextConfirmedPin, 2); var released = 0; var retained = 0;
        foreach (var group in selected)
        {
            var first = group[0]; AttachmentDeliveryEvidence evidence;
            try { evidence = await probe(first.Scope, first.Pin.ThreadId, first.Pin.ClientUserMessageId).ConfigureAwait(false); } catch { continue; }
            if (evidence is not (AttachmentDeliveryEvidence.Delivered or AttachmentDeliveryEvidence.Absent)) continue;
            var counts = await MutateAsync(async () =>
            {
                var removed = 0; var preserved = 0;
                foreach (var reference in group)
                {
                    if (!entries.TryGetValue(reference.Key, out var entry) || entry.Scope != reference.Scope || entry.Pins is not { } pins) continue;
                    var pin = pins.FirstOrDefault(pin => pin.Token == reference.Pin.Token && pin.Confirmed && pin.ThreadId == reference.Pin.ThreadId && pin.ClientUserMessageId == reference.Pin.ClientUserMessageId);
                    if (pin is null) continue;
                    if (evidence == AttachmentDeliveryEvidence.Delivered && entry.Retained != true) { entry.Retained = true; retentionPending.Add(entry.Data.Id); preserved++; }
                    pins.Remove(pin); removed++;
                }
                if (removed > 0) await SaveAsync().ConfigureAwait(false); return (removed, preserved);
            }).ConfigureAwait(false);
            released += counts.removed; retained += counts.preserved;
        }
        return new(selected.Length, released, retained);
    });
    private T[] Rotate<T>(T[] items, ref int position, int maximum)
    {
        lock (lifecycle)
        {
        var size = Math.Max(1, items.Length); var start = position % size;
        var selected = items.Skip(start).Concat(items.Take(start)).Take(maximum).ToArray(); position = (start + selected.Length) % size; return selected;
        }
    }
}
