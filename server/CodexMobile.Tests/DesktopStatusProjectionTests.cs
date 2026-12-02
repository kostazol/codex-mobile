using System.Text.Json;
using System.Text.Json.Nodes;
using CodexMobile.Core.Persistence;
using CodexMobile.Infrastructure.Codex;
using Xunit;

namespace CodexMobile.Tests;

public sealed class DesktopStatusProjectionTests
{
    [Fact]
    public void PrototypeNamedSchemaFieldsNeverBecomeAnApparentlyEmptyConsentForm()
    {
        foreach (var key in new[] { "__proto__", "constructor", "prototype" })
        foreach (var before in new[] { true, false })
        {
            var unsafeFields = $"\"{key}\":{{\"field\":true}}";
            var misleading = "\"__hasUnknownFields\":false";
            var schema = "{\"type\":\"object\",\"properties\":{},\"required\":[],\"additionalProperties\":false," + (before ? unsafeFields + "," + misleading : misleading + "," + unsafeFields) + "}";
            var raw = "{\"type\":\"broadcast\",\"params\":{\"change\":{\"conversationState\":{\"resumeState\":\"resumed\",\"requests\":[{\"id\":42,\"method\":\"mcpServer/elicitation/request\",\"params\":{\"mode\":\"form\",\"requestedSchema\":" + schema + "}}]}}}}";
            JsonObject? packet = null; var frames = new DesktopStatusFrames(value => packet = value); frames.Feed(DesktopFrameTests.Frame(raw)); frames.Complete();
            var summary = DesktopStatusProjection.Summary(packet!["params"]!["change"]!["conversationState"]!.AsObject());
            var result = summary["requests"]![0]!["params"]!["requestedSchema"]!.AsObject();
            Assert.Contains("__hasUnknownFields", result.Select(pair => pair.Key));
            Assert.DoesNotContain(key, result.Select(pair => pair.Key));
        }
    }
    [Fact]
    public async Task StatusSummariesAndPatchesMatchTheActualLegacyDesktopAdapter()
    {
        var fixtures = Environment.GetEnvironmentVariable("CODEX_MOBILE_RECEIPT_FIXTURES") ?? throw new InvalidOperationException("Run server-test for the actual legacy status oracle.");
        using var cases = JsonDocument.Parse(await File.ReadAllBytesAsync(Path.Combine(fixtures, "status-cases.json"), TestContext.Current.CancellationToken));
        foreach (var row in cases.RootElement.EnumerateArray())
        {
            var state = JsonNode.Parse(row.GetProperty("source").GetRawText())!.AsObject();
            var initial = DesktopStatusProjection.Summary(state);
            Assert.Equal(LegacyJson.Stringify(row.GetProperty("initial")), LegacyJson.Stringify(initial));
            if (row.TryGetProperty("change", out var change))
            {
                var patches = JsonNode.Parse(change.GetProperty("patches").GetRawText())!.AsArray();
                if (row.GetProperty("expected").ValueKind == JsonValueKind.Null) { Assert.Throws<InvalidDataException>(() => DesktopStatusProjection.Patch(initial, patches)); continue; }
                initial = DesktopStatusProjection.Patch(initial, patches);
            }
            Assert.Equal(LegacyJson.Stringify(row.GetProperty("expected")), LegacyJson.Stringify(initial));
            Assert.Equal(row.GetProperty("phase").GetString(), DesktopStatusProjection.Phase(initial));
        }
        Assert.True(cases.RootElement.GetArrayLength() >= 35);
    }
}
