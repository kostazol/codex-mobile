using System.Buffers.Binary;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using CodexMobile.Core;
using CodexMobile.Core.Persistence;
using CodexMobile.Infrastructure.Codex;
using Xunit;

namespace CodexMobile.Tests;

public sealed class DesktopFrameTests
{
    internal static byte[] Frame(string json)
    {
        var bytes = Encoding.UTF8.GetBytes(json); var frame = new byte[bytes.Length + 4];
        BinaryPrimitives.WriteUInt32LittleEndian(frame, (uint)bytes.Length); bytes.CopyTo(frame, 4); return frame;
    }
    private static void Feed(DesktopStatusFrames frames, byte[] data, int chunk)
    { for (var offset = 0; offset < data.Length; offset += chunk) frames.Feed(data.AsSpan(offset, Math.Min(chunk, data.Length - offset))); }

    [Fact]
    public async Task DesktopProjectionMatchesTheRealLegacyStreamingDecoder()
    {
        var fixtures = Environment.GetEnvironmentVariable("CODEX_MOBILE_RECEIPT_FIXTURES") ?? throw new InvalidOperationException("Run server-test for legacy streaming fixtures.");
        using var cases = JsonDocument.Parse(await File.ReadAllBytesAsync(Path.Combine(fixtures, "ipc-cases.json"), TestContext.Current.CancellationToken));
        foreach (var row in cases.RootElement.EnumerateArray())
        {
            var body = row.GetProperty("body").GetString()!; var claims = row.GetProperty("claims").EnumerateArray().Select(value => value.GetString()).ToHashSet();
            var data = Frame(body); var chunks = data.Length > 16384 ? new[] { 65521 } : new[] { 1, 7, 65521 };
            foreach (var chunk in chunks)
            {
                var results = new JsonArray(); var decoder = new DesktopStatusFrames(value => results.Add(value), id => claims.Contains(id));
                if (row.TryGetProperty("rejected", out _))
                { Assert.Throws<ApiFault>(() => Feed(decoder, data, chunk)); Assert.Empty(results); }
                else
                {
                    Feed(decoder, data, chunk); decoder.Complete();
                    Assert.Equal(LegacyJson.Stringify(row.GetProperty("expected")), LegacyJson.Stringify(results));
                    Assert.Equal(row.GetProperty("peak").GetInt32(), decoder.ProjectionPeakBytes);
                }
            }
        }
        Assert.True(cases.RootElement.GetArrayLength() >= 150);
    }

    [Fact]
    public void LargeIgnoredTranscriptNeverAccumulatesAsAStringOrProjectedBody()
    {
        var ignored = new string('x', 32 * 1024 * 1024);
        var data = Frame("{\"type\":\"broadcast\",\"params\":{\"change\":{\"conversationState\":{\"resumeState\":\"resumed\",\"turns\":[{\"turnId\":\"turn\",\"status\":\"inProgress\",\"items\":[{\"body\":\"" + ignored + "\"}]}]}}}}");
        var results = new List<JsonObject>(); var decoder = new DesktopStatusFrames(results.Add);
        var before = GC.GetAllocatedBytesForCurrentThread();
        Feed(decoder, data, 65521); decoder.Complete();
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Single(results); Assert.DoesNotContain("items", results[0].ToJsonString());
        Assert.InRange(decoder.ProjectionPeakBytes, 1, 4096); Assert.InRange(decoder.ScalarPeakCharacters, 1, 256);
        Assert.True(allocated < 2 * 1024 * 1024, "The decoder allocated in proportion to an ignored transcript token.");
    }

    [Fact]
    public void FramingRetainsAdjacentMessagesAtEveryHeaderAndUnicodeSplit()
    {
        var first = Frame("{\"type\":\"response\",\"requestId\":\"Ω🙂\",\"result\":{\"ok\":true}}");
        var second = Frame("{\"type\":\"response\",\"requestId\":\"two\",\"result\":{\"applied\":false}}");
        var both = first.Concat(second).ToArray();
        for (var chunk = 1; chunk <= 9; chunk++)
        {
            var output = new List<JsonObject>(); var decoder = new DesktopStatusFrames(output.Add); Feed(decoder, both, chunk); decoder.Complete();
            Assert.Equal(2, output.Count); Assert.Equal("Ω🙂", output[0]["requestId"]!.GetValue<string>()); Assert.False(output[1]["result"]!["applied"]!.GetValue<bool>());
        }
    }

    [Fact]
    public void MalformedOrOverBudgetFramesPublishNothingAndPoisonOnlyTheirDecoder()
    {
        var bad = new List<byte[]> { new byte[4], Frame("{} trailing"), Frame("{\"a\":[1,]}"), Frame("{\"a\":{\"b\":true,}}"), Frame("{\"a\":false true}"), Frame("{\"a\":1+2}"), Frame("{\"a\":\"\\u12x0\"}") };
        var over = new byte[4]; BinaryPrimitives.WriteUInt32LittleEndian(over, DesktopStatusFrames.MaximumWireBytes + 1); bad.Add(over);
        foreach (var data in bad)
        {
            var received = 0; var decoder = new DesktopStatusFrames(_ => received++);
            Assert.Throws<ApiFault>(() => Feed(decoder, data, 1)); Assert.Equal(0, received);
            Assert.Throws<ApiFault>(() => decoder.Feed(Frame("{}"))); Assert.Throws<ApiFault>(decoder.Complete);
        }
        foreach (var size in new[] { 1, 3, 4, 8 })
        {
            var decoder = new DesktopStatusFrames(_ => throw new InvalidOperationException("An incomplete frame cannot publish.")); var data = Frame("{\"type\":\"response\"}"); decoder.Feed(data.AsSpan(0, size));
            Assert.Throws<ApiFault>(decoder.Complete);
        }
        var fresh = new DesktopStatusFrames(_ => { }); fresh.Feed(Frame("{}")); fresh.Complete();
    }

    [Fact]
    public void SelectedPatchOverflowInvalidatesNestedPermissionAndInstructionReplacements()
    {
        foreach (var replacement in new[]
        {
            new JsonObject { ["sandboxPolicy"] = new JsonObject { ["type"] = "workspaceWrite", ["futureUnknownPolicy"] = new string('x', 2049) } },
            new JsonObject { ["settings"] = new JsonObject { ["model"] = "model", ["reasoning_effort"] = "low", ["developer_instructions"] = new string('x', 65537) } }
        })
        {
            var target = replacement.ContainsKey("settings") ? "latestCollaborationMode" : "currentPermissions";
            var packet = new JsonObject { ["params"] = new JsonObject { ["change"] = new JsonObject { ["type"] = "patches", ["patches"] = new JsonArray(new JsonObject { ["op"] = "replace", ["path"] = new JsonArray(target), ["value"] = replacement }) } } };
            JsonObject? result = null; var decoder = new DesktopStatusFrames(value => result = value); decoder.Feed(Frame(packet.ToJsonString()));
            Assert.Equal("incomplete", result!["params"]!["change"]!["type"]!.GetValue<string>());
        }
    }

    [Fact]
    public void ClaimIdentityCannotChangeAfterItsBodyWasRetainedAndUtf8MustBeValid()
    {
        var received = 0; var decoder = new DesktopStatusFrames(_ => received++, id => id == "pending");
        Assert.Throws<ApiFault>(() => decoder.Feed(Frame("{\"type\":\"response\",\"requestId\":\"pending\",\"method\":\"thread-follower-remove-queued-message\",\"result\":{\"removed\":{\"private\":\"context\"}},\"requestId\":\"other\"}")));
        Assert.Equal(0, received);
        var bytes = Frame("{\"discard\":\"x\"}"); bytes[^3] = 0xff;
        Assert.Throws<ApiFault>(() => new DesktopStatusFrames(_ => received++).Feed(bytes)); Assert.Equal(0, received);
    }

    [Fact]
    public void NativeQueueRestorationPreservesUnmatchedUtf16ValuesAndKeys()
    {
        JsonObject? claim = null; var decoder = new DesktopStatusFrames(value => claim = value, id => id == "pending");
        decoder.Feed(Frame("{\"type\":\"response\",\"requestId\":\"pending\",\"method\":\"thread-follower-remove-queued-message\",\"result\":{\"removed\":{\"\\ud800\":\"\\udfff\"}}}"));
        var bytes = NativeJson.Serialize(new { restoreMessage = claim!["result"]!["removed"], text = "\ud800" });
        using var document = JsonDocument.Parse(bytes);
        Assert.Equal("{\"restoreMessage\":{\"\\ud800\":\"\\udfff\"},\"text\":\"\\ud800\"}", LegacyJson.Stringify(document.RootElement));
    }

    [Fact]
    public void NativeQueueRestorationSupportsAcceptedNestingBeyondTheDefaultRawWriterDepth()
    {
        JsonObject? claim = null; var decoder = new DesktopStatusFrames(value => claim = value, id => id == "pending");
        decoder.Feed(Frame("{\"type\":\"response\",\"requestId\":\"pending\",\"method\":\"thread-follower-remove-queued-message\",\"result\":{\"removed\":{\"nested\":" + new string('[', 70) + "\"leaf\"" + new string(']', 70) + "}}}"));
        var bytes = NativeJson.Serialize(new { restoreMessage = claim!["result"]!["removed"] });
        using var document = JsonDocument.Parse(bytes, new JsonDocumentOptions { MaxDepth = 128 }); Assert.Contains("leaf", document.RootElement.GetRawText());
        JsonNode? excessive = JsonValue.Create("leaf"); for (var index = 0; index < 130; index++) excessive = new JsonArray(excessive);
        Assert.Throws<InvalidDataException>(() => NativeJson.Serialize(new { restoreMessage = excessive }));
    }

    [Fact]
    public void BroadcastsCannotBorrowTheBodyOfAPendingQueueClaim()
    {
        JsonObject? result = null; var decoder = new DesktopStatusFrames(value => result = value, id => id == "pending");
        decoder.Feed(Frame("{\"type\":\"broadcast\",\"requestId\":\"pending\",\"method\":\"thread-follower-remove-queued-message\",\"result\":{\"removed\":{\"private\":\"context\"}}}"));
        Assert.False(result!["result"]!.AsObject().ContainsKey("removed"));
    }

    [Fact]
    public void ProjectedBudgetsApplyToDepthKeysScalarsAndTotalStatus()
    {
        var bodies = new[]
        {
            "{\"discard\":" + new string('[', 130) + "null" + new string(']', 130) + "}",
            "{\"" + new string('k', 257) + "\":false}",
            "{\"requestId\":\"" + new string('x', 2049) + "\"}",
            "{\"params\":{\"change\":{\"conversationState\":{\"turns\":[" + string.Join(',', Enumerable.Range(0, 2700).Select(index => "{\"turnId\":\"" + index + new string('x', 200) + "\",\"status\":\"completed\"}")) + "]}}}}"
        };
        var codes = new[] { "desktop_nesting_budget", "desktop_key_budget", "desktop_scalar_budget", "desktop_projection_budget" };
        for (var index = 0; index < bodies.Length; index++)
        {
            var decoder = new DesktopStatusFrames(_ => throw new InvalidOperationException("Over-budget state cannot publish."));
            Assert.Equal(codes[index], Assert.Throws<ApiFault>(() => decoder.Feed(Frame(bodies[index]))).Code);
        }
    }
}
