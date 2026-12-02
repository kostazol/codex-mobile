using System.Text.Json;
using CodexMobile.Contracts;
using CodexMobile.Core;
using Xunit;

namespace CodexMobile.Tests;

public sealed class NativeCompatibilityErrorContractTests
{
    [Fact]
    public void OrdinaryApiErrorsRetainTheExistingThreeFieldWireObject()
    {
        var fault = new ApiFault(503, "desktop_unavailable", "Open Desktop and retry.", true);
        var body = fault.Body;
        Assert.Null(fault.RequiredAction); Assert.Null(body.RequiredAction);
        Assert.Equal("{\"error\":\"desktop_unavailable\",\"message\":\"Open Desktop and retry.\",\"retryable\":true}", JsonSerializer.Serialize(body, ApiJson.Wire));
        var (error, message, retryable) = body;
        Assert.Equal(fault.Code, error); Assert.Equal(fault.Message, message); Assert.Equal(fault.Retryable, retryable);
    }

    [Theory]
    [InlineData(422, "command_rejected")]
    [InlineData(503, "desktop_incompatible")]
    public void CompatibilityActionIsAdditiveToTheExistingErrorContract(int status, string code)
    {
        var fault = new ApiFault(status, code, "The PC server adapter needs an update.", true) { RequiredAction = "adapt_pc_server" };
        var json = JsonSerializer.Serialize(fault.Body, ApiJson.Wire);
        using var document = JsonDocument.Parse(json);
        Assert.Equal(4, document.RootElement.EnumerateObject().Count());
        Assert.Equal(code, document.RootElement.GetProperty("error").GetString());
        Assert.Equal(fault.Message, document.RootElement.GetProperty("message").GetString());
        Assert.True(document.RootElement.GetProperty("retryable").GetBoolean());
        Assert.Equal("adapt_pc_server", document.RootElement.GetProperty("requiredAction").GetString());
        Assert.Equal("adapt_pc_server", JsonSerializer.Deserialize<ApiError>(json, ApiJson.Wire)!.RequiredAction);
    }
}
