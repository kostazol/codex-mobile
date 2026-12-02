using System.Text.Json;
using CodexMobile.Core;
using CodexMobile.Infrastructure.Codex;
using Xunit;

namespace CodexMobile.Tests;

public sealed class AccountCompatibilityTests
{
    [Fact]
    public async Task NativeAccountValidationAndIdentityMatchTheActualLegacyAdapter()
    {
        var fixtures = Environment.GetEnvironmentVariable("CODEX_MOBILE_RECEIPT_FIXTURES")
            ?? throw new InvalidOperationException("Run server-test for independent legacy account fixtures.");
        using var data = JsonDocument.Parse(await File.ReadAllBytesAsync(Path.Combine(fixtures, "account-cases.json"), TestContext.Current.CancellationToken));
        var clock = new AccountClock();
        foreach (var row in data.RootElement.GetProperty("credentials").EnumerateArray())
        {
            var input = row.GetProperty("input"); var value = new NativeAuthSnapshot(input.GetProperty("account"), input.GetProperty("requirements"), input.GetProperty("auth"));
            if (row.TryGetProperty("error", out var error)) Assert.Equal(error.GetString(), Assert.Throws<ApiFault>(() => NativeLogin.Validate(value, clock)).Code);
            else
            {
                var actual = NativeLogin.Validate(value, clock); var expected = row.GetProperty("expected"); var login = expected.GetProperty("login");
                Assert.Equal(expected.GetProperty("expiresAt").GetDouble(), actual.ExpiresAtMilliseconds);
                Assert.Equal(login.GetProperty("accessToken").GetString(), actual.AccessToken);
                Assert.Equal(login.GetProperty("chatgptAccountId").GetString(), actual.ChatgptAccountId);
                Assert.Equal(login.TryGetProperty("chatgptPlanType", out var plan) ? plan.GetString() : null, actual.ChatgptPlanType);
            }
        }
        var selected = default(JsonElement);
        var factory = new FixtureRpcFactory
        {
            Create = () =>
            {
                var transport = new FixtureRpcTransport();
                transport.OnSend = request =>
                {
                    var method = request.GetProperty("method").GetString();
                    if (method == "account/read") transport.Reply(request, selected);
                    else Assert.Contains(method, new[] { "initialize", "initialized" });
                };
                return transport;
            }
        };
        await using var rpc = new NativeRpc(factory, clock);
        foreach (var row in data.RootElement.GetProperty("identities").EnumerateArray())
        {
            selected = row.GetProperty("input");
            if (row.TryGetProperty("error", out var error)) Assert.Equal(error.GetString(), (await Assert.ThrowsAsync<ApiFault>(() => rpc.IdentityAsync(TestContext.Current.CancellationToken))).Code);
            else Assert.Equal(row.GetProperty("expected").GetString(), await rpc.IdentityAsync(TestContext.Current.CancellationToken));
        }
        Assert.Equal(17, data.RootElement.GetProperty("credentials").GetArrayLength()); Assert.Equal(7, data.RootElement.GetProperty("identities").GetArrayLength());
    }
}
