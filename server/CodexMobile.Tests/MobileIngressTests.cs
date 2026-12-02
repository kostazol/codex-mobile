using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using CodexMobile.Contracts;
using CodexMobile.Server.Hosting;
using CodexMobile.Server.Http;
using Microsoft.AspNetCore.Http;
using Xunit;

namespace CodexMobile.Tests;

public sealed class MobileIngressTests
{
    private static MobileListenerOptions Options => new() { Address = "192.0.2.11", AllowedPeers = ["192.0.2.1"] };

    [Theory]
    [InlineData("0.0.0.0")]
    [InlineData("::")]
    [InlineData("127.0.0.1")]
    [InlineData("::1")]
    [InlineData("::ffff:127.0.0.1")]
    [InlineData("255.255.255.255")]
    [InlineData("224.0.0.1")]
    [InlineData("ff02::1")]
    [InlineData("router.example")]
    [InlineData("192.0.2.11/24")]
    [InlineData(" 192.0.2.11")]
    [InlineData("fe80::1%4")]
    public void MobileBindingRejectsWildcardLoopbackMulticastAndNonLiteralAddresses(string address) =>
        Assert.Throws<InvalidDataException>(() => (Options with { Address = address }).Validate());

    [Fact]
    public void PeerAdmissionIsExplicitBoundedAndNormalizesMappedAddresses()
    {
        Options.Validate();
        Assert.Equal("http://192.0.2.11:8787", Options.Url(8787));
        Assert.Equal("http://192.0.2.11:8787", (Options with { Address = "::ffff:192.0.2.11" }).Url(8787));
        Assert.Throws<InvalidDataException>(() => (Options with { AllowedPeers = [] }).Validate());
        Assert.Throws<InvalidDataException>(() => (Options with { AllowedPeers = ["0.0.0.0"] }).Validate());
        Assert.Throws<InvalidDataException>(() => (Options with { AllowedPeers = ["192.0.2.1", "::ffff:192.0.2.1"] }).Validate());
        Assert.Throws<InvalidDataException>(() => (Options with { AllowedPeers = Enumerable.Range(1, 17).Select(i => "192.0.2." + i).ToArray() }).Validate());
        var ipv6 = new MobileListenerOptions { Address = "fd12::11", AllowedPeers = ["fd12::1"] };
        ipv6.Validate(); Assert.Equal("http://[fd12::11]:8787", ipv6.Url(8787));
    }

    [Fact]
    public void BridgeConfigurationKeepsExplicitIngressAndLoopbackControlAcrossReload()
    {
        using var directory = new TestDirectory();
        Directory.CreateDirectory(directory.Root);
        var settings = new CodexMobile.Host.HostSettings
        {
            StateDirectory = Path.Combine(directory.Root, "state"), RuntimeDirectory = Path.Combine(directory.Root, "runtime"),
            CodexExecutable = Path.Combine(directory.Root, "synthetic-codex.exe"), CodexHome = Path.Combine(directory.Root, "home"),
            ProtectedStateDirectory = Path.Combine(directory.Root, "protected"), ProtectedStateDirectories = [Path.Combine(directory.Root, "other")],
            MobileListener = Options
        };
        var file = Path.Combine(directory.Root, "bridge.json"); File.WriteAllText(file, System.Text.Json.JsonSerializer.Serialize(settings));
        var restored = CodexMobile.Host.HostSettings.Load(file);
        Assert.Equal(Options.Address, restored.MobileListener!.Address); Assert.Equal(Options.AllowedPeers, restored.MobileListener.AllowedPeers);
        Assert.Equal("http://127.0.0.1:8792", restored.Address);
        Assert.Throws<InvalidDataException>(() => (restored with { MobileListener = Options with { Address = "0.0.0.0" } }).Validate());
    }

    private static DefaultHttpContext Context(string route, string? local = "192.0.2.11", string? remote = "192.0.2.1")
    {
        var context = new DefaultHttpContext(); context.Request.Path = route;
        context.Connection.LocalIpAddress = local is null ? null : IPAddress.Parse(local);
        context.Connection.RemoteIpAddress = remote is null ? null : IPAddress.Parse(remote);
        context.Request.Headers["X-PC-Admin"] = "synthetic-pc-authority";
        context.Request.Headers.Cookie = "synthetic-web-session=ignored";
        context.Request.Headers["X-Forwarded-For"] = "127.0.0.1";
        context.Request.Headers["X-Forwarded-Host"] = "localhost";
        return context;
    }

    [Theory]
    [InlineData("/healthz")]
    [InlineData("/v1/session")]
    [InlineData("/v1/auth/pair")]
    [InlineData("/v1/threads/example/queue")]
    public async Task TrustedMobileSocketAdmitsOnlyMobilePathsAndStripsPcAuthority(string route)
    {
        var called = false; var context = Context(route, "::ffff:192.0.2.11", "::ffff:192.0.2.1");
        var boundary = new MobileIngressBoundary(_ => { called = true; return Task.CompletedTask; }, new ServerSettings { MobileListener = Options });
        await boundary.InvokeAsync(context);
        Assert.True(called); Assert.False(context.Request.Headers.ContainsKey("X-PC-Admin")); Assert.False(context.Request.Headers.ContainsKey("Cookie"));
    }

    [Theory]
    [InlineData("/")]
    [InlineData("/internal/pair")]
    [InlineData("/INTERNAL/shutdown")]
    [InlineData("/internal/storage")]
    [InlineData("/__backend/ipc")]
    [InlineData("/v10/session")]
    [InlineData("/healthz/extra")]
    public async Task PcAndUnrelatedPathsAreNotExposedEvenWithForgedAuthority(string route)
    {
        var called = false; var context = Context(route);
        await new MobileIngressBoundary(_ => { called = true; return Task.CompletedTask; }, new ServerSettings { MobileListener = Options }).InvokeAsync(context);
        Assert.False(called); Assert.Equal(404, context.Response.StatusCode);
    }

    [Theory]
    [InlineData(null, "192.0.2.1")]
    [InlineData("192.0.2.11", null)]
    [InlineData("192.0.2.12", "192.0.2.1")]
    [InlineData("192.0.2.11", "192.0.2.99")]
    [InlineData("192.0.2.11", "127.0.0.1")]
    public async Task MissingOrUntrustedSocketAddressesFailClosed(string? local, string? remote)
    {
        var context = Context("/v1/session", local, remote);
        await new MobileIngressBoundary(_ => throw new InvalidOperationException("Unexpected dispatch"), new ServerSettings { MobileListener = Options }).InvokeAsync(context);
        Assert.Equal(404, context.Response.StatusCode);
    }

    [Fact]
    public async Task DefaultHostingRemainsLoopbackOnlyAndRetainsPrivatePcHeader()
    {
        var called = false; var boundary = new MobileIngressBoundary(_ => { called = true; return Task.CompletedTask; }, new ServerSettings());
        var pc = Context("/internal/pair", "127.0.0.1", "127.0.0.1"); await boundary.InvokeAsync(pc);
        Assert.True(called); Assert.True(pc.Request.Headers.ContainsKey("X-PC-Admin"));
        called = false; var lan = Context("/healthz"); await boundary.InvokeAsync(lan);
        Assert.False(called); Assert.Equal(404, lan.Response.StatusCode);
    }

    [Fact]
    public async Task RealPipelineSupportsPublicPairRefreshAndRevocationWithoutExposingPcEndpoints()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = new ServerFixture { MobileListener = Options };
        using var pc = server.Pc();
        using var issued = await pc.PostAsync("/internal/pair", null, ct); issued.EnsureSuccessStatusCode();
        var enrollment = (await issued.Content.ReadFromJsonAsync<Enrollment>(ct))!;
        using var phone = server.CreateClient(); phone.DefaultRequestHeaders.Add("x-fixture-lan", "true"); phone.DefaultRequestHeaders.Add("x-fixture-remote", "true");
        using var anonymous = await phone.GetAsync("/v1/session", ct); Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        using var paired = await phone.PostAsJsonAsync("/v1/auth/pair", new PairRequest(enrollment.Secret, "Synthetic ingress phone", Guid.NewGuid().ToString()), ct);
        paired.EnsureSuccessStatusCode(); var session = (await paired.Content.ReadFromJsonAsync<DeviceSession>(ct))!;
        phone.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", session.AccessToken);
        using var identity = await phone.GetAsync("/v1/session", ct); identity.EnsureSuccessStatusCode();
        Assert.Equal(session.ServerId, (await identity.Content.ReadFromJsonAsync<Identity>(ct))!.ServerId);
        Assert.Equal("no-store", identity.Headers.CacheControl!.ToString());
        phone.DefaultRequestHeaders.Add("X-PC-Admin", pc.DefaultRequestHeaders.GetValues("X-PC-Admin"));
        using var privateRead = await phone.GetAsync("/internal/devices", ct); Assert.Equal(HttpStatusCode.NotFound, privateRead.StatusCode);
        using var privateWrite = await phone.PostAsync("/internal/shutdown", null, ct); Assert.Equal(HttpStatusCode.NotFound, privateWrite.StatusCode);
        using var refresh = await phone.PostAsJsonAsync("/v1/auth/refresh", new RefreshRequest(session.RefreshToken, Guid.NewGuid().ToString()), ct); refresh.EnsureSuccessStatusCode();
        var refreshed = (await refresh.Content.ReadFromJsonAsync<DeviceSession>(ct))!; Assert.Equal(session.RefreshToken, refreshed.RefreshToken);
        phone.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", refreshed.AccessToken);
        using var revoked = await pc.PostAsJsonAsync("/internal/revoke", new RevokeRequest(session.DeviceId), ct); revoked.EnsureSuccessStatusCode();
        using var rejected = await phone.GetAsync("/v1/session", ct); Assert.Equal(HttpStatusCode.Unauthorized, rejected.StatusCode);
    }
}
