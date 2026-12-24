using System.Security.Cryptography;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using CodexMobile.Contracts;
using CodexMobile.Core.Persistence;

namespace CodexMobile.Core.Push;

public interface IPushRelayClient
{
    Task<JsonElement> CallAsync(JsonObject envelope, CancellationToken ct);
}

/// <summary>Permanent PC signing identity, phone proof and source-scoped encrypted outbox.</summary>
public sealed partial class PushBridge(IPrivateDocuments documents, string? relay, Func<string> serverId, Func<string, bool> authorized,
    IPushRelayClient? client, TimeProvider clock, Action? failure = null, PushDiagnostics? diagnostics = null, DiagnosticChats? diagnosticChats = null,
    Func<string>? sourceEpoch = null, Func<CancellationToken, Task<(string Origin, IPushRelayClient Client)?>>? resolveOptionalRelay = null,
    Func<string>? accountEpoch = null) : IPushOutbox, IAsyncDisposable
{
    private static readonly TimeSpan ReceiptStorageBudget = TimeSpan.FromSeconds(2);
    private readonly PushReceiptBook receiptBook = new(documents, clock);
    private readonly SemaphoreSlim serial = new(1, 1);
    private readonly object lifetime = new(), signing = new();
    private readonly HashSet<Task> pending = [];
    // A relay-confirmed registration may still need its local durable commit.
    // Keep that outcome by object identity so a replacement cannot inherit it.
    private readonly HashSet<JsonObject> confirmationSettlements = new(ReferenceEqualityComparer.Instance);
    private JsonObject? state;
    private ECDsa? key;
    private volatile bool closed;
    private Task? drain, ticking;
    private volatile string? lastError;
    private sealed record PublicDevice(bool Active, long RegisteredAt, bool Renewing);
    private sealed record PublicView(string Host, IReadOnlyDictionary<string, PublicDevice> Devices);
    private PublicView? published;
    private string? activeRelay = relay;
    private IPushRelayClient? activeClient = client;
    public string? RelayOrigin => Volatile.Read(ref activeRelay);
    public bool Configured => !string.IsNullOrEmpty(RelayOrigin);
    private long Now => clock.GetUtcNow().ToUnixTimeMilliseconds();
    private JsonObject State => state ?? throw new InvalidOperationException("Push is not initialized.");
    private JsonObject Devices => (JsonObject)State["devices"]!;
    private JsonArray Outbox => (JsonArray)State["outbox"]!;
    private JsonObject Seen => (JsonObject)State["seen"]!;
    private static string? Text(JsonNode? value) => value is JsonValue scalar && scalar.TryGetValue<string>(out var text) ? text : null;
    private static long Number(JsonNode? value)
    {
        if (value is not JsonValue scalar) return 0;
        if (scalar.TryGetValue<long>(out var integer)) return integer;
        if (!scalar.TryGetValue<double>(out var number) && !double.TryParse(scalar.ToJsonString(), NumberStyles.Float, CultureInfo.InvariantCulture, out number)) return 0;
        return double.IsFinite(number) && number == Math.Truncate(number) && Math.Abs(number) <= 9007199254740991 ? (long)number : 0;
    }
    private static bool Active(JsonObject? device) => device?["active"] is JsonValue value && value.TryGetValue<bool>(out var active) && active;
    private static bool Renewing(JsonObject? device) => device?["renewing"] is JsonValue value && value.TryGetValue<bool>(out var renewing) && renewing;
    private bool Eligible(bool active, bool renewing, long registeredAt) => active || renewing && Now >= registeredAt && Now - registeredAt <= 625000;
    private bool Eligible(JsonObject device) => Eligible(Active(device), Renewing(device), Number(device["registeredAt"]));
    private static JsonObject? Device(JsonObject devices, string id) => devices[id] as JsonObject;
    private void RequireConfigured() { if (!Configured) throw new ApiFault(501, "push_unconfigured", "The notification service is not configured."); }
    private Task<T> Own<T>(Func<Task<T>> work, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        lock (lifetime)
        {
            if (closed) throw new ApiFault(503, "server_closing", "The PC backend is stopping. Try again after it starts.", true);
            var task = Task.Run(work); pending.Add(task);
            _ = task.ContinueWith(done => { _ = done.Exception; lock (lifetime) pending.Remove(done); }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            return task;
        }
    }
    private async Task<T> Serialized<T>(Func<Task<T>> work)
    { await serial.WaitAsync().ConfigureAwait(false); try { return await work().ConfigureAwait(false); } finally { serial.Release(); } }
    private void Publish()
    {
        if (key is null) return;
        Volatile.Write(ref published, new(HostId, Devices.ToDictionary(row => row.Key, row => new PublicDevice(Active(row.Value as JsonObject), Number((row.Value as JsonObject)?["registeredAt"]), Renewing(row.Value as JsonObject)), StringComparer.Ordinal)));
    }
    private async Task Save()
    {
        await documents.WriteStreamAsync("push-v1.json", async (stream, ct) =>
        { var bytes = System.Text.Encoding.UTF8.GetBytes(LegacyJson.Stringify(State)); await stream.WriteAsync(bytes, ct).ConfigureAwait(false); }).ConfigureAwait(false);
        confirmationSettlements.Clear();
        Publish();
    }
    public Task InitializeAsync(CancellationToken ct = default) => Own(() => Serialized(async () =>
    {
        if (diagnosticChats is not null) await diagnosticChats.InitializeAsync(ct).ConfigureAwait(false);
        if (RelayOrigin is { Length: > 0 } configured)
        {
            await InitializeRelayAsync(configured, activeClient, fromSidecar: false, ct).ConfigureAwait(false);
        }
        else if (resolveOptionalRelay is not null)
        {
            try
            {
                if (await resolveOptionalRelay(ct).ConfigureAwait(false) is { } optional)
                    await InitializeRelayAsync(optional.Origin, optional.Client, fromSidecar: true, ct).ConfigureAwait(false);
            }
            catch (Exception error) when (error is JsonException or IOException or UnauthorizedAccessException or InvalidDataException)
            {
                // Refusing an optional configuration keeps the direct Bridge available.
            }
        }
        return true;
    }), ct);

    private async Task InitializeRelayAsync(string origin, IPushRelayClient? relayClient, bool fromSidecar, CancellationToken ct)
    {
        ValidateRelay(origin);
        if (relayClient is null) throw new InvalidOperationException("A configured relay client is required.");
        try { await receiptBook.InitializeAsync(ct).ConfigureAwait(false); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
        { diagnostics?.Record(PushDiagnosticStage.Admission, PushDiagnosticReason.ReceiptStorageUnavailable); }
        var loaded = await documents.ReadStreamAsync("push-v1.json", async (stream, token) =>
        { using var json = await JsonDocument.ParseAsync(stream, new JsonDocumentOptions { MaxDepth = 128 }, token).ConfigureAwait(false); return LegacyJson.Own(json.RootElement) as JsonObject ?? throw new InvalidDataException("Invalid push state."); }, ct).ConfigureAwait(false);
        if (loaded is null)
        {
            using var generated = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            state = new() { ["version"] = 1, ["relay"] = origin, ["signingKey"] = generated.ExportPkcs8PrivateKeyPem(), ["devices"] = new JsonObject(), ["outbox"] = new JsonArray(), ["seen"] = new JsonObject() };
            await Save().ConfigureAwait(false);
        }
        else
        {
            var storedOrigin = Text(loaded["relay"]);
            if (fromSidecar && storedOrigin is not null)
            {
                ValidateRelay(storedOrigin);
                if (new Uri(origin).Equals(new Uri(storedOrigin))) origin = storedOrigin;
            }
            if (Number(loaded["version"]) != 1 || storedOrigin != origin || loaded["devices"] is not JsonObject || loaded["outbox"] is not JsonArray || loaded["seen"] is not JsonObject)
                throw new InvalidDataException("Changing push relay requires explicit device re-enrollment.");
            state = loaded;
        }

        var imported = ECDsa.Create();
        try { imported.ImportFromPem(Text(State["signingKey"]) ?? ""); _ = PushProtocol.PublicKey(imported); lock (signing) { key?.Dispose(); key = imported; } }
        catch { imported.Dispose(); throw new InvalidDataException("Invalid private push signing key."); }
        activeClient = relayClient;
        Volatile.Write(ref activeRelay, origin);
        Publish();
    }

    public static void ValidateRelay(string value)
    {
        if (!Uri.TryCreate(value, UriKind.Absolute, out var url) || url.Scheme != "https" || !string.IsNullOrEmpty(url.UserInfo) || url.AbsolutePath != "/" || url.Query.Length != 0 || url.Fragment.Length != 0) throw new InvalidDataException("Push relay must be an HTTPS origin.");
    }
    private string HostId { get { lock (signing) return PushProtocol.Identity(PushProtocol.PublicKey(key ?? throw new InvalidOperationException("Push is not initialized."))); } }
    public async Task<PushStatus> StatusAsync(string id, CancellationToken ct = default)
    {
        RequireConfigured();
        // Status never waits behind a revoke/network request and never observes
        // mutable JsonNodes concurrently with the serialized writer.
        return await Own(() => Task.FromResult(Status(id)), ct).ConfigureAwait(false);
    }
    private PushStatus Status(string id)
    {
        var view = Volatile.Read(ref published) ?? throw new InvalidOperationException("Push is not initialized."); var device = view.Devices.GetValueOrDefault(id);
        return new(true, view.Host, PushProtocol.Digest(view.Host + ":" + id), device?.Active ?? false, device?.RegisteredAt, lastError);
    }
    public bool HasTargets()
    { var view = Volatile.Read(ref published); return !closed && view is not null && view.Devices.Any(row => Eligible(row.Value.Active, row.Value.Renewing, row.Value.RegisteredAt) && authorized(row.Key)); }

    public PushDeviceReceipt[] DeviceReceipts() => receiptBook.Snapshot();

    public async Task RecordDeviceReceiptAsync(string id, string binding, string eventId, string sealedDigest, string stage,
        Func<Task>? admit = null, CancellationToken ct = default)
    {
        RequireConfigured();
        if (!PushReceiptBook.Digest(binding) || !PushReceiptBook.ValidEventId(eventId) || !PushReceiptBook.Digest(sealedDigest) ||
            stage is not ("received" or "posted"))
            throw new ApiFault(400, "invalid_push_receipt", "Invalid notification receipt.");
        string Scope()
        {
            if (!authorized(id) || Device(Devices, id) is not { } device || Text(device["bindingId"]) != binding)
                throw new ApiFault(403, "push_binding_mismatch", "Notification registration changed.");
            return ReceiptScope(device, null);
        }
        var refused = await Own<ApiFault?>(async () =>
        {
            using var deadline = new CancellationTokenSource(ReceiptStorageBudget);
            try
            {
                var scope = await Serialized(async () =>
                {
                    if (admit is not null) await admit().ConfigureAwait(false);
                    return Scope();
                }).ConfigureAwait(false);
                async Task Verify()
                {
                    if (await Serialized(() => Task.FromResult(Scope())).ConfigureAwait(false) != scope)
                        throw new ApiFault(403, "push_binding_mismatch", "Notification registration changed.");
                }
                await receiptBook.ConfirmAsync(id, eventId, sealedDigest, scope, stage, Verify, deadline.Token).ConfigureAwait(false);
                await Verify().ConfigureAwait(false);
                return null;
            }
            catch (ApiFault error)
            {
                if (error.Code == "push_receipt_storage_unavailable") ReceiptStorageUnavailable(eventId);
                return error;
            }
            catch (OperationCanceledException error) when (deadline.IsCancellationRequested)
            {
                ReceiptStorageUnavailable(eventId);
                return new ApiFault(503, "push_receipt_storage_unavailable", "Notification receipt storage is unavailable.", true, error);
            }
        }, ct).ConfigureAwait(false);
        if (refused is not null) throw refused;
    }

    private string ReceiptScope(JsonObject device, string? deliveryEpoch) =>
        PushProtocol.Digest((deliveryEpoch ?? sourceEpoch?.Invoke() ?? serverId()) + ":" + Text(device["key"]));

    private void ReceiptStorageUnavailable(string eventId) =>
        diagnostics?.Record(PushDiagnosticStage.Admission, PushDiagnosticReason.ReceiptStorageUnavailable, eventId);

    private async Task<bool> TrackDeliveryReceipt(string device, string eventId, string sealedValue, string scope)
    {
        // The serialized outbox must remain usable if this optional sidecar stalls.
        // A late worker is still owned and drained by the Bridge.
        Task<bool> tracking;
        lock (lifetime)
        {
            if (closed) return false;
            tracking = Own(async () =>
            {
                using var deadline = new CancellationTokenSource(ReceiptStorageBudget);
                try { await receiptBook.TrackAsync(device, eventId, sealedValue, scope, deadline.Token).ConfigureAwait(false); return true; }
                catch (ApiFault error) when (error.Code == "push_receipt_storage_unavailable") { return false; }
                catch (OperationCanceledException) when (deadline.IsCancellationRequested) { return false; }
            });
        }
        try { if (!await tracking.WaitAsync(ReceiptStorageBudget).ConfigureAwait(false)) ReceiptStorageUnavailable(eventId); }
        catch (TimeoutException) { ReceiptStorageUnavailable(eventId); }
        return true;
    }
    private Task<JsonElement> Call(string action, JsonObject payload)
    {
        // Disk/source admission can have waited while shutdown closed. Starting
        // the owned HTTP operation is the final outbound admission boundary.
        lock (lifetime)
        {
            if (closed) throw new ApiFault(503, "server_closing", "The PC backend is stopping. Try again after it starts.", true);
            JsonObject envelope; lock (signing) envelope = PushProtocol.Sign(key!, action, payload, Now);
            return activeClient!.CallAsync(envelope, CancellationToken.None);
        }
    }
    public Task<PushStatus> RegisterAsync(string id, string token, string cipherKey, Func<Task>? admit = null, CancellationToken ct = default)
    {
        RequireConfigured();
        if (!PushProtocol.Pattern(token, "\\A[A-Za-z0-9_:\\-]{32,2048}\\z") || !PushProtocol.Pattern(cipherKey, "\\A[A-Za-z0-9_-]{43}\\z") || PushProtocol.Decode(cipherKey).Length != 32) throw new ApiFault(400, "invalid_push_registration", "Invalid notification registration.");
        return Own(() => Serialized(async () =>
        {
            if (admit is not null) await admit().ConfigureAwait(false);
            if (!authorized(id)) throw new ApiFault(401, "device_revoked", "Device revoked.");
            var prior = Device(Devices, id);
            if (Text(prior?["token"]) == token && Text(prior?["key"]) == cipherKey && (Active(prior) && Now - Number(prior?["registeredAt"]) < 7L * 86400000 || !Active(prior) && Number(prior?["pendingUntil"]) > Now)) return Status(id);
            var binding = PushProtocol.Digest(HostId + ":" + id);
            var renewing = prior is not null && Text(prior["key"]) == cipherKey && (Active(prior) || Renewing(prior)
                || Outbox.OfType<JsonObject>().Any(row => Text(row["deviceId"]) == id));
            Devices[id] = new JsonObject { ["token"] = token, ["key"] = cipherKey, ["bindingId"] = binding, ["active"] = false, ["registeredAt"] = Now };
            if (renewing) Device(Devices, id)!["renewing"] = true;
            if (prior is not null && Text(prior["key"]) != cipherKey)
            {
                RemoveOutbox(row => Text(row["deviceId"]) == id);
                RemoveNotices(row => Text(row["deviceId"]) == id);
            }
            await Save().ConfigureAwait(false); await Call("register", new() { ["deviceId"] = id, ["token"] = token }).ConfigureAwait(false);
            Device(Devices, id)!["pendingUntil"] = Now + 600000; await Save().ConfigureAwait(false); return Status(id);
        }), ct);
    }
    public Task<PushStatus> ConfirmAsync(string id, string bindingId, string challenge, Func<Task>? admit = null, CancellationToken ct = default)
    {
        RequireConfigured(); return Own(() => Serialized(async () =>
        {
            if (admit is not null) await admit().ConfigureAwait(false);
            var device = Device(Devices, id);
            if (!authorized(id) || device is null || Text(device["bindingId"]) != bindingId) throw new ApiFault(403, "push_binding_mismatch", "Notification registration changed.");
            if (!PushProtocol.Pattern(challenge, "\\A[A-Za-z0-9_-]{43}\\z")) throw new ApiFault(400, "invalid_challenge", "Invalid notification challenge.");
            if (!Active(device))
            {
                try { await Call("confirm", new() { ["bindingId"] = bindingId, ["challenge"] = challenge }).ConfigureAwait(false); }
                catch (ApiFault error) when (error.Code == "push_challenge_stale") { return Status(id); }
                device["active"] = true; device["registeredAt"] = Now; device.Remove("pendingUntil"); device.Remove("renewing");
                confirmationSettlements.Add(device);
            }
            // Even an active mutable registration cannot acknowledge a failed
            // commit. Exact retries settle locally without consuming proof twice.
            if (confirmationSettlements.Contains(device)) await Save().ConfigureAwait(false);
            return Status(id);
        }), ct);
    }
    public Task DisableAsync(string id, Func<Task>? admit = null, CancellationToken ct = default)
    {
        RequireConfigured(); return Own(() => Serialized(async () =>
        {
            if (admit is not null) await admit().ConfigureAwait(false);
            var prior = Device(Devices, id); Devices.Remove(id); RemoveOutbox(row => Text(row["deviceId"]) == id);
            RemoveNotices(row => Text(row["deviceId"]) == id); await Save().ConfigureAwait(false);
            if (prior is not null) try { await Call("revoke", new() { ["bindingId"] = Text(prior["bindingId"]) }).ConfigureAwait(false); } catch { lastError = "relay_revoke_pending"; failure?.Invoke(); }
            return true;
        }), ct);
    }
    private void RemoveOutbox(Func<JsonObject, bool> predicate)
    { for (var i = Outbox.Count - 1; i >= 0; i--) if (Outbox[i] is JsonObject row && predicate(row)) Outbox.RemoveAt(i); }
    private bool Suppressed(JsonObject row) => diagnosticChats?.SuppressesKey(Text(row["threadKey"])) == true;
    public Task EnqueueAsync(PushEvent value, string? onlyDevice = null, Func<Task<bool>>? admit = null, CancellationToken ct = default)
    {
        RequireConfigured(); return Own(() => Serialized(async () =>
        {
            if (diagnosticChats?.Suppresses(value.ThreadId) == true) return true;
            if (admit is not null && !await admit().ConfigureAwait(false)) return true;
            if (diagnosticChats?.Suppresses(value.ThreadId) == true) return true;
            foreach (var id in Seen.Where(row => Number(row.Value) < Now).Select(row => row.Key).ToArray()) Seen.Remove(id);
            var notice = (value.TurnId is not null || value.SourceEpoch is not null) && value.ThreadId is not null && value.Kind is ("completed" or "input");
            FlushDismissals();
            var payload = notice ? value with { AccountEpoch = accountEpoch?.Invoke() ?? value.AccountEpoch } : value;
            var full = false; var added = 0;
            foreach (var (id, item) in Devices)
            {
                if (item is not JsonObject device || !Eligible(device) || !authorized(id) || onlyDevice is not null && onlyDevice != id) continue;
                var hash = PushProtocol.Digest(id + ":" + value.EventId); if (Number(Seen[hash]) != 0) continue;
                if (Outbox.Count >= 256 || Seen.Count >= 10000) { full = true; lastError = "push_outbox_full"; diagnostics?.Record(PushDiagnosticStage.Admission, PushDiagnosticReason.Capacity, value.EventId); break; }
                var binding = Text(device["bindingId"])!; Seen[hash] = Now + 2L * 86400000;
                var row = NewDelivery(id, binding, device, payload);
                if (diagnosticChats is not null && value.ThreadId is not null) row["threadKey"] = DiagnosticChats.ThreadKey(value.ThreadId);
                Outbox.Add(row);
                if (notice) TrackNotice(id, device, payload);
                added++;
            }
            await Save().ConfigureAwait(false);
            if (added > 0) diagnostics?.Record(PushDiagnosticStage.Admission, PushDiagnosticReason.Admitted, value.EventId);
            if (full) throw new ApiFault(503, "push_outbox_full", "Notification storage is full. Delivery will retry within its verification window.", true);
            if (lastError == "push_outbox_full") lastError = null;
            return true;
        }), ct);
    }
    public Task TickAsync(Func<Task<bool>>? sourceCurrent = null) => TickCore(null, sourceCurrent);
    public Task TickAsync(string? deliveryEpoch, Func<Task<bool>> sourceCurrent) => TickCore(deliveryEpoch, sourceCurrent);

    private Task TickCore(string? deliveryEpoch, Func<Task<bool>>? sourceCurrent)
    {
        if (!Configured) return Task.CompletedTask;
        lock (lifetime)
        {
            if (closed || ticking is { IsCompleted: false }) return Task.CompletedTask;
            ticking = Own(async () => { await Tick(deliveryEpoch, sourceCurrent).ConfigureAwait(false); return true; }); return ticking;
        }
    }
    private async Task Tick(string? deliveryEpoch, Func<Task<bool>>? sourceCurrent)
    {
        var delivery = await Serialized(async () =>
        {
            // A same-key enrollment can be temporarily inactive. Retain its
            // encrypted rows until expiry/disable/revoke, but dispatch only to
            // a confirmed target and skip blocked rows for other phones.
            RemoveOutbox(row => Suppressed(row) || Number(row["expiresAt"]) <= Now || Text(row["deviceId"]) is not { } id || !authorized(id) || Device(Devices, id) is not { } device || Text(device["bindingId"]) != Text(row["bindingId"]));
            FlushDismissals();
            var row = Outbox.OfType<JsonObject>().FirstOrDefault(item => Number(item["retryAt"]) <= Now && Text(item["deviceId"]) is { } id && Active(Device(Devices, id)));
            if (row is not null) { var attempts = Number(row["attempts"]) + 1; row["attempts"] = attempts; row["retryAt"] = Now + (long)Math.Min(300000, 5000 * Math.Pow(2, Math.Min(attempts, 6))); }
            var device = row is null ? null : Device(Devices, Text(row["deviceId"])!);
            await Save().ConfigureAwait(false); return (Row: row, Device: device);
        }).ConfigureAwait(false);
        if (delivery.Row is not { } row || delivery.Device is not { } device) return;
        bool Current() => !Suppressed(row) && ReferenceEquals(Device(Devices, Text(row["deviceId"])!), device) && Active(device) && authorized(Text(row["deviceId"])!) && Outbox.Contains(row);
        var scope = ReceiptScope(device, deliveryEpoch);
        if (!await TrackDeliveryReceipt(Text(row["deviceId"])!, Text(row["eventId"])!, Text(row["sealed"])!, scope).ConfigureAwait(false)) return;
        if (sourceCurrent is not null && !await sourceCurrent().ConfigureAwait(false) ||
            !await Serialized(() => Task.FromResult(Current() && ReceiptScope(device, deliveryEpoch) == scope)).ConfigureAwait(false)) return;
        string? receipt;
        try
        {
            var payload = new JsonObject { ["bindingId"] = Text(row["bindingId"]), ["eventId"] = Text(row["eventId"]), ["sealed"] = Text(row["sealed"]) };
            var dispatch = diagnosticChats is null ? Call("send", payload)
                : diagnosticChats.DispatchAsync(Text(row["threadKey"]), () => Call("send", payload));
            if (dispatch is null)
            {
                await Serialized(async () => { if (Outbox.Remove(row)) await Save().ConfigureAwait(false); return true; }).ConfigureAwait(false);
                return;
            }
            var result = await dispatch.ConfigureAwait(false);
            receipt = PushProtocol.String(result, "delivery"); if (receipt is not ("accepted" or "uncertain")) throw new InvalidDataException("Unknown relay receipt.");
        }
        catch (Exception error)
        {
            await Serialized(async () =>
            {
                if (!Current()) return true;
                failure?.Invoke(); lastError = error is ApiFault fault ? fault.Code : "push_relay_unavailable";
                diagnostics?.Record(PushDiagnosticStage.Relay, PushDiagnosticReason.Retry, Text(row["eventId"]));
                if (lastError is "push_token_invalid" or "push_binding_unconfirmed") { device["active"] = false; await Save().ConfigureAwait(false); }
                return true;
            }).ConfigureAwait(false); return;
        }
        await Serialized(async () =>
        {
            if (!Outbox.Contains(row)) return true;
            var current = Current(); Outbox.Remove(row); await Save().ConfigureAwait(false);
            if (current) { lastError = receipt == "uncertain" ? "delivery_uncertain" : null; diagnostics?.Record(PushDiagnosticStage.Relay, receipt == "uncertain" ? PushDiagnosticReason.Uncertain : PushDiagnosticReason.Accepted, Text(row["eventId"])); if (lastError is not null) failure?.Invoke(); }
            return true;
        }).ConfigureAwait(false);
    }
    public Task ClearSourceAsync() => !Configured ? Task.CompletedTask : Own(() => Serialized(async () =>
    {
        // A source change invalidates every owned old alert, including alerts
        // already delivered by the relay. Keep pending exact dismissals.
        RemoveOutbox(row => Text(row["kind"]) != "dismiss");
        foreach (var notice in Notices()) notice["retired"] = true;
        FlushDismissals();
        await Save().ConfigureAwait(false); return true;
    }));
    public async Task<PushTestResult> TestAsync(string id, Func<Task>? admit = null, CancellationToken ct = default)
    {
        RequireConfigured();
        await EnqueueAsync(new("test", null, Guid.NewGuid().ToString()), id, async () =>
        { if (admit is not null) await admit().ConfigureAwait(false); if (!Active(Device(Devices, id))) throw new ApiFault(409, "push_unconfirmed", "Confirm notification registration first."); return true; }, ct).ConfigureAwait(false);
        await TickAsync(admit is null ? null : async () => { await admit().ConfigureAwait(false); return true; }).ConfigureAwait(false); return new(true);
    }
    public ValueTask DisposeAsync()
    {
        lock (lifetime) { closed = true; return new(drain ??= Close(pending.ToArray())); }
    }
    private async Task Close(Task[] active)
    {
        try
        {
            try { await Task.WhenAll(active).ConfigureAwait(false); }
            catch
            {
                var failures = active.Where(task => task.IsFaulted).SelectMany(task => task.Exception!.Flatten().InnerExceptions).Where(error => error is not ApiFault { Code: "server_closing" }).ToArray();
                if (failures.Length > 0) throw new AggregateException(failures);
            }
        }
        finally { lock (signing) { key?.Dispose(); key = null; } }
    }
    public override string ToString() => nameof(PushBridge);
}
