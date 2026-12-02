using System.Text.Json;
using System.Text.Json.Nodes;
using CodexMobile.Core;
using CodexMobile.Core.Persistence;
using CodexMobile.Core.Queues;
using CodexMobile.Infrastructure.Codex;
using Xunit;

namespace CodexMobile.Tests;

internal sealed class ClaimDocuments : IPrivateDocuments
{
    private readonly object gate = new();
    private byte[]? data;
    public int Writes, Reads;
    public HashSet<int> Failures { get; set; } = [];
    public Func<int, Task>? BeforeWrite { get; set; }
    public byte[]? Bytes { get { lock (gate) return data?.ToArray(); } set { lock (gate) data = value?.ToArray(); } }
    public Task<byte[]?> ReadAsync(string relativePath, int maximumBytes, CancellationToken ct = default)
    { Assert.Equal("queue-claims.json", relativePath); Interlocked.Increment(ref Reads); var value = Bytes; if (value?.Length > maximumBytes) throw new InvalidDataException(); return Task.FromResult(value); }
    public async Task WriteAsync(string relativePath, ReadOnlyMemory<byte> bytes, CancellationToken ct = default)
    {
        Assert.Equal("queue-claims.json", relativePath); var count = Interlocked.Increment(ref Writes);
        if (BeforeWrite is { } before) await before(count); if (Failures.Contains(count)) throw new IOException("Synthetic durable write refusal."); Bytes = bytes.ToArray();
    }
}

public sealed class QueueClaimTests
{
    private static string Fixtures => Environment.GetEnvironmentVariable("CODEX_MOBILE_RECEIPT_FIXTURES")!;
    private static string Text(JsonElement obj, string key) => obj.GetProperty(key).GetString()!;
    private static bool Flag(JsonElement obj, string key) => obj.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.True;
    private static QueueEvidence Evidence(string value) => Enum.Parse<QueueEvidence>(value, true);
    private static Exception Failure(string value) => value == "generic" ? new IOException("Synthetic transport failure") : new ApiFault(value == "unknown" ? 504 : 409,
        value == "unknown" ? "command_outcome_unknown" : value == "missing" ? "queue_item_unavailable" : "desktop_owner_unavailable", "Synthetic owner refusal");
    internal static JsonElement Native()
    { using var doc = JsonDocument.Parse("{\"id\":\"native\",\"clientUserMessageId\":\"client\",\"input\":[{\"type\":\"text\",\"text\":\"Original\"},{\"type\":\"image\",\"url\":\"data:image/png;base64,c3ludGhldGlj\"}]}"); return doc.RootElement.Clone(); }
    private static void Same(JsonElement expected, object? actual, string name)
    {
        using var value = JsonDocument.Parse(NativeJson.Serialize(actual!), new JsonDocumentOptions { MaxDepth = 128 });
        var left = LegacyJson.Stringify(expected); var right = LegacyJson.Stringify(value.RootElement);
        Assert.True(left == right, name + ": expected " + left[..Math.Min(400, left.Length)] + "; actual " + right[..Math.Min(400, right.Length)]);
    }
    [Fact(Timeout = 60000)]
    public async Task QueueClaimCheckpointRecoveryAndReconciliationMatchActualLegacyJournalTraces()
    {
        var ct = TestContext.Current.CancellationToken; using var fixtures = JsonDocument.Parse(await File.ReadAllBytesAsync(Path.Combine(Fixtures, "queue-claim-cases.json"), ct)); Assert.Equal(38, fixtures.RootElement.GetArrayLength());
        var bridge = new List<object>();
        foreach (var row in fixtures.RootElement.EnumerateArray())
        {
            var docs = new ClaimDocuments(); var clock = new TestClock { Now = DateTimeOffset.FromUnixTimeMilliseconds(row.GetProperty("baseTime").GetInt64()) }; var claims = new QueueClaims(docs, clock);
            try
            {
                var scope = Text(row, "scope"); var thread = Text(row, "threadId"); var epoch = Text(row, "epoch");
                foreach (var step in row.GetProperty("trace").EnumerateArray())
                {
                    var action = step.GetProperty("action"); var kind = Text(action, "kind"); var label = Text(row, "name") + "/" + kind;
                    docs.Failures = action.TryGetProperty("failWrites", out var failed) ? failed.EnumerateArray().Select(number => docs.Writes + number.GetInt32()).ToHashSet() : [];
                    var delivered = new List<JsonElement>(); var inspections = new List<JsonElement[]>(); object? error = null;
                    var currentScope = action.TryGetProperty("scope", out var chosenScope) ? chosenScope.GetString()! : scope;
                    var source = action.TryGetProperty("epoch", out var chosenEpoch) ? chosenEpoch.GetString() : Flag(row, "omitEpoch") && kind == "execute" ? null : epoch;
                    try
                    {
                        if (kind == "advance") clock.Now = clock.Now.AddMilliseconds(action.GetProperty("milliseconds").GetInt64());
                        else if (kind == "reopen") { await claims.DisposeAsync(); claims = new(docs, clock); }
                        else if (kind == "execute") await claims.ExecuteAsync(currentScope, thread, Text(action, "operation"), async hooks =>
                        {
                            if (Flag(action, "reserve")) await hooks.ReserveAsync(row.GetProperty("native")); if (Flag(action, "claimed")) await hooks.ClaimedAsync(); if (Flag(action, "replace")) await hooks.ReplacingAsync(row.GetProperty("replacement"));
                            if (action.TryGetProperty("error", out var problem)) throw Failure(problem.GetString()!);
                        }, action.TryGetProperty("maximum", out var maximum) ? maximum.GetInt32() : 20, source, ct: ct);
                        else if (kind == "recover") await claims.RecoverAsync(currentScope, thread, "claimed-original", Flag(action, "remove"), item =>
                        {
                            delivered.Add(item); if (action.TryGetProperty("error", out var problem)) throw Failure(problem.GetString()!); return Task.CompletedTask;
                        }, Text(action, "operation"), source, action.TryGetProperty("evidence", out var found) ? item => { inspections.Add([item]); return Task.FromResult(Evidence(found.GetString()!)); } : null, ct: ct);
                        else if (kind == "reconcile")
                        {
                            var checks = 0; await claims.ReconcileAsync(currentScope, thread, items => { inspections.Add(items); return Task.FromResult(Evidence(Text(action, "evidence"))); }, () =>
                            { if (Flag(action, "unauthorizedAfter") && ++checks > 1) throw new ApiFault(409, "source_changed", "Synthetic source change"); return Task.CompletedTask; }, source, Flag(action, "allowLegacy"), ct);
                        }
                        else throw new InvalidOperationException("Unknown synthetic queue action.");
                    }
                    catch (ApiFault problem) { error = new { status = problem.Status, code = problem.Code, retryable = problem.Retryable }; }
                    catch { error = new { generic = true }; }
                    Assert.Equal(step.TryGetProperty("error", out var expected), error is not null);
                    if (error is not null) Same(expected, error, label + " error");
                    Same(step.GetProperty("delivered"), delivered, label + " delivered"); Same(step.GetProperty("inspections"), inspections, label + " inspected"); Assert.Equal(step.GetProperty("writes").GetInt32(), docs.Writes);
                    using var state = docs.Bytes is { } bytes ? JsonDocument.Parse(bytes, new JsonDocumentOptions { MaxDepth = 128 }) : null;
                    // Undefined constructor slots in JS do not survive a JSON
                    // reload. Owned claim-wrapper key order is not a persisted
                    // contract; opaque native/replacement input order still is.
                    Same(StateShape(step.GetProperty("state")), state is null ? null : StateShape(state.RootElement), label + " state");
                    var page = await claims.PageAsync(scope, thread, epoch, ct); Same(step.GetProperty("page"), page, label + " page");
                    Same(step.GetProperty("ids"), await claims.ClientIdsAsync(thread, ct), label + " ids"); Same(step.GetProperty("resolutions"), await claims.ResolutionsAsync(scope, thread, epoch, ct), label + " resolutions");
                    var publicJson = System.Text.Encoding.UTF8.GetString(NativeJson.Serialize(page)); Assert.DoesNotContain("PRIVATE_NOT_PROJECTED", publicJson, StringComparison.Ordinal); Assert.DoesNotContain("private-document", publicJson, StringComparison.Ordinal); Assert.DoesNotContain("c3ludGhldGlj", publicJson, StringComparison.Ordinal);
                    await using var restored = new QueueClaims(docs, clock);
                    bridge.Add(new { state = state?.RootElement.Clone(), scope, threadId = thread, epoch, now = clock.Now.ToUnixTimeMilliseconds(), page = await restored.PageAsync(scope, thread, epoch, ct), ids = await restored.ClientIdsAsync(thread, ct), resolutions = await restored.ResolutionsAsync(scope, thread, epoch, ct) });
                }
            }
            finally { await claims.DisposeAsync(); }
        }
        await File.WriteAllBytesAsync(Path.Combine(Fixtures, "queue-claims-from-csharp.json"), NativeJson.Serialize(bridge), ct);
    }
    [Fact(Timeout = 30000)]
    public async Task QueueClaimUncommittedReservationIsInvisibleAndCannotRemoveNativeInputBeforeDurability()
    {
        var ct = TestContext.Current.CancellationToken; var docs = new ClaimDocuments { Failures = [1] }; var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        docs.BeforeWrite = async count => { if (count == 1) { entered.TrySetResult(); await release.Task; } };
        await using var claims = new QueueClaims(docs); var removals = 0;
        var reserving = claims.ExecuteAsync("scope", "chat", "operation", async hooks => { await hooks.ReserveAsync(Native()); removals++; await hooks.ClaimedAsync(); }, sourceEpoch: "epoch", ct: ct);
        try
        {
            await entered.Task.WaitAsync(ct); Assert.Empty(await claims.PageAsync("scope", "chat", "epoch", ct)); Assert.Empty(await claims.ClientIdsAsync("chat", ct)); Assert.Empty(await claims.ResolutionsAsync("scope", "chat", "epoch", ct)); Assert.Equal(0, removals);
            release.TrySetResult(); Assert.Equal("queue_storage_unavailable", (await Assert.ThrowsAsync<ApiFault>(() => reserving)).Code);
            await claims.ExecuteAsync("scope", "chat", "operation", async hooks => { await hooks.ReserveAsync(Native()); removals++; await hooks.ClaimedAsync(); }, sourceEpoch: "epoch", ct: ct); Assert.Equal(1, removals); Assert.Empty(await claims.PageAsync("scope", "chat", "epoch", ct)); Assert.Equal("accepted", Assert.Single(await claims.ResolutionsAsync("scope", "chat", "epoch", ct)).Outcome);
        }
        finally { release.TrySetResult(); await reserving.ContinueWith(_ => { }, ct); }
    }
    [Fact(Timeout = 30000)]
    public async Task QueueClaimCallerCancellationAndSharedDisposalRetainOwnedCheckpointsAndCloseEscapedHooks()
    {
        var ct = TestContext.Current.CancellationToken; var docs = new ClaimDocuments(); var claims = new QueueClaims(docs); QueueClaimHooks? escaped = null;
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); using var caller = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var executing = claims.ExecuteAsync("scope", "chat", "operation", async hooks => { escaped = hooks; await hooks.ReserveAsync(Native()); await hooks.ClaimedAsync(); entered.TrySetResult(); await release.Task; }, sourceEpoch: "epoch", ct: caller.Token);
        try
        {
            await entered.Task.WaitAsync(ct); caller.Cancel(); await Assert.ThrowsAnyAsync<OperationCanceledException>(() => executing);
            var stopping = claims.DisposeAsync().AsTask(); Assert.Same(stopping, claims.DisposeAsync().AsTask()); Assert.False(stopping.IsCompleted);
            Assert.Equal("queue_storage_unavailable", (await Assert.ThrowsAsync<ApiFault>(() => claims.PageAsync("scope", "chat", "epoch", ct))).Code);
            release.TrySetResult(); await stopping; var writes = docs.Writes; await Assert.ThrowsAsync<InvalidOperationException>(() => escaped!.ReserveAsync(Native())); Assert.Equal(writes, docs.Writes);
            await using var next = new QueueClaims(docs); Assert.Empty(await next.PageAsync("scope", "chat", "epoch", ct)); Assert.Equal("accepted", Assert.Single(await next.ResolutionsAsync("scope", "chat", "epoch", ct)).Outcome);
        }
        finally { release.TrySetResult(); await claims.DisposeAsync(); }
    }
    private static JsonElement StateShape(JsonElement value)
    {
        if (value.ValueKind == JsonValueKind.Null) return value;
        var state = LegacyJson.Own(value)!.AsObject(); var rows = state["rows"]!.AsObject();
        foreach (var key in rows.Select(pair => pair.Key).ToArray())
        {
            var row = rows[key]!.AsObject(); var ordered = new JsonObject(); foreach (var pair in row.OrderBy(pair => pair.Key, StringComparer.Ordinal)) ordered[pair.Key] = pair.Value?.DeepClone(); rows[key] = ordered;
        }
        using var doc = JsonDocument.Parse(LegacyJson.Stringify(state), new JsonDocumentOptions { MaxDepth = 128 }); return doc.RootElement.Clone();
    }
    [Fact(Timeout = 30000)]
    public async Task QueueClaimAlreadyCanceledCallsCannotReserveOrRecoverAnyOwnerInstruction()
    {
        var ct = TestContext.Current.CancellationToken; using var canceled = new CancellationTokenSource(); canceled.Cancel();
        var docs = new ClaimDocuments(); var claims = new QueueClaims(docs); var owners = 0;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => claims.ExecuteAsync("scope", "chat", "operation", async hooks => { owners++; await hooks.ReserveAsync(Native()); }, ct: canceled.Token));
        await claims.DisposeAsync(); Assert.Equal(0, owners); Assert.Equal(0, docs.Writes);
        var next = new QueueClaims(docs);
        await Assert.ThrowsAsync<ApiFault>(() => next.ExecuteAsync("scope", "chat", "original", async hooks => { await hooks.ReserveAsync(Native()); await hooks.ClaimedAsync(); throw new ApiFault(409, "desktop_owner_unavailable", "Synthetic known refusal"); }, sourceEpoch: "epoch", ct: ct));
        var writes = docs.Writes; var inspections = 0;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => next.RecoverAsync("scope", "chat", "claimed-original", false, _ => { owners++; return Task.CompletedTask; }, "recover", "epoch", _ => { inspections++; return Task.FromResult(QueueEvidence.Absent); }, ct: canceled.Token));
        await next.DisposeAsync(); Assert.Equal(0, owners); Assert.Equal(0, inspections); Assert.Equal(writes, docs.Writes);
    }
    [Fact(Timeout = 30000)]
    public async Task QueueClaimWaitingCheckpointDoesNotCloneLargeNativeInputBeforeSerializedAdmission()
    {
        var ct = TestContext.Current.CancellationToken; var docs = new ClaimDocuments(); await using var claims = new QueueClaims(docs);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); var writeRelease = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); var ownerRelease = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var borrowed = new TaskCompletionSource<QueueClaimHooks>(TaskCreationOptions.RunContinuationsAsynchronously); docs.BeforeWrite = async count => { if (count == 2) { entered.TrySetResult(); await writeRelease.Task; } };
        var first = claims.ExecuteAsync("scope", "chat", "original", async hooks => { await hooks.ReserveAsync(Native()); borrowed.TrySetResult(hooks); await ownerRelease.Task; }, ct: ct);
        var hooks = await borrowed.Task.WaitAsync(ct); var blocker = claims.ExecuteAsync("scope", "other-chat", "other", hooks => hooks.ReserveAsync(Native()), ct: ct); await entered.Task.WaitAsync(ct);
        using var native = JsonDocument.Parse("{\"id\":\"large\",\"clientUserMessageId\":\"large-client\",\"input\":[{\"type\":\"text\",\"text\":\"" + new string('x', 1024 * 1024) + "\"}]}"); Task? checkpoint = null;
        try
        {
            var before = GC.GetAllocatedBytesForCurrentThread(); checkpoint = hooks.ClaimedAsync(native.RootElement); var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            Assert.True(allocated < 128 * 1024, "A queued checkpoint cloned its borrowed native input before admission: " + allocated); Assert.False(checkpoint.IsCompleted);
            writeRelease.TrySetResult(); await checkpoint; ownerRelease.TrySetResult(); await Task.WhenAll(first, blocker);
        }
        finally
        {
            writeRelease.TrySetResult();
            try { if (checkpoint is not null) await checkpoint; }
            finally { ownerRelease.TrySetResult(); await Task.WhenAll(first, blocker); }
        }
    }
    [Fact(Timeout = 30000)]
    public async Task QueueClaimLateInspectionCannotSettleOrEraseAnActiveRecovery()
    {
        var ct = TestContext.Current.CancellationToken; var docs = new ClaimDocuments(); var clock = new TestClock(); await using var claims = new QueueClaims(docs, clock);
        await Assert.ThrowsAsync<ApiFault>(() => claims.ExecuteAsync("scope", "chat", "original", async hooks => { await hooks.ReserveAsync(Native()); await hooks.ClaimedAsync(); throw new ApiFault(409, "desktop_owner_unavailable", "Synthetic known refusal"); }, sourceEpoch: "epoch", ct: ct));
        clock.Now = clock.Now.AddMinutes(1); var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); var readRelease = new TaskCompletionSource<QueueEvidence>(TaskCreationOptions.RunContinuationsAsynchronously);
        var writing = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); var writeRelease = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var checking = claims.ReconcileAsync("scope", "chat", _ => { entered.TrySetResult(); return readRelease.Task; }, () => Task.CompletedTask, "epoch", ct: ct); await entered.Task.WaitAsync(ct);
        var recovery = claims.RecoverAsync("scope", "chat", "claimed-original", false, async _ => { writing.TrySetResult(); await writeRelease.Task; }, "recovery", "epoch", _ => Task.FromResult(QueueEvidence.Absent), ct: ct);
        try
        {
            await writing.Task.WaitAsync(ct); var writes = docs.Writes; readRelease.TrySetResult(QueueEvidence.Delivered); await checking;
            Assert.Equal(writes, docs.Writes); Assert.Equal("uncertain", Assert.Single(await claims.PageAsync("scope", "chat", "epoch", ct)).State); Assert.Empty(await claims.ResolutionsAsync("scope", "chat", "epoch", ct));
            writeRelease.TrySetResult(); await recovery; Assert.Empty(await claims.PageAsync("scope", "chat", "epoch", ct)); Assert.Equal(2, (await claims.ResolutionsAsync("scope", "chat", "epoch", ct)).Length);
        }
        finally { readRelease.TrySetResult(QueueEvidence.Unknown); writeRelease.TrySetResult(); await Task.WhenAll(checking, recovery); }
    }
    [Fact(Timeout = 30000)]
    public async Task QueueClaimInitializationCanRetryARepairedJournalWithoutPublishingAColdReservation()
    {
        var ct = TestContext.Current.CancellationToken; var docs = new ClaimDocuments { Bytes = System.Text.Encoding.UTF8.GetBytes("{\"schema\":2,\"rows\":{}}") }; await using var claims = new QueueClaims(docs);
        await Assert.ThrowsAsync<InvalidDataException>(() => claims.PageAsync("scope", "chat", "epoch", ct));
        var seed = new { schema = 1, rows = new Dictionary<string, object> { [LegacyJson.Key("scope", "original")] = new { sourceEpoch = "epoch", scope = "scope", threadId = "chat", operationId = "original", native = Native(), stage = "reserved", createdAt = 1000 } }, receipts = Array.Empty<object>() };
        var repaired = NativeJson.Serialize(seed); docs.Bytes = repaired; var page = await claims.PageAsync("scope", "chat", "epoch", ct);
        Assert.Equal("uncertain", Assert.Single(page).State); Assert.False(page[0].CanSendNow); Assert.Equal(0, docs.Writes); Assert.Equal(repaired, docs.Bytes); Assert.Equal(2, docs.Reads);
    }
    [Fact(Timeout = 30000)]
    public async Task QueueClaimWaitingMutationsRecheckAdmissionAfterTheSerializedWriter()
    {
        var ct = TestContext.Current.CancellationToken; var docs = new ClaimDocuments(); await using var claims = new QueueClaims(docs);
        await Assert.ThrowsAsync<ApiFault>(() => claims.ExecuteAsync("scope", "chat", "original", async hooks => { await hooks.ReserveAsync(Native()); await hooks.ClaimedAsync(); throw new ApiFault(409, "desktop_owner_unavailable", "Synthetic known refusal"); }, sourceEpoch: "epoch", ct: ct));
        var held = docs.Writes + 1; var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        docs.BeforeWrite = async count => { if (count == held) { entered.TrySetResult(); await release.Task; } };
        var blocker = claims.ExecuteAsync("scope", "unrelated", "other", hooks => hooks.ReserveAsync(Native()), sourceEpoch: "epoch", ct: ct); await entered.Task.WaitAsync(ct);
        var authorized = true; var checks = 0; var nativeRemovals = 0;
        var queued = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task Admit() { Interlocked.Increment(ref checks); if (!authorized) throw ApiFault.SourceChanged(); return Task.CompletedTask; }
        var reserve = claims.ExecuteAsync("scope", "chat", "new", async hooks => { var checkpoint = hooks.ReserveAsync(Native()); queued.TrySetResult(); await checkpoint; nativeRemovals++; }, sourceEpoch: "epoch", admit: Admit, ct: ct);
        var remove = claims.RecoverAsync("scope", "chat", "claimed-original", true, _ => throw new InvalidOperationException("Removal cannot dispatch."), sourceEpoch: "epoch", admit: Admit, ct: ct);
        try
        {
            await queued.Task.WaitAsync(ct); Assert.Equal(0, checks); authorized = false; release.TrySetResult(); await blocker;
            Assert.Equal("source_changed", (await Assert.ThrowsAsync<ApiFault>(() => reserve)).Code); Assert.Equal("source_changed", (await Assert.ThrowsAsync<ApiFault>(() => remove)).Code); Assert.Equal(0, nativeRemovals); Assert.Equal(2, checks);
            Assert.Single(await claims.PageAsync("scope", "chat", "epoch", ct));
            await using var reopened = new QueueClaims(docs); Assert.Equal("client", Assert.Single(await reopened.ClientIdsAsync("chat", ct)));
        }
        finally { release.TrySetResult(); await Task.WhenAll(blocker.ContinueWith(_ => { }, ct), reserve.ContinueWith(_ => { }, ct), remove.ContinueWith(_ => { }, ct)); }
    }
}
