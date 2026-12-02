using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CodexMobile.Contracts;

namespace CodexMobile.Core.Push;

public sealed record RelayRequest(string Method, string Path, string? Peer, bool HasOrigin, long? ContentLength, Stream Body);
public sealed record RelayResponse(int Status, JsonElement Body);

/// <summary>Portable v1 relay, with durable unknown-outcome receipts and owned request drain.</summary>
public sealed class PushRelay(IRelayStore store, IPushTransport transport, TimeProvider clock) : IAsyncDisposable
{
    private const long Day = 86400000;
    private readonly object gate = new();
    private readonly HashSet<Task> pending = [];
    private bool closed;
    private Task? drain;
    private long Now => clock.GetUtcNow().ToUnixTimeMilliseconds();
    private sealed class Refusal(int status, string code) : Exception(code) { public int Status { get; } = status; public string Code { get; } = code; }
    private static RelayResponse Reply(int status, object body) => new(status, JsonSerializer.SerializeToElement(body, ApiJson.Wire));
    private static void Require(bool valid) { if (!valid) throw new Refusal(400, "invalid_payload"); }
    private static Dictionary<string, string> Fields(JsonElement payload, params string[] names)
    {
        Require(PushProtocol.Closed(payload, names)); var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var name in names) { var value = PushProtocol.String(payload, name); Require(value is not null); result[name] = value!; }
        return result;
    }
    private static bool BindingId(string id) => PushProtocol.Pattern(id, "\\A[a-f0-9]{64}\\z");
    private async Task Rate(string key, int maximum, long window)
    {
        var until = Now / window * window + window;
        if (await store.IncrementRateAsync(PushProtocol.Digest($"{key}:{until}"), until, CancellationToken.None).ConfigureAwait(false) > maximum) throw new Refusal(429, "rate_limited");
    }
    public Task<RelayResponse> HandleAsync(RelayRequest request, CancellationToken reading = default)
    {
        lock (gate)
        {
            if (closed) return Task.FromResult(Reply(503, new { error = "service_unavailable" }));
            if (pending.Count >= 128) return Task.FromResult(Reply(429, new { error = "rate_limited" }));
            var task = Task.Run(() => HandleCoreAsync(request, reading)); pending.Add(task);
            _ = task.ContinueWith(done => { _ = done.Exception; lock (gate) pending.Remove(done); }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            return task;
        }
    }
    private async Task<RelayResponse> HandleCoreAsync(RelayRequest request, CancellationToken reading)
    {
        try
        {
            if (string.IsNullOrEmpty(request.Peer)) throw new Refusal(403, "ingress_required");
            if (request.Method == "GET" && request.Path == "/healthz") return Reply(200, new { ok = true, protocol = 1 });
            if (request.Method != "POST" || request.Path != "/v1/push") return Reply(404, new { error = "not_found" });
            if (request.HasOrigin) throw new Refusal(403, "browser_not_allowed");
            await Rate("ip:" + request.Peer, 60, 60000).ConfigureAwait(false);
            if (request.ContentLength > 8192) throw new Refusal(413, "body_too_large");
            var bytes = new byte[8193]; var size = 0;
            while (size < bytes.Length)
            {
                var length = await request.Body.ReadAsync(bytes.AsMemory(size), reading).ConfigureAwait(false); if (length == 0) break; size += length;
            }
            if (size > 8192) throw new Refusal(413, "body_too_large");
            JsonDocument json;
            try { json = JsonDocument.Parse(Encoding.UTF8.GetString(bytes, 0, size), new JsonDocumentOptions { MaxDepth = 4096 }); }
            catch (JsonException) { throw new Refusal(400, "invalid_request"); }
            using (json)
            {
                var envelope = PushProtocol.Verify(json.RootElement, Now) ?? throw new Refusal(401, "invalid_signature");
                var host = envelope.Host;
                await Rate("host:" + host, 1000, Day).ConfigureAwait(false);
                if (!await store.ReserveRequestAsync(PushProtocol.Digest(host + ":" + envelope.RequestId), Now + 600000, CancellationToken.None).ConfigureAwait(false)) throw new Refusal(409, "request_replayed");
                switch (envelope.Action)
                {
                    case "register": return await Register(host, request.Peer, envelope.Payload).ConfigureAwait(false);
                    case "confirm": return await Confirm(host, envelope.Payload).ConfigureAwait(false);
                    case "send": return await Send(host, envelope.Payload).ConfigureAwait(false);
                    default:
                        var input = Fields(envelope.Payload, "bindingId"); var id = input["bindingId"]; Require(BindingId(id));
                        if (envelope.Action == "status") return Reply(200, new { active = await store.BindingAsync(id, host, Now - 90 * Day, CancellationToken.None).ConfigureAwait(false) is not null });
                        await store.RevokeAsync(id, host, CancellationToken.None).ConfigureAwait(false); return Reply(200, new { revoked = true });
                }
            }
        }
        catch (Refusal error) { return Reply(error.Status, new { error = error.Code }); }
        catch (FcmFailure error) { return Reply(503, new { error = $"firebase_{error.Stage}_unavailable", upstreamStatus = error.Status }); }
        catch (RelayStorageFailure) { return Reply(503, new { error = "storage_unavailable" }); }
        catch { return Reply(503, new { error = "temporarily_unavailable" }); }
    }
    private async Task<RelayResponse> Register(string host, string peer, JsonElement payload)
    {
        var input = Fields(payload, "deviceId", "token"); var token = input["token"];
        Require(PushProtocol.Pattern(input["deviceId"], "\\A[A-Za-z0-9_-]{1,128}\\z") && PushProtocol.Pattern(token, "\\A[A-Za-z0-9_:\\-]{32,2048}\\z"));
        await Rate("enroll-token:" + PushProtocol.Digest(token), 3, 3600000).ConfigureAwait(false);
        await Rate("enroll-ip:" + peer, 10, 3600000).ConfigureAwait(false); await Rate("enroll-global", 2000, Day).ConfigureAwait(false);
        var id = PushProtocol.Digest(host + ":" + input["deviceId"]); var proof = PushProtocol.Encode(RandomNumberGenerator.GetBytes(32));
        if (await store.BindingCountAsync(host, CancellationToken.None).ConfigureAwait(false) >= 32 && await store.BindingAsync(id, host, Now - 90 * Day, CancellationToken.None).ConfigureAwait(false) is null) throw new Refusal(429, "device_limit");
        await store.SetChallengeAsync(id, host, token, PushProtocol.Digest(proof), Now + 600000, CancellationToken.None).ConfigureAwait(false);
        var result = await transport.SendAsync(token, new Dictionary<string, string> { ["kind"] = "enrollment", ["bindingId"] = id, ["hostId"] = host, ["challenge"] = proof }, CancellationToken.None).ConfigureAwait(false);
        if (result != PushDelivery.Accepted) throw new Refusal(result == PushDelivery.Invalid ? 410 : 503, result == PushDelivery.Invalid ? "token_invalid" : "delivery_retry");
        return Reply(202, new { bindingId = id, expiresAt = Now + 600000 });
    }
    private async Task<RelayResponse> Confirm(string host, JsonElement payload)
    {
        var input = Fields(payload, "bindingId", "challenge"); var id = input["bindingId"]; Require(BindingId(id) && input["challenge"].Length <= 128);
        var row = await store.ChallengeAsync(id, host, Now, CancellationToken.None).ConfigureAwait(false);
        if (row is null || !CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(row.Proof), Encoding.UTF8.GetBytes(PushProtocol.Digest(input["challenge"])))) throw new Refusal(403, "challenge_invalid");
        if (!await store.ConfirmAsync(id, host, row.Proof, Now, CancellationToken.None).ConfigureAwait(false)) throw new Refusal(403, "challenge_invalid");
        await store.RemoveChallengeAsync(id, row.Proof, CancellationToken.None).ConfigureAwait(false); return Reply(200, new { active = true });
    }
    private async Task<RelayResponse> Send(string host, JsonElement payload)
    {
        var input = Fields(payload, "bindingId", "eventId", "sealed");
        Require(BindingId(input["bindingId"]) && PushProtocol.Pattern(input["eventId"], "\\A[A-Za-z0-9_-]{1,128}\\z") && PushProtocol.Pattern(input["sealed"], "\\A[A-Za-z0-9_-]{40,3000}\\z"));
        var binding = await store.BindingAsync(input["bindingId"], host, Now - 90 * Day, CancellationToken.None).ConfigureAwait(false) ?? throw new Refusal(403, "binding_unconfirmed");
        var id = PushProtocol.Digest(binding.Id + ":" + input["eventId"]); var hash = PushProtocol.Digest(input["sealed"]);
        var old = await store.DeliveryAsync(id, CancellationToken.None).ConfigureAwait(false);
        if (old is not null) { if (old.Digest != hash) throw new Refusal(409, "event_conflict"); return Reply(old.State == "accepted" ? 200 : 202, new { delivery = old.State }); }
        await Rate("device:" + binding.Id, 200, Day).ConfigureAwait(false); await Rate("send-global", 10000, Day).ConfigureAwait(false);
        if (!await store.ReserveDeliveryAsync(id, hash, Now + 2 * Day, CancellationToken.None).ConfigureAwait(false))
        {
            var concurrent = await store.DeliveryAsync(id, CancellationToken.None).ConfigureAwait(false);
            if (concurrent is not null && concurrent.Digest != hash) throw new Refusal(409, "event_conflict");
            return Reply(202, new { delivery = concurrent?.State ?? "uncertain" });
        }
        // An admitted attempt is owned until settlement, even after HTTP disconnect.
        // Known pre-dispatch failure or explicit rejection releases the claim.
        // Unknown acknowledgement after dispatch retains its durable reservation.
        PushDelivery result;
        try { result = await transport.SendAsync(binding.Token, new Dictionary<string, string> { ["kind"] = "event", ["bindingId"] = binding.Id, ["eventId"] = input["eventId"], ["sealed"] = input["sealed"] }, CancellationToken.None).ConfigureAwait(false); }
        catch (FcmFailure error) when (error.Rejected)
        { await store.RemoveDeliveryAsync(id, CancellationToken.None).ConfigureAwait(false); throw; }
        if (result == PushDelivery.Invalid)
        {
            await store.RemoveDeliveryAsync(id, CancellationToken.None).ConfigureAwait(false);
            await store.RemoveBindingTokenAsync(binding.Id, binding.Token, CancellationToken.None).ConfigureAwait(false); throw new Refusal(410, "token_invalid");
        }
        if (result == PushDelivery.Retry) { await store.RemoveDeliveryAsync(id, CancellationToken.None).ConfigureAwait(false); throw new Refusal(503, "delivery_retry"); }
        await store.AcceptDeliveryAsync(id, CancellationToken.None).ConfigureAwait(false);
        await store.TouchBindingAsync(binding.Id, binding.Token, Now, CancellationToken.None).ConfigureAwait(false); return Reply(200, new { delivery = "accepted" });
    }
    public Task SweepAsync(CancellationToken ct = default)
    {
        lock (gate)
        {
            if (closed) return Task.CompletedTask;
            var task = Task.Run(() => store.SweepAsync(Now, ct)); pending.Add(task);
            _ = task.ContinueWith(done => { _ = done.Exception; lock (gate) pending.Remove(done); }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            return task;
        }
    }
    public ValueTask DisposeAsync() { lock (gate) { closed = true; return new(drain ??= Drain(pending.ToArray())); } }
    private static async Task Drain(Task[] active)
    {
        try { await Task.WhenAll(active).ConfigureAwait(false); }
        catch
        {
            // Request failures are sanitized responses. A canceled owned sweep
            // is settled shutdown work; preserve real worker/storage failures.
            var failures = active.Where(task => task.IsFaulted).SelectMany(task => task.Exception!.Flatten().InnerExceptions).ToArray();
            if (failures.Length > 0) throw new AggregateException(failures);
        }
    }
}
