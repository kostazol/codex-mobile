using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using CodexMobile.Core;
using CodexMobile.Core.Commands;
using CodexMobile.Core.Persistence;
using CodexMobile.Core.Queues;
using Xunit;

namespace CodexMobile.Tests;

public sealed class CoreQueueCompatibilityTests
{
    private static string Fixtures => Environment.GetEnvironmentVariable("CODEX_MOBILE_RECEIPT_FIXTURES")!;
    private static JsonElement Element(JsonNode? value) { using var doc = JsonDocument.Parse(LegacyJson.Stringify(value), new JsonDocumentOptions { MaxDepth = 128 }); return doc.RootElement.Clone(); }
    private static JsonNode? Own(JsonElement value) => LegacyJson.Own(value);
    private static string Text(JsonElement value, string key) => value.GetProperty(key).GetString()!;
    private static string? Optional(JsonElement value, string key) => value.TryGetProperty(key, out var field) ? field.GetString() : null;
    private static bool Flag(JsonElement value, string key) => value.TryGetProperty(key, out var field) && field.ValueKind == JsonValueKind.True;
    private static JsonNode Error(Exception error) => error is ApiFault fault ? new JsonObject { ["status"] = fault.Status, ["code"] = fault.Code, ["message"] = fault.Message, ["retryable"] = fault.Retryable } : new JsonObject { ["generic"] = true };
    private static void Fail(string? kind)
    {
        if (kind is null) return;
        if (kind == "generic") throw new IOException("Synthetic delivery failure");
        throw new ApiFault(kind == "unknown" ? 504 : kind == "waiting" ? 409 : 422, kind == "unknown" ? "command_outcome_unknown" : kind == "waiting" ? "queue_waiting" : "command_rejected", "Synthetic delivery refusal");
    }
    private static void Same(JsonElement expected, JsonNode? actual, string label)
    {
        var left = LegacyJson.Stringify(expected); var right = LegacyJson.Stringify(actual);
        Assert.True(left == right, label + ": expected " + left[..Math.Min(500, left.Length)] + "; actual " + right[..Math.Min(500, right.Length)]);
    }
    private static JsonNode? State(MemoryDocuments docs, string file) { if (!docs.Data.TryGetValue(file, out var bytes)) return null; using var doc = JsonDocument.Parse(bytes, new JsonDocumentOptions { MaxDepth = 128 }); return Own(doc.RootElement); }
    [Fact(Timeout = 60000)]
    public async Task LegacyCoreQueueMatchesActualStorageEditPauseRecoveryDispatchAndReceiptTraces()
    {
        var ct = TestContext.Current.CancellationToken; using var fixtures = JsonDocument.Parse(await File.ReadAllBytesAsync(Path.Combine(Fixtures, "core-queue-cases.json"), ct), new JsonDocumentOptions { MaxDepth = 128 });
        Assert.Equal(12, fixtures.RootElement.GetArrayLength()); var bridge = new JsonArray();
        foreach (var config in fixtures.RootElement.EnumerateArray())
        {
            var docs = new MemoryDocuments(); if (config.GetProperty("initial").ValueKind != JsonValueKind.Null) docs.Data["mobile-queue.json"] = Encoding.UTF8.GetBytes(LegacyJson.Stringify(config.GetProperty("initial")));
            var clock = new TestClock { Now = DateTimeOffset.FromUnixTimeMilliseconds(config.GetProperty("baseTime").GetInt64()) }; var calls = new List<JsonNode?>(); var queue = new LegacyMobileQueue(docs, clock);
            var scope = Text(config, "scope"); var thread = Text(config, "threadId"); var trace = config.GetProperty("trace");
            try
            {
                foreach (var step in trace.EnumerateArray())
                {
                    var action = step.GetProperty("action"); calls.Clear(); JsonNode? error = null;
                    var owner = Optional(action, "scope") ?? scope; var chat = Optional(action, "threadId") ?? thread;
                    try
                    {
                        switch (Text(action, "kind"))
                        {
                            case "remove": await queue.RemoveAsync(owner, chat, action.GetProperty("request"), ct: ct); break;
                            case "replay": await queue.RemoveAsync(owner, chat, trace[action.GetProperty("step").GetInt32()].GetProperty("action").GetProperty("request"), ct: ct); break;
                            case "reopen": await queue.DisposeAsync(); queue = new(docs, clock); break;
                            case "pauseAll": await queue.PauseAllAsync(ct); break;
                            case "recover": await queue.RecoverAsync(owner, chat, Text(action, "itemId"), value => { calls.Add(new JsonObject { ["kind"] = "recover", ["item"] = Own(value) }); Fail(Optional(action, "error")); return Task.CompletedTask; }, Optional(action, "expectedRevision"), ct: ct); break;
                            default: throw new InvalidOperationException();
                        }
                    }
                    catch (Exception failure) { error = Error(failure); }
                    var label = Text(config, "name") + "/" + Text(action, "kind"); Same(step.TryGetProperty("error", out var expectedError) ? expectedError : JsonSerializer.SerializeToElement<object?>(null), error, label + " error");
                    var pages = new JsonArray(); foreach (var lane in config.GetProperty("lanes").EnumerateArray()) pages.Add(Own(await queue.PageAsync(lane[0].GetString()!, lane[1].GetString()!, ct)));
                    Same(step.GetProperty("pages"), pages, label + " pages"); Same(step.GetProperty("calls"), new JsonArray(calls.Select(value => value?.DeepClone()).ToArray()), label + " calls"); Same(step.GetProperty("state"), State(docs, "mobile-queue.json"), label + " state");
                    var saved = State(docs, "mobile-queue.json"); await using var reopened = new LegacyMobileQueue(docs, clock); var reopenedPages = new JsonArray();
                    foreach (var lane in config.GetProperty("lanes").EnumerateArray()) reopenedPages.Add(Own(await reopened.PageAsync(lane[0].GetString()!, lane[1].GetString()!, ct)));
                    bridge.Add(new JsonObject { ["state"] = saved, ["now"] = clock.Now.ToUnixTimeMilliseconds(), ["lanes"] = Own(config.GetProperty("lanes")), ["pages"] = reopenedPages });
                }
            }
            finally { await queue.DisposeAsync(); }
        }
        await File.WriteAllTextAsync(Path.Combine(Fixtures, "core-queue-from-csharp.json"), LegacyJson.Stringify(bridge), ct);
    }
    [Fact(Timeout = 60000)]
    public async Task SharedCoreQueueMatchesActualNativeClaimsExplicitRecoveryAndExactReceiptReconciliation()
    {
        var ct = TestContext.Current.CancellationToken; using var fixtures = JsonDocument.Parse(await File.ReadAllBytesAsync(Path.Combine(Fixtures, "shared-core-queue-cases.json"), ct), new JsonDocumentOptions { MaxDepth = 128 }); Assert.Equal(16, fixtures.RootElement.GetArrayLength()); var bridge = new JsonArray();
        foreach (var config in fixtures.RootElement.EnumerateArray())
        {
            var docs = new MemoryDocuments(); if (config.GetProperty("initial").ValueKind != JsonValueKind.Null) docs.Data["mobile-queue.json"] = Encoding.UTF8.GetBytes(LegacyJson.Stringify(config.GetProperty("initial")));
            var clock = new TestClock { Now = DateTimeOffset.FromUnixTimeMilliseconds(config.GetProperty("baseTime").GetInt64()) }; await using var legacy = new LegacyMobileQueue(docs, time: clock);
            var archive = new MemoryArchive(); var journal = new CommandJournal(docs, archive); var claims = new QueueClaims(docs, clock); var shared = new SharedQueue(legacy, journal, claims);
            var scope = Text(config, "scope"); var thread = Text(config, "threadId"); var epoch = Text(config, "epoch"); var trace = config.GetProperty("trace"); var page = Own(config.GetProperty("initialNativePage"))!.AsObject(); var calls = new List<JsonNode?>();
            SharedQueueHost Host(JsonElement action) => new(_ => Task.FromResult(Element(page)), (id, request, _) =>
            {
                calls.Add(new JsonObject { ["kind"] = "mutate", ["threadId"] = id, ["request"] = Own(request) }); Fail(Optional(action, "error")); page["revision"] = LegacyJson.Revision(Element(new JsonObject { ["request"] = Own(request) })); return Task.CompletedTask;
            }, (id, value, immediate) => { calls.Add(new JsonObject { ["kind"] = "recover", ["threadId"] = id, ["item"] = Own(value), ["immediate"] = immediate }); Fail(Optional(action, "error")); return Task.CompletedTask; }, () => Task.CompletedTask, epoch, AssertCurrent: () => Task.CompletedTask,
                Claim: Flag(action, "claim") ? async (id, item, expectedRevision, hooks) => { Assert.Equal((string?)page["revision"], expectedRevision); await hooks.ReserveAsync(config.GetProperty("native")); calls.Add(new JsonObject { ["kind"] = "claim", ["threadId"] = id, ["itemId"] = item }); await hooks.ClaimedAsync(); Fail(Optional(action, "error")); page["revision"] = "after-claim"; } : null,
                RecoverClaim: (id, value, immediate) => { calls.Add(new JsonObject { ["kind"] = "recoverClaim", ["threadId"] = id, ["item"] = Own(value), ["immediate"] = immediate }); Fail(Optional(action, "error")); return Task.CompletedTask; },
                Reconcile: Optional(action, "evidence") is { } evidence ? (_, values) => { calls.Add(new JsonObject { ["kind"] = "inspect", ["items"] = new JsonArray(values.Select(Own).ToArray()) }); return Task.FromResult(Enum.Parse<QueueEvidence>(evidence, true)); } : null);
            try
            {
                foreach (var step in trace.EnumerateArray())
                {
                    var action = step.GetProperty("action"); calls.Clear(); JsonNode? error = null; var kind = Text(action, "kind");
                    try
                    {
                        if (kind == "mutate") { if (!Flag(action, "stale")) _ = await shared.PageAsync(scope, thread, Host(action), ct); await shared.MutateAsync(scope, thread, action.GetProperty("request"), Host(action), ct); }
                        else if (kind == "replay") await shared.MutateAsync(scope, thread, trace[action.GetProperty("step").GetInt32()].GetProperty("action").GetProperty("request"), Host(action), ct);
                        else if (kind == "advance") clock.Now += TimeSpan.FromMilliseconds(action.GetProperty("milliseconds").GetInt64());
                        else if (kind == "reopen") { await shared.DisposeAsync(); await claims.DisposeAsync(); await journal.DisposeAsync(); journal = new(docs, archive); claims = new(docs, clock); shared = new(legacy, journal, claims); }
                        else Assert.Equal("page", kind);
                    }
                    catch (Exception failure) { error = Error(failure); }
                    var label = Text(config, "name") + "/" + kind;
                    Same(step.TryGetProperty("error", out var expectedError) ? expectedError : JsonSerializer.SerializeToElement<object?>(null), error, label + " error");
                    var value = await shared.PageAsync(scope, thread, Host(action), ct); Same(step.GetProperty("page"), Own(value), label + " page"); Same(step.GetProperty("nativePage"), page, label + " native"); Same(step.GetProperty("calls"), new JsonArray(calls.Select(value => value?.DeepClone()).ToArray()), label + " calls");
                    Same(step.GetProperty("states").GetProperty("mobile"), State(docs, "mobile-queue.json"), label + " mobile");
                    bridge.Add(new JsonObject
                    {
                        ["scope"] = scope, ["threadId"] = thread, ["epoch"] = epoch, ["now"] = clock.Now.ToUnixTimeMilliseconds(), ["nativePage"] = page.DeepClone(), ["page"] = Own(value),
                        ["request"] = kind == "mutate" ? Own(action.GetProperty("request")) : kind == "replay" ? Own(trace[action.GetProperty("step").GetInt32()].GetProperty("action").GetProperty("request")) : null, ["error"] = error?.DeepClone(),
                        ["states"] = new JsonObject { ["mobile-queue.json"] = State(docs, "mobile-queue.json"), ["queue-claims.json"] = State(docs, "queue-claims.json"), ["operations.json"] = State(docs, "operations.json") }
                    });
                }
            }
            finally { await shared.DisposeAsync(); await claims.DisposeAsync(); await journal.DisposeAsync(); }
        }
        await File.WriteAllTextAsync(Path.Combine(Fixtures, "shared-core-queue-from-csharp.json"), LegacyJson.Stringify(bridge), ct);
    }
}
