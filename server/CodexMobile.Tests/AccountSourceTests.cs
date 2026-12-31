using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using CodexMobile.Contracts;
using CodexMobile.Core;
using CodexMobile.Infrastructure.Codex;
using CodexMobile.Infrastructure.Codex.Catalog;
using Xunit;

namespace CodexMobile.Tests;

internal sealed class AccountClock : TimeProvider
{
    public DateTimeOffset Now { get; set; } = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
    public override DateTimeOffset GetUtcNow() => Now;
    public override long TimestampFrequency => 1000;
    public override long GetTimestamp() => Now.ToUnixTimeMilliseconds();
}
internal sealed class FixtureAccountSource(AccountClock clock) : ILocalAccountSource
{
    public string CacheKey { get; } = Guid.NewGuid().ToString("N");
    public string Revision { get; set; } = "fixture-file";
    public NativeAuthSnapshot Value { get; set; } = AccountSourceTests.Credentials(clock, "current");
    public int Reads, Refreshes;
    public Func<bool, CancellationToken, Task<AccountSnapshot>>? Read { get; set; }
    public Task<string> RevisionAsync(CancellationToken cancellationToken) { cancellationToken.ThrowIfCancellationRequested(); return Task.FromResult(Revision); }
    public Task<AccountSnapshot> CredentialsAsync(bool refresh, CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref Reads); if (refresh) Interlocked.Increment(ref Refreshes);
        return Read?.Invoke(refresh, cancellationToken) ?? Task.FromResult(new AccountSnapshot(Value, Revision));
    }
}

public sealed class AccountSourceTests
{
    private const string LocalGatewayRoute = "https://gateway.example.invalid/v1";
    private static readonly string SharedCodexHome = Path.GetFullPath("codex-home-fixture");
    private static readonly HostIdentity SharedHost = new(1, "host-fixture", "pairing-fixture");

    internal static JsonElement Json(object value) => JsonSerializer.SerializeToElement(value, ApiJson.Wire);
    internal static NativeAuthSnapshot Credentials(AccountClock clock, string id, string suffix = "synthetic", double? expires = null)
    {
        var claims = Json(new Dictionary<string, object> { ["exp"] = expires ?? clock.Now.ToUnixTimeSeconds() + 3600, ["https://api.openai.com/auth"] = new { chatgpt_account_id = id } });
        var payload = Convert.ToBase64String(Encoding.UTF8.GetBytes(claims.GetRawText())).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        return new(Json(new { account = new { type = "chatgpt", email = "same@example.invalid", planType = "fixture" }, workspaceRouting = new { chatgptAccountId = id } }),
            Json(new { requirements = (object?)null }), Json(new { authMethod = "chatgpt", authToken = "fixture." + payload + "." + suffix }));
    }
    private static FixtureRpcFactory Serving(Func<string, JsonElement, object> response, string? codexHome = null) => new()
    {
        Create = () =>
        {
            var transport = new FixtureRpcTransport { HandshakeAutomatically = codexHome is null };
            transport.OnSend = request =>
            {
                var method = request.GetProperty("method").GetString()!;
                if (method == "initialize" && codexHome is not null)
                    transport.Reply(request, new { userAgent = "codex/0.172.0 fixture", codexHome });
                else if (method is not ("initialize" or "initialized"))
                    transport.Reply(request, response(method, request.GetProperty("params")));
            };
            return transport;
        }
    };

    private static object LocalGatewayProviders(string route, string defaultProvider) => new
    {
        defaultProviderId = defaultProvider,
        canChangeDefault = true,
        data = new[]
        {
            new { id = "codex-lb", name = "codex-lb", baseUrl = route, canEdit = true,
                settings = new { type = "customGateway", auth = new { mode = "environmentVariable", envKey = "CODEXLB_API_KEY" } } }
        }
    };

    [Fact]
    public async Task ManagedSharedSourceSwitchesToVerifiedLocalGatewayAndBackOnOneConnection()
    {
        var ct = TestContext.Current.CancellationToken;
        var clock = new AccountClock();
        var source = new FixtureAccountSource(clock);
        var nativeOAuth = Credentials(clock, "stale-at-connect");
        var accountless = false;
        var accountlessWire = Json(new { account = (object?)null, requiresOpenaiAuth = false });
        var chats = new[]
        {
            new { id = "recent-provider-chat", name = "Recent provider chat", source = "appServer", modelProvider = "codex-lb", updatedAt = 300 },
            new { id = "oauth-chat", name = "OAuth chat", source = "appServer", modelProvider = "openai", updatedAt = 200 },
            new { id = "older-provider-chat", name = "Older provider chat", source = "appServer", modelProvider = "codex-lb", updatedAt = 100 }
        };
        var factory = Serving((method, parameters) =>
        {
            switch (method)
            {
                case "account/read":
                    Assert.False(parameters.GetProperty("refreshToken").GetBoolean());
                    return accountless ? accountlessWire : nativeOAuth.Account;
                case "modelProvider/list":
                    Assert.Empty(parameters.EnumerateObject());
                    return LocalGatewayProviders(LocalGatewayRoute, accountless ? "codex-lb" : "openai");
                case "getAuthStatus":
                    Assert.False(accountless);
                    return nativeOAuth.Auth;
                case "account/login/start":
                    Assert.False(accountless);
                    Assert.Equal("chatgptAuthTokens", parameters.GetProperty("type").GetString());
                    Assert.Equal("current", parameters.GetProperty("chatgptAccountId").GetString());
                    nativeOAuth = source.Value;
                    return new { type = "chatgptAuthTokens" };
                case "thread/loaded/list":
                case "project/list":
                    return new { data = Array.Empty<object>() };
                case "thread/list":
                    var providers = parameters.GetProperty("modelProviders");
                    if (!parameters.TryGetProperty("useStateDbOnly", out _))
                    {
                        Assert.True(accountless);
                        Assert.True(parameters.GetProperty("currentAccountOnly").GetBoolean());
                        Assert.Equal("codex-lb", Assert.Single(providers.EnumerateArray()).GetString());
                        return new { data = chats.Where(row => row.modelProvider == "codex-lb").ToArray() };
                    }
                    Assert.False(parameters.GetProperty("currentAccountOnly").GetBoolean());
                    Assert.Empty(providers.EnumerateArray());
                    var rows = parameters.TryGetProperty("includedThreadIds", out var ids)
                        ? chats.Where(row => ids.EnumerateArray().Any(id => id.GetString() == row.id)).ToArray()
                        : chats;
                    return new { data = rows, nextCursor = (string?)null };
                case "thread/start":
                    Assert.True(accountless);
                    Assert.Equal("codex-lb", parameters.GetProperty("modelProvider").GetString());
                    return new { thread = new { modelProvider = "codex-lb" } };
                default:
                    throw new InvalidOperationException("Unexpected native RPC during shared source selection.");
            }
        }, SharedCodexHome);
        await using var refreshes = new NativeRefreshCache(clock);
        var rpc = new NativeRpc(factory, clock, localAccount: new(source, refreshes),
            localCodexLb: new(SharedCodexHome, () => SharedHost, followAccountMode: true));

        var observations = new SessionThreadObservations(rpc);
        var context = new NativeSourceContext(rpc, observations);
        await using var bridge = new NativeCodexSource(context, observations, clock,
            new NativeCatalog(context, observations, clock, new CatalogState(SharedCodexHome)));

        async Task AssertMixedCatalogAsync(string epoch)
        {
            var expected = new[] { "recent-provider-chat", "oauth-chat", "older-provider-chat" };
            var page = await bridge.ThreadsAsync(epoch, null, new(), ct);
            Assert.Equal(expected, page.Recent.Select(row => row.Id));
            var search = await bridge.SearchThreadsAsync(epoch, "phone", null, new(), "chat", ct);
            Assert.Equal(expected, search.Recent.Select(row => row.Id));
            var lookup = await bridge.LookupAsync(epoch, ["oauth-chat", "older-provider-chat", "missing"], ct);
            Assert.Equal(new[] { "oauth-chat", "older-provider-chat" }, lookup.Recent.Select(row => row.Id));
        }

        var oauthScope = context.Capture(await context.IdentityAsync(ct));
        var oauth = await rpc.ReadAccountAsync(ct);
        Assert.Equal("current", oauth.AccountId);
        Assert.False(oauth.VerifiedLocalCodexLb);
        Assert.Equal(oauth.Epoch, await rpc.IdentityAsync(ct));
        Assert.True(oauth.IsCurrent);
        await AssertMixedCatalogAsync(oauth.Epoch);
        Assert.Equal(1, source.Reads);
        var transport = Assert.Single(factory.Connections);
        Assert.Single(transport.Methods, method => method == "account/login/start");
        var beforeSwitch = transport.Methods.Count;

        accountless = true;
        var local = await rpc.ReadAccountAsync(ct);
        Assert.Null(local.AccountId);
        Assert.True(local.VerifiedLocalCodexLb);
        Assert.NotEqual(oauth.Epoch, local.Epoch);
        Assert.Equal(oauth.Generation, local.Generation);
        Assert.Equal(local.Epoch, await rpc.IdentityAsync(ct));
        Assert.True(local.IsCurrent);
        Assert.False(oauth.IsCurrent);
        await rpc.SynchronizeAccountAsync(ct);
        var providerScope = context.Capture(await context.IdentityAsync(ct));
        await AssertMixedCatalogAsync(local.Epoch);
        var providerList = await context.ReadAsync(providerScope, "thread/list", new { currentAccountOnly = true }, ct);
        Assert.Equal(new[] { "recent-provider-chat", "older-provider-chat" },
            providerList.GetProperty("data").EnumerateArray().Select(row => row.GetProperty("id").GetString()));
        Assert.False(((CodexMobile.Core.Queues.ILegacyQueueRecoveryPolicy)bridge).AllowUnscopedRecovery);
        Assert.Equal("source_changed", (await Assert.ThrowsAsync<ApiFault>(() =>
            context.CommandAsync(oauthScope, NativeCommand.CreateThread, new { }, () => { }, ct))).Code);
        await context.CommandAsync(providerScope, NativeCommand.CreateThread, new { }, () => { }, ct);
        Assert.Single(transport.Methods, method => method == "thread/start");
        var localMethods = transport.Methods.Skip(beforeSwitch);
        Assert.Contains("modelProvider/list", localMethods);
        Assert.DoesNotContain("getAuthStatus", localMethods);
        Assert.DoesNotContain("account/login/start", localMethods);
        Assert.Equal(1, source.Reads);
        Assert.Equal(0, source.Refreshes);

        accountless = false;
        nativeOAuth = Credentials(clock, "stale-after-switch");
        var returned = await rpc.ReadAccountAsync(ct);
        Assert.False(returned.VerifiedLocalCodexLb);
        Assert.Equal(oauth.AccountId, returned.AccountId);
        Assert.Equal(oauth.Epoch, returned.Epoch);
        Assert.Equal(oauth.Generation, returned.Generation);
        Assert.Equal(returned.Epoch, await rpc.IdentityAsync(ct));
        Assert.True(returned.IsCurrent);
        Assert.False(local.IsCurrent);
        Assert.Equal("source_changed", Assert.Throws<ApiFault>(() => context.Check(providerScope)).Code);
        Assert.Equal(returned.Epoch, await context.IdentityAsync(ct));
        Assert.Equal("source_changed", Assert.Throws<ApiFault>(() => context.Check(oauthScope)).Code);
        await AssertMixedCatalogAsync(returned.Epoch);
        Assert.False(oauth.IsCurrent);
        Assert.Equal(2, source.Reads);
        Assert.Equal(2, transport.Methods.Count(method => method == "account/login/start"));
        Assert.Same(transport, Assert.Single(factory.Connections));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CatalogKeepsDedicatedProviderAndUnidentifiedAccountRestricted(bool dedicatedProvider)
    {
        var ct = TestContext.Current.CancellationToken;
        var clock = new AccountClock();
        var account = dedicatedProvider
            ? Json(new { account = (object?)null, requiresOpenaiAuth = false })
            : Json(new { account = new { type = "chatgpt", email = "unknown@example.invalid" } });
        var factory = Serving((method, parameters) =>
        {
            switch (method)
            {
                case "account/read": return account;
                case "modelProvider/list" when dedicatedProvider: return LocalGatewayProviders(LocalGatewayRoute, "codex-lb");
                case "thread/loaded/list":
                case "project/list": return new { data = Array.Empty<object>() };
                case "thread/list":
                    Assert.True(parameters.GetProperty("currentAccountOnly").GetBoolean());
                    Assert.Equal(dedicatedProvider, parameters.TryGetProperty("modelProviders", out var providers));
                    if (dedicatedProvider) Assert.Equal("codex-lb", Assert.Single(providers.EnumerateArray()).GetString());
                    return new { data = new[] { new { id = "visible-chat", source = "appServer", updatedAt = 100 } } };
                default:
                    throw new InvalidOperationException("Unexpected native RPC during restricted catalog selection.");
            }
        }, SharedCodexHome);
        var rpc = new NativeRpc(factory, clock,
            localCodexLb: new(SharedCodexHome, () => SharedHost, followAccountMode: !dedicatedProvider));
        var observations = new SessionThreadObservations(rpc);
        var context = new NativeSourceContext(rpc, observations);
        await using var bridge = new NativeCodexSource(context, observations, clock,
            new NativeCatalog(context, observations, clock, new CatalogState(SharedCodexHome)));

        var epoch = await bridge.IdentityAsync(ct);
        var scope = context.Capture(epoch);
        Assert.Null(scope.AccountId);
        Assert.Equal(dedicatedProvider, scope.VerifiedLocalCodexLb);
        var page = await bridge.ThreadsAsync(epoch, null, new(), ct);
        Assert.Equal("visible-chat", Assert.Single(page.Recent).Id);
    }

    [Theory]
    [InlineData("openai", LocalGatewayRoute)]
    [InlineData("codex-lb", "https://user:secret@gateway.example.invalid/v1")]
    public async Task ManagedSharedSourceRejectsUnverifiedAccountlessRouteWithoutOAuthFallback(string provider, string route)
    {
        var ct = TestContext.Current.CancellationToken;
        var clock = new AccountClock();
        var source = new FixtureAccountSource(clock);
        var account = Json(new { account = (object?)null, requiresOpenaiAuth = false });
        var factory = Serving((method, _) => method switch
        {
            "account/read" => account,
            "modelProvider/list" => LocalGatewayProviders(route, provider),
            _ => throw new InvalidOperationException("Unexpected native RPC for an unverified accountless route.")
        }, SharedCodexHome);
        await using var refreshes = new NativeRefreshCache(clock);
        await using var rpc = new NativeRpc(factory, clock, localAccount: new(source, refreshes),
            localCodexLb: new(SharedCodexHome, () => SharedHost, followAccountMode: true));

        var failure = await Assert.ThrowsAsync<ApiFault>(() => rpc.ReadAccountAsync(ct));
        Assert.Equal("codex_lb_provider_unverified", failure.Code);
        Assert.DoesNotContain("secret", failure.Message);
        Assert.Equal(0, source.Reads);
        Assert.Equal(0, source.Refreshes);
        var transport = Assert.Single(factory.Connections);
        Assert.Contains("modelProvider/list", transport.Methods);
        Assert.DoesNotContain("getAuthStatus", transport.Methods);
        Assert.DoesNotContain("account/login/start", transport.Methods);
    }

    [Fact]
    public async Task LocalProxyCoalescesAccountHandoffAndRefreshesBeforeExpiryWithoutSessionReplay()
    {
        var ct = TestContext.Current.CancellationToken; var clock = new AccountClock(); var source = new FixtureAccountSource(clock);
        var current = Credentials(clock, "old"); var logins = 0;
        var factory = Serving((method, parameters) =>
        {
            if (method == "getAuthStatus") return current.Auth;
            if (method == "account/read") return current.Account;
            Assert.Equal("account/login/start", method); Assert.Equal("chatgptAuthTokens", parameters.GetProperty("type").GetString());
            Assert.Equal(source.Value.Auth.GetProperty("authToken").GetString(), parameters.GetProperty("accessToken").GetString());
            current = source.Value; Interlocked.Increment(ref logins); return new { type = "chatgptAuthTokens" };
        });
        await using var cache = new NativeRefreshCache(clock); await using var rpc = new NativeRpc(factory, clock, localAccount: new(source, cache));
        await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => rpc.SynchronizeAccountAsync(ct)));
        Assert.Equal(1, logins); Assert.Equal(1, source.Reads); Assert.Equal("ready", rpc.Phase);
        await rpc.SynchronizeAccountAsync(ct); Assert.Equal(1, logins);
        clock.Now += TimeSpan.FromSeconds(3541); source.Value = Credentials(clock, "current", "expiry-rotation");
        await rpc.SynchronizeAccountAsync(ct); Assert.Equal(1, source.Refreshes); Assert.Equal(2, logins);
        source.Revision = "new-login"; source.Value = Credentials(clock, "current", "same-account-login");
        await rpc.SynchronizeAccountAsync(ct); Assert.Equal(3, logins); Assert.Single(factory.Connections);
        Assert.All(factory.Connections.Single().Methods, method => Assert.Contains(method, new[] { "initialize", "initialized", "getAuthStatus", "account/read", "account/login/start" }));
    }

    [Fact]
    public async Task AccountHandoffRejectsChangedFilesAndMismatchedNativeConfirmation()
    {
        var ct = TestContext.Current.CancellationToken; var clock = new AccountClock(); var source = new FixtureAccountSource(clock);
        source.Read = (_, _) => { source.Revision = "changed"; return Task.FromResult(new AccountSnapshot(source.Value, "fixture-file")); };
        var factory = Serving((method, _) => method == "getAuthStatus" ? Credentials(clock, "old").Auth : Credentials(clock, "old").Account);
        await using var cache = new NativeRefreshCache(clock); await using var rpc = new NativeRpc(factory, clock, localAccount: new(source, cache));
        Assert.Equal("source_changed", (await Assert.ThrowsAsync<ApiFault>(() => rpc.SynchronizeAccountAsync(ct))).Code);
        Assert.DoesNotContain("account/login/start", factory.Connections.Single().Methods);
        source.Read = null;
        Assert.Equal("codex_auth_unavailable", (await Assert.ThrowsAsync<ApiFault>(() => rpc.SynchronizeAccountAsync(ct))).Code);
        Assert.Single(factory.Connections.Single().Methods, method => method == "account/login/start");
    }

    [Fact]
    public async Task LostAccountLoginAcknowledgementCannotContinueOnANewGenerationOrAutoReplay()
    {
        var ct = TestContext.Current.CancellationToken; var clock = new AccountClock(); var source = new FixtureAccountSource(clock);
        var factory = new FixtureRpcFactory(); await using var cache = new NativeRefreshCache(clock);
        await using var rpc = new NativeRpc(factory, clock, localAccount: new(source, cache));
        var sync = rpc.SynchronizeAccountAsync(ct); await rpc.StartAsync(ct); var old = factory.Connections.Single();
        var status = await old.Next("getAuthStatus", ct); old.Reply(status, Credentials(clock, "old").Auth);
        await old.Next("account/login/start", ct); old.Disconnect();
        Assert.Equal("command_outcome_unknown", (await Assert.ThrowsAsync<ApiFault>(() => sync)).Code);
        clock.Now += TimeSpan.FromSeconds(31); await rpc.StartAsync(ct);
        Assert.Equal(2, factory.Connections.Count);
        var next = factory.Connections.Last(); Assert.DoesNotContain("account/login/start", next.Methods);
        var retry = rpc.SynchronizeAccountAsync(ct); var confirmed = await next.Next("getAuthStatus", ct); next.Reply(confirmed, source.Value.Auth); await retry;
        Assert.Equal(1, factory.Connections.Sum(connection => connection.Methods.Count(method => method == "account/login/start")));
    }

    [Fact]
    public async Task OneNativeRefreshBroadcastSharesCredentialsAcrossLocalClientsAndDoesNotBlockResponses()
    {
        var ct = TestContext.Current.CancellationToken; var clock = new AccountClock(); var source = new FixtureAccountSource(clock);
        var release = new TaskCompletionSource<AccountSnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        source.Read = (_, _) => { started.TrySetResult(); return release.Task; };
        await using var cache = new NativeRefreshCache(clock); var authority = new LocalAccountAuthority(source, cache);
        var firstFactory = new FixtureRpcFactory(); var secondFactory = new FixtureRpcFactory();
        await using var first = new NativeRpc(firstFactory, clock, localAccount: authority); await using var second = new NativeRpc(secondFactory, clock, localAccount: authority);
        await first.StartAsync(ct); await second.StartAsync(ct);
        var left = firstFactory.Connections.Single(); var right = secondFactory.Connections.Single();
        const string broadcast = "{\"id\":\"fixture-refresh\",\"method\":\"account/chatgptAuthTokens/refresh\",\"params\":{\"previousAccountId\":\"current\"}}";
        left.Feed(broadcast); right.Feed(broadcast); await started.Task.WaitAsync(ct);
        var read = first.ReadAsync("thread/list", new { }, ct); var request = await left.Next("thread/list", ct); left.Reply(request, new { data = Array.Empty<object>() }); await read;
        Assert.False(left.Replies.Reader.TryRead(out _));
        release.SetResult(new(source.Value, source.Revision));
        var a = await left.Replies.Reader.ReadAsync(ct); var b = await right.Replies.Reader.ReadAsync(ct);
        Assert.Equal(a.GetProperty("result").GetRawText(), b.GetProperty("result").GetRawText()); Assert.Equal(1, source.Refreshes);
        Assert.Equal("fixture-refresh", a.GetProperty("id").GetString());
        Assert.Equal(source.Value.Auth.GetProperty("authToken").GetString(), a.GetProperty("result").GetProperty("accessToken").GetString());
    }

    [Fact]
    public async Task NativeRefreshRejectsFormerAccountsAndRemoteAuthorityNeverImportsPcTokens()
    {
        var ct = TestContext.Current.CancellationToken; var clock = new AccountClock(); var source = new FixtureAccountSource(clock);
        await using var cache = new NativeRefreshCache(clock); var factory = new FixtureRpcFactory();
        await using var local = new NativeRpc(factory, clock, localAccount: new(source, cache)); await local.StartAsync(ct);
        var transport = factory.Connections.Single();
        transport.Feed("{\"id\":51,\"method\":\"account/chatgptAuthTokens/refresh\",\"params\":{\"previousAccountId\":\"former\"}}");
        var denied = await transport.Replies.Reader.ReadAsync(ct); Assert.True(denied.TryGetProperty("error", out _)); Assert.DoesNotContain(source.Value.Auth.GetProperty("authToken").GetString()!, denied.GetRawText());
        var remoteFactory = new FixtureRpcFactory(); await using var remote = new NativeRpc(remoteFactory, clock); await remote.SynchronizeAccountAsync(ct); Assert.Empty(remoteFactory.Connections);
        await remote.StartAsync(ct); var remoteTransport = remoteFactory.Connections.Single();
        remoteTransport.Feed("{\"id\":52,\"method\":\"account/chatgptAuthTokens/refresh\",\"params\":{}}");
        Assert.True((await remoteTransport.Replies.Reader.ReadAsync(ct)).TryGetProperty("error", out _)); Assert.Equal(1, source.Refreshes);
        Assert.Equal("rpc_forbidden", (await Assert.ThrowsAsync<ApiFault>(() => local.ReadAsync("getAuthStatus", new { }, ct))).Code);
        Assert.Equal("rpc_forbidden", (await Assert.ThrowsAsync<ApiFault>(() => local.ReadAsync("account/login/start", new { }, ct))).Code);
    }

    [Fact]
    public async Task RetiredRefreshCannotWriteCredentialsIntoItsReplacementConnection()
    {
        var ct = TestContext.Current.CancellationToken; var clock = new AccountClock(); var source = new FixtureAccountSource(clock);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource<AccountSnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
        source.Read = (_, _) => { started.SetResult(); return release.Task; };
        await using var cache = new NativeRefreshCache(clock); var factory = new FixtureRpcFactory();
        await using var rpc = new NativeRpc(factory, clock, localAccount: new(source, cache)); await rpc.StartAsync(ct); var old = factory.Connections.Single();
        old.Feed("{\"id\":61,\"method\":\"account/chatgptAuthTokens/refresh\",\"params\":{}}"); await started.Task.WaitAsync(ct);
        var pending = rpc.ReadAsync("thread/list", new { }, ct); await old.Next("thread/list", ct); old.Disconnect();
        // The admitted read observes the retired generation before backoff moves.
        Assert.Equal("codex_disconnected", (await Assert.ThrowsAsync<ApiFault>(() => pending)).Code);
        clock.Now += TimeSpan.FromSeconds(31); await rpc.StartAsync(ct); var next = factory.Connections.Last();
        release.SetResult(new(source.Value, source.Revision));
        var read = rpc.ReadAsync("thread/list", new { }, ct); var request = await next.Next("thread/list", ct); next.Reply(request, new { }); await read;
        Assert.False(old.Replies.Reader.TryRead(out _)); Assert.False(next.Replies.Reader.TryRead(out _));
    }

    [Fact]
    public async Task RefreshCacheIsBoundedExpiresCompletedResultsAndRetainsInFlightCoalescing()
    {
        var ct = TestContext.Current.CancellationToken; var clock = new AccountClock(); var source = new FixtureAccountSource(clock);
        await using var cache = new NativeRefreshCache(clock);
        for (var id = 0; id < 128; id++) await cache.GetAsync(source, Json(id), "current", ct);
        Assert.Equal(128, source.Refreshes);
        await cache.GetAsync(source, Json(0), "current", ct); Assert.Equal(128, source.Refreshes);
        Assert.Equal("codex_auth_unavailable", (await Assert.ThrowsAsync<ApiFault>(() => cache.GetAsync(source, Json(129), "current", ct))).Code);
        clock.Now += TimeSpan.FromSeconds(11); await cache.GetAsync(source, Json(129), "current", ct); Assert.Equal(129, source.Refreshes);
        var release = new TaskCompletionSource<AccountSnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        source.Read = (_, _) => { entered.TrySetResult(); return release.Task; };
        var first = cache.GetAsync(source, Json(130), "current", ct); await entered.Task.WaitAsync(ct);
        clock.Now += TimeSpan.FromSeconds(11); var second = cache.GetAsync(source, Json(130), "current", ct);
        release.SetResult(new(source.Value, source.Revision)); await Task.WhenAll(first, second); Assert.Equal(130, source.Refreshes);
    }

    [Fact]
    public async Task ManagedReaderCanReadAuthButCannotLoadOrCommandAnySession()
    {
        var ct = TestContext.Current.CancellationToken; var clock = new AccountClock(); var value = Credentials(clock, "current");
        var factory = Serving((method, _) => method switch { "account/read" => value.Account, "getAuthStatus" => value.Auth, "configRequirements/read" => value.Requirements, _ => throw new InvalidOperationException() });
        await using var rpc = new NativeRpc(factory, clock, NativeRpcMode.ManagedAccountReader); await using var reader = new ManagedAuthReader(rpc);
        var snapshot = await reader.ReadAsync(true, ct); Assert.Equal(value.Auth.GetRawText(), snapshot.Auth.GetRawText());
        Assert.Equal("rpc_forbidden", (await Assert.ThrowsAsync<ApiFault>(() => rpc.ReadAsync("thread/read", new { threadId = "never" }, ct))).Code);
        Assert.Equal("rpc_forbidden", (await Assert.ThrowsAsync<ApiFault>(() => rpc.CommandAsync(NativeCommand.StartTurn, new { }, ct))).Code);
        Assert.Equal(2, factory.Connections.Single().Methods.Count(method => method == "account/read"));
    }

    private sealed class Reader(Func<bool, CancellationToken, Task<NativeAuthSnapshot>> read, Action closed) : IManagedAuthReader
    {
        public Task<NativeAuthSnapshot> ReadAsync(bool refresh, CancellationToken cancellationToken) => read(refresh, cancellationToken);
        public ValueTask DisposeAsync() { closed(); return ValueTask.CompletedTask; }
    }

    [Fact]
    public async Task ManagedFileRevisionReloadsOnlyOwnedReaderAndRetriesOneSignInRace()
    {
        var ct = TestContext.Current.CancellationToken; var clock = new AccountClock(); using var directory = new TestDirectory(); Directory.CreateDirectory(directory.Root);
        var file = Path.Combine(directory.Root, "auth.json"); var created = 0; var closed = 0; var refreshes = 0;
        await File.WriteAllTextAsync(file, "fixture-first", ct);
        await using var source = new LocalAccountSource(file, Path.Combine(directory.Root, "codex.exe"), () =>
        {
            var id = ++created;
            return new Reader((refresh, _) => { if (refresh) refreshes++; return Task.FromResult(Credentials(clock, id.ToString())); }, () => closed++);
        });
        Assert.Equal("1", (await source.CredentialsAsync(false, ct)).Value.Account.GetProperty("workspaceRouting").GetProperty("chatgptAccountId").GetString());
        await Task.WhenAll(source.CredentialsAsync(false, ct), source.CredentialsAsync(false, ct)); Assert.Equal(1, created);
        await File.WriteAllTextAsync(file, "fixture-second", ct); await source.CredentialsAsync(true, ct); Assert.Equal(2, created); Assert.Equal(1, closed); Assert.Equal(1, refreshes);
        await File.WriteAllBytesAsync(file, new byte[256 * 1024 + 1], ct);
        Assert.Equal("codex_auth_unavailable", (await Assert.ThrowsAsync<ApiFault>(() => source.RevisionAsync(ct))).Code);
        File.Delete(file); Assert.Equal("missing", await source.RevisionAsync(ct));

        var changes = 0;
        await File.WriteAllTextAsync(file, "before-race", ct);
        await using var racing = new LocalAccountSource(file, Path.Combine(directory.Root, "codex.exe"), () => new Reader(async (_, token) =>
        { await File.WriteAllTextAsync(file, "changed-" + Interlocked.Increment(ref changes), token); return Credentials(clock, "current"); }, () => { }));
        Assert.Equal("source_changed", (await Assert.ThrowsAsync<ApiFault>(() => racing.CredentialsAsync(true, ct))).Code); Assert.Equal(2, changes);
    }

    [Fact]
    public async Task CanceledAccountWaitDoesNotCancelAnotherAdmittedSynchronization()
    {
        var ct = TestContext.Current.CancellationToken; var clock = new AccountClock(); var source = new FixtureAccountSource(clock);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); var release = new TaskCompletionSource<AccountSnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
        source.Read = (_, _) => { entered.TrySetResult(); return release.Task; };
        var factory = Serving((method, _) => method == "getAuthStatus" ? source.Value.Auth : source.Value.Account);
        await using var cache = new NativeRefreshCache(clock); await using var rpc = new NativeRpc(factory, clock, localAccount: new(source, cache));
        using var canceled = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var first = rpc.SynchronizeAccountAsync(canceled.Token); await entered.Task.WaitAsync(ct); var second = rpc.SynchronizeAccountAsync(ct);
        canceled.Cancel(); await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first); release.SetResult(new(source.Value, source.Revision));
        await second; Assert.Equal(1, source.Reads); Assert.Equal("ready", rpc.Phase);
    }

    [Fact]
    public async Task DisconnectDuringManagedAccountReadReturnsRetryableSourceFailure()
    {
        var ct = TestContext.Current.CancellationToken; var clock = new AccountClock(); var source = new FixtureAccountSource(clock);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        source.Read = async (_, token) =>
        {
            entered.SetResult(); await Task.Delay(Timeout.InfiniteTimeSpan, token); return new(source.Value, source.Revision);
        };
        await using var cache = new NativeRefreshCache(clock); var factory = new FixtureRpcFactory();
        await using var rpc = new NativeRpc(factory, clock, localAccount: new(source, cache));
        var sync = rpc.SynchronizeAccountAsync(ct); await entered.Task.WaitAsync(ct);
        factory.Connections.Single().Disconnect();
        var failure = await Assert.ThrowsAsync<ApiFault>(() => sync); Assert.Equal("codex_disconnected", failure.Code); Assert.True(failure.Retryable);
        Assert.DoesNotContain("account/login/start", factory.Connections.Single().Methods);
    }

    [Fact]
    public async Task AbandonedAccountSynchronizationCannotSwallowTheNextSignInChange()
    {
        var ct = TestContext.Current.CancellationToken; var clock = new AccountClock(); var source = new FixtureAccountSource(clock);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); var release = new TaskCompletionSource<AccountSnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
        source.Read = (_, _) => { entered.TrySetResult(); return release.Task; };
        var current = source.Value; var logins = 0;
        var factory = Serving((method, _) =>
        {
            if (method == "getAuthStatus") return current.Auth;
            if (method == "account/read") return current.Account;
            Assert.Equal("account/login/start", method); current = source.Value; logins++; return new { };
        });
        await using var cache = new NativeRefreshCache(clock); await using var rpc = new NativeRpc(factory, clock, localAccount: new(source, cache));
        using var canceled = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var abandoned = rpc.SynchronizeAccountAsync(canceled.Token); await entered.Task.WaitAsync(ct); canceled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => abandoned); release.SetResult(new(source.Value, source.Revision));
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct); deadline.CancelAfter(TimeSpan.FromSeconds(5));
        while (rpc.Phase != "ready") { deadline.Token.ThrowIfCancellationRequested(); await Task.Yield(); }
        source.Read = null; source.Revision = "next-sign-in"; source.Value = Credentials(clock, "next-account");
        await rpc.IdentityAsync(ct); Assert.Equal(1, logins); Assert.Equal(2, source.Reads);
        Assert.Equal("next-account", current.Account.GetProperty("workspaceRouting").GetProperty("chatgptAccountId").GetString());
    }

    [Fact]
    public void NativeCredentialsValidateAccountExpiryAndRemainRedactedInAccidentalFormatting()
    {
        var clock = new AccountClock(); var valid = Credentials(clock, "current"); var login = NativeLogin.Validate(valid, clock);
        Assert.Equal("current", login.ChatgptAccountId); Assert.Equal("{}", JsonSerializer.Serialize(login)); Assert.Equal("{}", JsonSerializer.Serialize(valid));
        Assert.Equal(nameof(NativeLogin), login.ToString()); Assert.Equal(nameof(NativeAuthSnapshot), valid.ToString());
        var expired = Credentials(clock, "current", expires: clock.Now.ToUnixTimeSeconds());
        Assert.Equal("codex_auth_unavailable", Assert.Throws<ApiFault>(() => NativeLogin.Validate(expired, clock)).Code);
        var mismatch = new NativeAuthSnapshot(Credentials(clock, "other").Account, valid.Requirements, valid.Auth);
        Assert.Equal("codex_auth_unavailable", Assert.Throws<ApiFault>(() => NativeLogin.Validate(mismatch, clock)).Code);
        var malformed = new NativeAuthSnapshot(valid.Account, valid.Requirements, Json(new { authMethod = "chatgpt", authToken = "fixture.invalid.payload" }));
        var failure = Assert.Throws<ApiFault>(() => NativeLogin.Validate(malformed, clock)); Assert.DoesNotContain("fixture.invalid", failure.Message);
        var absent = new NativeAuthSnapshot(Json(new { account = (object?)null }), valid.Requirements, valid.Auth);
        Assert.Equal("codex_account_missing", Assert.Throws<ApiFault>(() => NativeLogin.Validate(absent, clock)).Code);
    }

    [Fact]
    public async Task SourceIdentityDistinguishesWorkspacesWithTheSameEmail()
    {
        var ct = TestContext.Current.CancellationToken; var clock = new AccountClock(); var value = Credentials(clock, "first");
        var factory = Serving((method, _) => { Assert.Equal("account/read", method); return value.Account; });
        await using var rpc = new NativeRpc(factory, clock); var first = await rpc.IdentityAsync(ct); value = Credentials(clock, "second");
        var second = await rpc.IdentityAsync(ct); Assert.NotEqual(first, second);
        // Independent native/Node fixture expectations are checked below too.
        Assert.Equal(24, first.Length); Assert.DoesNotContain("same@", first);
    }
}
