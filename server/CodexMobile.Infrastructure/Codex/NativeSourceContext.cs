using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using CodexMobile.Contracts;
using CodexMobile.Core;
using CodexMobile.Core.Codex;

namespace CodexMobile.Infrastructure.Codex;

public sealed class NativeReadScope(string epoch, string? accountId, long version, long generation)
{
    [JsonIgnore] public string Epoch { get; } = epoch;
    [JsonIgnore] public string? AccountId { get; } = accountId;
    [JsonIgnore] public long Version { get; } = version;
    [JsonIgnore] public long Generation { get; } = generation;
    [JsonIgnore] internal bool VerifiedLocalCodexLb { get; init; }
    public override string ToString() => nameof(NativeReadScope);
}

/// <summary>One shared account/source boundary for feature adapters, independent of HTTP and platform hosting.</summary>
public sealed class NativeSourceContext : IAsyncDisposable
{
    private readonly NativeRpc rpc;
    private readonly IThreadObservations observations;
    private readonly IAsyncDisposable[] owned;
    private readonly object gate = new();
    private readonly SemaphoreSlim identityReads = new(1, 1);
    private readonly CancellationTokenSource lifetime = new();
    private NativeAccountObservation? account;
    private long version;
    private bool closed;
    private string? failure;
    private Task? disposal;
    public NativeSourceContext(NativeRpc rpc, IThreadObservations observations, params IAsyncDisposable[] owned)
    { this.rpc = rpc; this.observations = observations; this.owned = owned; rpc.Disconnected += Disconnected; }
    public SourceHealth Health
    { get { var phase = rpc.Phase; lock (gate) return new(phase, failure); } }
    public CodexMobile.Contracts.SourceMetrics Metrics => rpc.Metrics;
    internal event Action<RpcNotification> Notification
    {
        add => rpc.Notification += value;
        remove => rpc.Notification -= value;
    }
    private void Disconnected()
    {
        long next;
        lock (gate) { if (closed) return; account = null; next = ++version; failure = "codex_disconnected"; }
        observations.Reset(next);
    }
    public async Task<string> IdentityAsync(CancellationToken cancellationToken)
    {
        using var canceled = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, lifetime.Token);
        await identityReads.WaitAsync(canceled.Token).ConfigureAwait(false);
        try
        {
            var current = await rpc.ReadAccountAsync(canceled.Token).ConfigureAwait(false);
            await observations.ConnectAsync(canceled.Token).ConfigureAwait(false);
            if (!current.IsCurrent) throw ApiFault.SourceChanged();
            long selectedVersion; bool reset;
            lock (gate)
            {
                if (closed) throw ApiFault.SourceChanged();
                reset = account is null || account.Epoch != current.Epoch || account.Generation != current.Generation;
                if (reset) { account = null; version++; }
                selectedVersion = version;
            }
            if (reset)
            {
                rpc.ClearPendingQuestions();
                observations.Reset(selectedVersion);
            }
            if (!current.IsCurrent) throw ApiFault.SourceChanged();
            lock (gate)
            {
                if (closed || version != selectedVersion) throw ApiFault.SourceChanged();
                account = current; failure = null;
            }
            return current.Epoch;
        }
        catch (OperationCanceledException) when (canceled.IsCancellationRequested) { throw; }
        catch (Exception error)
        {
            long next;
            lock (gate) { account = null; next = ++version; failure = error is ApiFault fault && fault.Code.Length <= 64 && fault.Code.All(value => char.IsAsciiLetterOrDigit(value) || value == '_') ? fault.Code : "source_unavailable"; }
            rpc.ClearPendingQuestions();
            observations.Reset(next);
            throw;
        }
        finally { identityReads.Release(); }
    }
    public NativeReadScope Capture(string expectedEpoch)
    {
        var state = rpc.CaptureState();
        lock (gate)
        {
            if (closed || account is null || account.Epoch != expectedEpoch || !state.Available || account.Generation != state.Generation) throw ApiFault.SourceChanged();
            return new(account.Epoch, account.AccountId, version, state.Generation) { VerifiedLocalCodexLb = account.VerifiedLocalCodexLb };
        }
    }
    public void Check(NativeReadScope scope)
    {
        var state = rpc.CaptureState();
        lock (gate) if (closed || account is null || version != scope.Version || account.Epoch != scope.Epoch || !state.Available || state.Generation != scope.Generation) throw ApiFault.SourceChanged();
    }
    public async Task<JsonElement> ReadAsync(NativeReadScope scope, string method, object parameters, CancellationToken cancellationToken)
    {
        Check(scope);
        using var canceled = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, lifetime.Token);
        var value = await rpc.ReadAsync(method, parameters, canceled.Token, scope.Generation).ConfigureAwait(false);
        Check(scope);
        return method == "thread/items/list" ? await FitItemPageAsync(scope, parameters, value, canceled.Token).ConfigureAwait(false) : value;
    }
    private async Task<JsonElement> FitItemPageAsync(NativeReadScope scope, object parameters, JsonElement value, CancellationToken ct)
    {
        const int budget = 4 * 1024 * 1024;
        JsonObject? input = null;
        while (NativeReadJson.Bytes(value) > budget)
        {
            var rows = NativeReadJson.Field(value, "data");
            // An oversized single event or a malformed/ignored limit remains an
            // explicit admission error in the owning adapter, never clipped text.
            if (rows.ValueKind != JsonValueKind.Array || rows.GetArrayLength() <= 1) break;
            input ??= (JsonObject)JsonSerializer.SerializeToNode(parameters, ApiJson.Wire)!;
            if (input["limit"] is not JsonValue limitValue || !limitValue.TryGetValue<int>(out var limit) || limit <= 1 || rows.GetArrayLength() > limit) break;
            input["limit"] = Math.Max(1, Math.Min(limit / 2, rows.GetArrayLength() / 2));
            Check(scope); ct.ThrowIfCancellationRequested();
            value = await rpc.ReadAsync("thread/items/list", input, ct, scope.Generation).ConfigureAwait(false);
            Check(scope);
        }
        return value;
    }
    public async Task RequireAsync(NativeReadScope scope, CancellationToken cancellationToken)
    { if (await IdentityAsync(cancellationToken).ConfigureAwait(false) != scope.Epoch) throw ApiFault.SourceChanged(); Check(scope); }
    public async Task<NativeAuthSnapshot> DictationAuthAsync(NativeReadScope scope, CancellationToken ct)
    {
        Check(scope); using var canceled = CancellationTokenSource.CreateLinkedTokenSource(ct, lifetime.Token);
        var result = await rpc.DictationAuthAsync(scope.Generation, canceled.Token).ConfigureAwait(false); Check(scope);
        // A transient A -> B -> A must not let a B credential batch pass a later
        // A identity recheck. Reuse precisely the normal account fingerprint;
        // token rotation and unrelated metadata do not change this authority.
        var identity = NativeRpc.AccountIdentity(result.Account);
        if (identity.Epoch != scope.Epoch || identity.AccountId != scope.AccountId) throw ApiFault.SourceChanged();
        return result;
    }
    internal async Task<JsonElement> SampleComposerPredictionAsync(NativeReadScope scope, string id, string turnId, string prompt, Action authorize, CancellationToken ct)
    {
        Check(scope);
        using var canceled = CancellationTokenSource.CreateLinkedTokenSource(ct, lifetime.Token);
        var result = await rpc.SampleComposerPredictionAsync(id, turnId, prompt, scope.Generation, () =>
        {
            Check(scope);
            authorize();
        }, canceled.Token).ConfigureAwait(false);
        Check(scope);
        return result;
    }
    public async Task<JsonElement> CommandAsync(NativeReadScope scope, NativeCommand command, object parameters, Action verify, CancellationToken cancellationToken, Func<ApiFault, ApiFault>? notDispatched = null)
    {
        try { Check(scope); } catch (ApiFault failure) when (notDispatched is not null) { throw notDispatched(failure); }
        using var canceled = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, lifetime.Token);
        // A post-ACK source change is not proof of non-delivery. The feature owns
        // readback/uncertainty; authority is rechecked immediately before bytes.
        return await rpc.CommandAsync(command, parameters, canceled.Token, scope.Generation, () =>
        {
            try { Check(scope); verify(); }
            catch (ApiFault failure) when (notDispatched is not null) { throw notDispatched(failure); }
        }).ConfigureAwait(false);
    }
    public ValueTask DisposeAsync()
    { lock (gate) { closed = true; account = null; version++; return new(disposal ??= Task.Run(DisposeCoreAsync)); } }
    private async Task DisposeCoreAsync()
    {
        rpc.Disconnected -= Disconnected; await lifetime.CancelAsync().ConfigureAwait(false);
        static async Task CloseAsync(IAsyncDisposable resource) => await resource.DisposeAsync().ConfigureAwait(false);
        // A synchronous throw from one dependency's DisposeAsync must not stop
        // cleanup being attempted for every other owned dependency.
        await Task.WhenAll(new IAsyncDisposable[] { observations, rpc }.Concat(owned).Select(CloseAsync)).ConfigureAwait(false);
    }
}
