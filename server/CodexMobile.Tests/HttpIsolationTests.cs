using System.Net;
using Xunit;

namespace CodexMobile.Tests;

public sealed class HttpIsolationTests
{
    [Fact(Timeout = 30000)]
    public async Task ParallelRealHttpFactoriesOwnDistinctLoopbackPortsAndPrivateAuthority()
    {
        var ct = TestContext.Current.CancellationToken; await using var first = new ServerFixture(); await using var second = new ServerFixture(); first.UseRealHttp(); second.UseRealHttp();
        var clients = await Task.WhenAll(Task.Run(first.Pc, ct), Task.Run(second.Pc, ct)); using var one = clients[0]; using var two = clients[1];
        Assert.NotNull(one.BaseAddress); Assert.NotNull(two.BaseAddress); Assert.True(one.BaseAddress.IsLoopback); Assert.True(two.BaseAddress.IsLoopback);
        Assert.True(one.BaseAddress.Port > 0); Assert.True(two.BaseAddress.Port > 0); Assert.NotEqual(17900, one.BaseAddress.Port); Assert.NotEqual(17900, two.BaseAddress.Port); Assert.NotEqual(one.BaseAddress.Port, two.BaseAddress.Port);
        using var ownFirst = await one.GetAsync("/internal/devices", ct); using var ownSecond = await two.GetAsync("/internal/devices", ct); Assert.Equal(HttpStatusCode.OK, ownFirst.StatusCode); Assert.Equal(HttpStatusCode.OK, ownSecond.StatusCode);
        using var crossHost = await one.GetAsync(new Uri(two.BaseAddress, "/internal/devices"), ct); Assert.Equal(HttpStatusCode.Unauthorized, crossHost.StatusCode);
    }
}
