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
    [JsonIgnore] internal Uri? CodexLbBaseUri { get; init; }
    [JsonIgnore] internal bool AllProviderCatalog { get; init; }
    [JsonIgnore] internal bool Background { get; init; }

    // A paired phone follows the PC's local App Server history across sign-ins.
    // The source epoch still fences every request. Keep the narrower listing for
    // the provider-only route and identities without a stable account ID.
    [JsonIgnore] internal bool LimitCatalogToCurrentAccount => VerifiedLocalCodexLb || string.IsNullOrEmpty(AccountId);

    internal NativeReadScope AsBackground() => Background ? this : new(Epoch, AccountId, Version, Generation)
        { VerifiedLocalCodexLb = VerifiedLocalCodexLb, CodexLbBaseUri = CodexLbBaseUri, AllProviderCatalog = AllProviderCatalog, Background = true };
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
    internal NativeLoadSnapshot Load => rpc.Load;
    internal void RecordCatalogReset(string reason) => rpc.RecordCatalogReset(reason);
    internal event Action<RpcNotification> Notification
    {
        add => rpc.Notification += value;
        remove => rpc.Notification -= value;
    }
    private void Disconnected()
    {
        long next;
        lock (gate) { if (closed) return; account = null; next = ++version; failure = "codex_disconnected"; }
        rpc.RecordSourceReset("disconnect");
        observations.Reset(next);
    }
    private static bool IdentityCapacity(ApiFault error) =>
        error is { Status: 503, Code: "source_busy", Retryable: true, OwnerDiagnostic: "identity_capacity" };

    private async Task<NativeAccountObservation> ReadAccountAsync(CancellationToken ct)
    {
        try { return await rpc.ReadAccountAsync(ct).ConfigureAwait(false); }
        catch (ApiFault error) when (IdentityCapacity(error))
        {
            rpc.RecordIdentityRetry();
            await Task.Delay(25, ct).ConfigureAwait(false);
            return await rpc.ReadAccountAsync(ct).ConfigureAwait(false);
        }
    }

    public async Task<string> IdentityAsync(CancellationToken cancellationToken)
    {
        using var canceled = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, lifetime.Token);
        await identityReads.WaitAsync(canceled.Token).ConfigureAwait(false);
        try
        {
            var current = await ReadAccountAsync(canceled.Token).ConfigureAwait(false);
            await observations.ConnectAsync(canceled.Token).ConfigureAwait(false);
            if (!current.IsCurrent) throw ApiFault.SourceChanged();
            long selectedVersion; string? reset;
            lock (gate)
            {
                if (closed) throw ApiFault.SourceChanged();
                reset = account is null ? "initial" : account.Generation != current.Generation ? "connection"
                    : account.Epoch != current.Epoch ? "account" : null;
                if (reset is not null) { account = null; version++; }
                selectedVersion = version;
            }
            if (reset is not null)
            {
                rpc.RecordSourceReset(reset);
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
        catch (ApiFault error) when (IdentityCapacity(error))
        {
            // Neither attempt reached the source. Keep the existing snapshot but
            // fail this caller's verification instead of authorizing a stale read.
            canceled.Token.ThrowIfCancellationRequested();
            lock (gate) { if (!closed && account is not null) failure = error.Code; }
            throw;
        }
        catch (Exception error)
        {
            long next;
            lock (gate) { account = null; next = ++version; failure = error is ApiFault fault && fault.Code.Length <= 64 && fault.Code.All(value => char.IsAsciiLetterOrDigit(value) || value == '_') ? fault.Code : "source_unavailable"; }
            rpc.RecordSourceReset("identityFailure");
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
            return new(account.Epoch, account.AccountId, version, state.Generation)
                { VerifiedLocalCodexLb = account.VerifiedLocalCodexLb, CodexLbBaseUri = account.CodexLbBaseUri, AllProviderCatalog = account.AllProviderCatalog };
        }
    }
    public void Check(NativeReadScope scope)
    {
        NativeAccountObservation current;
        lock (gate)
        {
            if (closed || account is null || version != scope.Version || account.Epoch != scope.Epoch || account.Generation != scope.Generation)
                throw ApiFault.SourceChanged();
            current = account;
        }
        if (!current.IsCurrent) throw ApiFault.SourceChanged();
    }

    internal bool VerifiedLocalCodexLb
    { get { lock (gate) return account is { VerifiedLocalCodexLb: true }; } }
    public Task<JsonElement> ReadAsync(NativeReadScope scope, string method, object parameters, CancellationToken cancellationToken) =>
        ReadCoreAsync(scope, method, parameters, cancellationToken, scope.Background);
    internal Task<JsonElement> ReadBackgroundAsync(NativeReadScope scope, string method, object parameters, CancellationToken cancellationToken) =>
        ReadCoreAsync(scope, method, parameters, cancellationToken, background: true);
    internal Task<JsonElement> ReadCatalogAsync(NativeReadScope scope, object parameters, CancellationToken cancellationToken) =>
        ReadCoreAsync(scope, "thread/list", parameters, cancellationToken, scope.Background, catalog: true);

    private async Task<JsonElement> ReadCoreAsync(NativeReadScope scope, string method, object parameters, CancellationToken cancellationToken, bool background, bool catalog = false)
    {
        Check(scope);
        using var canceled = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, lifetime.Token);
        var ct = canceled.Token;
        Task<JsonElement> Read(object args) => background
            ? rpc.ReadBackgroundAsync(method, args, ct, scope.Generation, () => { Check(scope); return true; })
            : rpc.ReadAsync(method, args, ct, scope.Generation);

        var allProviders = catalog && scope.AllProviderCatalog;
        if (method == "thread/list" && (allProviders || scope.VerifiedLocalCodexLb))
        {
            var listing = (JsonObject)JsonSerializer.SerializeToNode(parameters, ApiJson.Wire)!;
            // An empty selector explicitly requests the verified profile's full provider catalog.
            listing["modelProviders"] = allProviders ? new JsonArray() : new JsonArray(NativeRpc.CodexLbProviderId);
            if (allProviders) listing["currentAccountOnly"] = false;
            parameters = listing;
        }
        var value = await Read(parameters).ConfigureAwait(false);
        Check(scope);
        if (method != "thread/items/list") return value;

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
            value = await Read(input).ConfigureAwait(false);
            Check(scope);
        }
        return value;
    }
    public async Task RequireAsync(NativeReadScope scope, CancellationToken cancellationToken)
    { if (await IdentityAsync(cancellationToken).ConfigureAwait(false) != scope.Epoch) throw ApiFault.SourceChanged(); Check(scope); }
    public async Task<NativeAuthSnapshot> DictationAuthAsync(NativeReadScope scope, CancellationToken ct)
    {
        Check(scope); using var canceled = CancellationTokenSource.CreateLinkedTokenSource(ct, lifetime.Token);
        if (scope.VerifiedLocalCodexLb)
            throw new ApiFault(503, "codex_dictation_unavailable", "ChatGPT dictation is unavailable with the configured codex-lb provider.");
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
        }, scope.VerifiedLocalCodexLb).ConfigureAwait(false);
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
