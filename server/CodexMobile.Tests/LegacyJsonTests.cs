using System.Text.Json;
using CodexMobile.Core.Persistence;
using CodexMobile.Contracts;
using Xunit;

namespace CodexMobile.Tests;

public sealed class LegacyJsonTests
{
    [Fact]
    public void HashesMatchNodeStringifyForUnicodePropertyOrderingAndFloatingPointValues()
    {
        var file = Path.Combine(AppContext.BaseDirectory, "Fixtures", "legacy-json.json");
        using var fixtures = JsonDocument.Parse(File.ReadAllBytes(file));
        Assert.True(fixtures.RootElement.GetArrayLength() >= 2048);
        foreach (var fixture in fixtures.RootElement.EnumerateArray())
        {
            using var value = JsonDocument.Parse(fixture.GetProperty("input").GetString()!);
            Assert.Equal(fixture.GetProperty("stringified").GetString(), LegacyJson.Stringify(value.RootElement));
            Assert.Equal(fixture.GetProperty("revision").GetString(), LegacyJson.Revision(value.RootElement));
        }
    }

    [Theory]
    [InlineData("")]
    [InlineData(",\"projectId\":null")]
    [InlineData(",\"projectId\":\"fixture-project\"")]
    public void ThreadProjectReferencePreservesMissingNullAndAssignedValues(string field)
    {
        var json = "{\"id\":\"fixture\",\"title\":\"Synthetic\",\"updatedAt\":1,\"phase\":\"idle\",\"queued\":false,\"project\":null" + field + "}";
        var thread = JsonSerializer.Deserialize<ThreadSummary>(json, ApiJson.Wire)!;
        Assert.Equal(field.Length > 0, thread.HasProjectId);
        using var original = JsonDocument.Parse(json);
        using var restored = JsonDocument.Parse(JsonSerializer.Serialize(thread, ApiJson.Wire));
        Assert.Equal(LegacyJson.Stringify(original.RootElement), LegacyJson.Stringify(restored.RootElement));
    }
}
