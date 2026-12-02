using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using CodexMobile.Contracts;
using CodexMobile.Core;
using CodexMobile.Core.Authorization;
using CodexMobile.Core.Commands;
using CodexMobile.Core.Codex;
using CodexMobile.Core.Dictation;
using CodexMobile.Core.Persistence;
using CodexMobile.Infrastructure.Codex;
using CodexMobile.Infrastructure.Persistence;
using CodexMobile.Server.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace CodexMobile.Tests;

public sealed class DictationTests
{
    private sealed class TimeoutClock : TimeProvider
    {
        internal readonly TaskCompletionSource<Timer> Created = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal sealed class Timer(TimerCallback callback, object? state) : ITimer
        {
            private bool disposed;
            public bool Change(TimeSpan dueTime, TimeSpan period) => !disposed;
            internal void Fire() { if (!disposed) callback(state); }
            public void Dispose() => disposed = true;
            public ValueTask DisposeAsync() { Dispose(); return ValueTask.CompletedTask; }
        }
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        { Assert.Equal(TimeSpan.FromSeconds(45), dueTime); var timer = new Timer(callback, state); Created.TrySetResult(timer); return timer; }
    }
    private sealed class HeldSource : ICodexSource, IDictationSource
    {
        internal string Epoch = "dictation-source";
        internal readonly TaskCompletionSource Entered = Signal(), Release = Signal(), Stopped = Signal();
        internal int Calls;
        public Capabilities Capabilities => new() { Dictation = true };
        public SourceHealth Health => new("ready", null);
        public Task<string> IdentityAsync(CancellationToken ct) => Task.FromResult(Epoch);
        public async Task<string> TranscribeAsync(byte[] bytes, string? language, string epoch, Func<CancellationToken, Task> verify, CancellationToken ct)
        { Calls++; await verify(ct); Entered.TrySetResult(); await Release.Task; await verify(ct); return "PRIVATE_DICTATION_RESULT"; }
        public ValueTask DisposeAsync() { Stopped.TrySetResult(); return ValueTask.CompletedTask; }
    }
    private sealed class Handler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
    { protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) => send(request, ct); }
    private static TaskCompletionSource Signal() => new(TaskCreationOptions.RunContinuationsAsynchronously);
    private static async Task<JsonDocument> Corpus(CancellationToken ct) => JsonDocument.Parse(await File.ReadAllBytesAsync(Path.Combine(Environment.GetEnvironmentVariable("CODEX_MOBILE_RECEIPT_FIXTURES")!, "dictation-cases.json"), ct), new JsonDocumentOptions { MaxDepth = 256 });
    private static async Task<JsonElement> Outcome(Func<Task<object>> work)
    {
        try { return JsonSerializer.SerializeToElement(new { result = await work() }, ApiJson.Wire); }
        catch (ApiFault failure) { return JsonSerializer.SerializeToElement(new { error = new { status = failure.Status, code = failure.Code, message = failure.Message, retryable = failure.Retryable } }, ApiJson.Wire); }
    }
    private static void Matches(JsonElement expected, JsonElement actual)
    {
        var key = expected.TryGetProperty("error", out _) ? "error" : "result";
        Assert.True(actual.TryGetProperty(key, out var value), actual.GetRawText());
        Assert.Equal(LegacyJson.Stringify(expected.GetProperty(key)), LegacyJson.Stringify(value));
    }
    [Fact(Timeout = 30000)]
    public async Task DictationCanonicalAudioAndLanguagesMatchActualLegacyDecoder()
    {
        var ct = TestContext.Current.CancellationToken; using var corpus = await Corpus(ct);
        foreach (var row in corpus.RootElement.GetProperty("decode").EnumerateArray())
        {
            var input = row.GetProperty("input").Deserialize<DictationRequest>(ApiJson.Wire)!;
            Matches(row, await Outcome(() => { var bytes = DictationCache.Decode(input); return Task.FromResult<object>(new { size = bytes.Length, hash = Convert.ToHexStringLower(SHA256.HashData(bytes)) }); }));
        }
    }
    [Fact(Timeout = 30000)]
    public async Task DictationNativeRoutingCredentialsMultipartAndBoundedResponsesMatchActualLegacyTransport()
    {
        var ct = TestContext.Current.CancellationToken; using var corpus = await Corpus(ct); var root = corpus.RootElement;
        var clock = new TestClock { Now = DateTimeOffset.FromUnixTimeMilliseconds(root.GetProperty("now").GetInt64()) };
        var input = root.GetProperty("input").Deserialize<DictationRequest>(ApiJson.Wire)!; var audio = DictationCache.Decode(input);
        foreach (var row in root.GetProperty("native").EnumerateArray())
        {
            int calls = 0, verifies = 0; JsonElement? transport = null;
            var credentials = row.GetProperty("credentials"); var auth = new NativeAuthSnapshot(credentials.GetProperty("account"), credentials.GetProperty("requirements"), credentials.GetProperty("auth"));
            using var client = new HttpClient(new Handler(async (request, token) =>
            {
                calls++; Assert.Equal(auth.Auth.GetProperty("authToken").GetString(), request.Headers.Authorization!.Parameter);
                Assert.Equal("multipart/form-data", request.Content!.Headers.ContentType!.MediaType);
                var bytes = await request.Content.ReadAsByteArrayAsync(token); Assert.True(bytes.AsSpan().IndexOf(audio) >= 0);
                Assert.Contains("ru-RU", Encoding.UTF8.GetString(bytes));
                string? Header(string name) => request.Headers.TryGetValues(name, out var values) ? string.Join(" ", values) : null;
                transport = JsonSerializer.SerializeToElement(new { url = request.RequestUri!.ToString(), method = request.Method.Method, account = Header("ChatGPT-Account-Id"), originator = Header("originator"), agent = Header("User-Agent"), routing = Header("X-OpenAI-Account-Routing-Override"), fedramp = Header("X-OpenAI-Fedramp") }, new JsonSerializerOptions(ApiJson.Wire) { DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.Never });
                if (row.GetProperty("networkFailure").GetBoolean()) throw new HttpRequestException("private upstream details");
                return new HttpResponseMessage((HttpStatusCode)row.GetProperty("status").GetInt32()) { Content = new StringContent(row.GetProperty("body").GetString()!, Encoding.UTF8, "application/json") };
            }));
            var service = new NativeDictation(client, clock);
            Matches(row, await Outcome(async () => await service.TranscribeAsync(audio, input.Language, _ => Task.FromResult(auth), _ => { verifies++; return Task.CompletedTask; }, ct)));
            Assert.Equal(row.GetProperty("calls").GetInt32(), calls); Assert.Equal(row.GetProperty("verifies").GetInt32(), verifies);
            if (transport is { } sent) Assert.Equal(LegacyJson.Stringify(row.GetProperty("transport")), LegacyJson.Stringify(sent));
        }
    }
    [Fact(Timeout = 30000)]
    public async Task DictationReplayConflictExpiryAndClearMatchActualLegacyCacheWithoutPersistingAudio()
    {
        var ct = TestContext.Current.CancellationToken; using var corpus = await Corpus(ct); var root = corpus.RootElement;
        var clock = new TestClock { Now = DateTimeOffset.FromUnixTimeMilliseconds(root.GetProperty("now").GetInt64()) };
        await using var cache = new DictationCache(clock); var input = root.GetProperty("input").Deserialize<DictationRequest>(ApiJson.Wire)!; int calls = 0;
        Task<string> Work(byte[] audio, CancellationToken token) { calls++; return Task.FromResult("Synthetic dictated sentence."); }
        var expected = root.GetProperty("replay").EnumerateArray().ToArray();
        Matches(expected[0], await Outcome(async () => await cache.ExecuteAsync("fixture:phone", input, ct, Work)));
        Matches(expected[1], await Outcome(async () => await cache.ExecuteAsync("fixture:phone", input, ct, Work)));
        Matches(expected[2], await Outcome(async () => await cache.ExecuteAsync("fixture:phone", input with { Language = "en" }, ct, Work)));
        clock.Now = clock.Now.AddMilliseconds(300001);
        Matches(expected[3], await Outcome(async () => await cache.ExecuteAsync("fixture:phone", input, ct, Work)));
        cache.Clear(); Matches(expected[4], await Outcome(async () => await cache.ExecuteAsync("fixture:phone", input, ct, Work)));
        Assert.Equal(root.GetProperty("calls").GetInt32(), calls);
        var retry = input with { OperationId = Guid.NewGuid().ToString() };
        await Assert.ThrowsAsync<ApiFault>(() => cache.ExecuteAsync("fixture:phone", retry, ct, (_, _) => Task.FromException<string>(new ApiFault(502, "dictation_failed", "Synthetic outage"))));
        Assert.Equal("Synthetic dictated sentence.", (await cache.ExecuteAsync("fixture:phone", retry, ct, Work)).Text);
    }
    [Fact(Timeout = 30000)]
    public async Task DictationTimeoutCanRetryAndTextEncodedResponseAndReceiptBudgetsStayBounded()
    {
        var ct = TestContext.Current.CancellationToken; using var corpus = await Corpus(ct); var input = corpus.RootElement.GetProperty("input").Deserialize<DictationRequest>(ApiJson.Wire)!;
        var clock = new TimeoutClock(); await using var timed = new DictationCache(clock); var entered = Signal();
        var pending = timed.ExecuteAsync("timed", input, ct, async (_, token) => { entered.TrySetResult(); await Task.Delay(Timeout.InfiniteTimeSpan, token); return "unreachable"; });
        await entered.Task.WaitAsync(ct); (await clock.Created.Task.WaitAsync(ct)).Fire(); Assert.Equal("dictation_timeout", (await Assert.ThrowsAsync<ApiFault>(() => pending)).Code);
        Assert.Equal("retry", (await timed.ExecuteAsync("timed", input, ct, (_, _) => Task.FromResult("retry"))).Text);
        var ttl = new TestClock(); await using var bounded = new DictationCache(ttl);
        foreach (var text in new[] { new string('x', 16385), new string('\0', 16384) })
            Assert.Equal("dictation_response_invalid", (await Assert.ThrowsAsync<ApiFault>(() => bounded.ExecuteAsync("budget", input with { OperationId = Guid.NewGuid().ToString() }, ct, (_, _) => Task.FromResult(text)))).Code);
        bounded.Clear();
        for (var i = 0; i < 64; i++) await bounded.ExecuteAsync("budget", input with { OperationId = i.ToString() }, ct, (_, _) => Task.FromResult("bounded"));
        Assert.Equal("dictation_busy", (await Assert.ThrowsAsync<ApiFault>(() => bounded.ExecuteAsync("budget", input with { OperationId = "overflow" }, ct, (_, _) => Task.FromResult("unreachable")))).Code);
        ttl.Now = ttl.Now.AddMinutes(5); bounded.Prune(); Assert.Equal("fresh", (await bounded.ExecuteAsync("budget", input, ct, (_, _) => Task.FromResult("fresh"))).Text);
    }
    [Theory(Timeout = 30000)]
    [InlineData("revoke")]
    [InlineData("account")]
    [InlineData("shutdown")]
    public async Task DictationRevocationAccountSwitchAndShutdownDiscardLateTextAndDrainBeforeSourceRelease(string change)
    {
        var ct = TestContext.Current.CancellationToken; using var corpus = await Corpus(ct); var input = corpus.RootElement.GetProperty("input").Deserialize<DictationRequest>(ApiJson.Wire)!;
        var source = new HeldSource(); await using var fixture = new ServerFixture { OverrideSource = source }; var (phone, session) = await fixture.Phone(); using var client = phone;
        var pending = client.PostAsJsonAsync("/v1/dictation", input, ApiJson.Wire, ct); Task? stop = null;
        try
        {
            await source.Entered.Task.WaitAsync(ct);
            if (change == "revoke") { using var pc = fixture.Pc(); using var revoked = await pc.PostAsJsonAsync("/internal/revoke", new { deviceId = session.DeviceId }, ct); Assert.Equal(HttpStatusCode.OK, revoked.StatusCode); }
            else if (change == "account") { source.Epoch = "next-account"; using var refresh = await client.GetAsync("/v1/session", ct); Assert.Equal(HttpStatusCode.OK, refresh.StatusCode); }
            else
            {
                stop = fixture.Services.GetRequiredService<ServerLifetime>().StopAsync(ct); Assert.False(stop.IsCompleted); Assert.False(source.Stopped.Task.IsCompleted);
                Assert.True(File.Exists(Path.Combine(fixture.Services.GetRequiredService<PrivateDocuments>().Root, "instance.lock")));
                using var refused = await client.PostAsJsonAsync("/v1/dictation", input with { OperationId = Guid.NewGuid().ToString() }, ApiJson.Wire, ct); Assert.Equal(HttpStatusCode.ServiceUnavailable, refused.StatusCode); Assert.Equal(1, source.Calls);
            }
            source.Release.TrySetResult(); using var response = await pending; Assert.Equal(499, (int)response.StatusCode); Assert.DoesNotContain("PRIVATE_DICTATION_RESULT", await response.Content.ReadAsStringAsync(ct));
            if (stop is not null) { await stop.WaitAsync(ct); Assert.True(source.Stopped.Task.IsCompleted); }
            else if (change == "account") { using var retried = await client.PostAsJsonAsync("/v1/dictation", input, ApiJson.Wire, ct); Assert.Equal(HttpStatusCode.OK, retried.StatusCode); Assert.Equal(2, source.Calls); }
        }
        finally { source.Release.TrySetResult(); try { using var response = await pending; } catch (HttpRequestException) { } if (stop is not null) await stop; }
    }
    [Fact(Timeout = 30000)]
    public async Task DictationSharedCallersCancelIndependentlyAndGlobalCapacityRemainsBounded()
    {
        var ct = TestContext.Current.CancellationToken; using var corpus = await Corpus(ct); var input = corpus.RootElement.GetProperty("input").Deserialize<DictationRequest>(ApiJson.Wire)!;
        await using var cache = new DictationCache(new TestClock()); var entered = Signal(); var release = Signal(); var secondEntered = Signal(); var secondRelease = Signal(); int calls = 0; CancellationToken workToken = default;
        using var firstCaller = CancellationTokenSource.CreateLinkedTokenSource(ct);
        async Task<string> Work(byte[] bytes, CancellationToken token) { calls++; workToken = token; entered.TrySetResult(); await release.Task; token.ThrowIfCancellationRequested(); return "shared"; }
        var first = cache.ExecuteAsync("phone-one", input, firstCaller.Token, Work); await entered.Task.WaitAsync(ct);
        var joined = cache.ExecuteAsync("phone-one", input, ct, Work); firstCaller.Cancel(); Assert.Equal("dictation_cancelled", (await Assert.ThrowsAsync<ApiFault>(() => first)).Code); Assert.False(workToken.IsCancellationRequested);
        Assert.Equal("dictation_busy", (await Assert.ThrowsAsync<ApiFault>(() => cache.ExecuteAsync("phone-one", input with { OperationId = "different" }, ct, Work))).Code);
        var second = cache.ExecuteAsync("phone-two", input, ct, async (_, token) => { secondEntered.TrySetResult(); await secondRelease.Task; token.ThrowIfCancellationRequested(); return "second"; }); await secondEntered.Task.WaitAsync(ct);
        Assert.Equal("dictation_busy", (await Assert.ThrowsAsync<ApiFault>(() => cache.ExecuteAsync("phone-three", input, ct, Work))).Code);
        release.TrySetResult(); secondRelease.TrySetResult(); Assert.Equal("shared", (await joined).Text); Assert.Equal("second", (await second).Text); Assert.Equal(1, calls);
        using var cancelled = new CancellationTokenSource(); var lastEntered = Signal(); var lastRelease = Signal(); var last = cache.ExecuteAsync("last", input, cancelled.Token, async (_, token) => { workToken = token; lastEntered.TrySetResult(); await lastRelease.Task; token.ThrowIfCancellationRequested(); return "late"; }); await lastEntered.Task.WaitAsync(ct);
        cancelled.Cancel(); Assert.Equal("dictation_cancelled", (await Assert.ThrowsAsync<ApiFault>(() => last)).Code); Assert.True(workToken.IsCancellationRequested);
        var drain = cache.DisposeAsync().AsTask(); Assert.False(drain.IsCompleted); await Assert.ThrowsAsync<ObjectDisposedException>(() => cache.ExecuteAsync("closed", input, ct, Work)); lastRelease.TrySetResult(); await drain.WaitAsync(ct);
    }
    [Fact(Timeout = 30000)]
    public async Task DictationHttpUsesRealNativeCredentialPathPreservesLegacyWireAndDoesNotSendMessages()
    {
        var ct = TestContext.Current.CancellationToken; using var corpus = await Corpus(ct); var root = corpus.RootElement; var credential = root.GetProperty("native")[0].GetProperty("credentials");
        await using var peer = new NativeSourcePeer(); peer.Clock.Now = DateTimeOffset.FromUnixTimeMilliseconds(root.GetProperty("now").GetInt64()); peer.AccountOverride = credential.GetProperty("account");
        peer.ExtraSend = (wire, request) => { var method = request.GetProperty("method").GetString(); if (method == "configRequirements/read") wire.Reply(request, credential.GetProperty("requirements")); else if (method == "getAuthStatus") wire.Reply(request, credential.GetProperty("auth")); };
        int calls = 0; using var upstream = new HttpClient(new Handler((request, token) => { calls++; return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{\"text\":\"Synthetic dictated sentence.\"}") }); }));
        var source = new NativeCodexSource(peer.Context, peer.Observations, peer.Clock, dictation: new(upstream, peer.Clock));
        await using var fixture = new ServerFixture { OverrideSource = source }; fixture.UseRealHttp(); var (phone, _) = await fixture.Phone(); using var client = phone;
        foreach (var row in root.GetProperty("http").EnumerateArray())
        {
            using var response = await client.PostAsJsonAsync("/v1/dictation", row.GetProperty("input"), ApiJson.Wire, ct); Assert.Equal(row.GetProperty("status").GetInt32(), (int)response.StatusCode);
            using var body = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(ct)); var expected = row.GetProperty("body");
            if (response.IsSuccessStatusCode) Assert.Equal(LegacyJson.Stringify(expected), LegacyJson.Stringify(body.RootElement));
            else Assert.Equal(expected.GetProperty("error").GetString(), body.RootElement.GetProperty("error").GetString());
        }
        var maximum = root.GetProperty("decode")[1].GetProperty("input").Deserialize<DictationRequest>(ApiJson.Wire)! with { OperationId = Guid.NewGuid().ToString() };
        using var full = await client.PostAsJsonAsync("/v1/dictation", maximum, ApiJson.Wire, ct); Assert.Equal(HttpStatusCode.OK, full.StatusCode);
        var (otherPhone, _) = await fixture.Phone(); using var other = otherPhone; var input = root.GetProperty("input").Deserialize<DictationRequest>(ApiJson.Wire)!;
        using var isolated = await other.PostAsJsonAsync("/v1/dictation", input, ApiJson.Wire, ct); Assert.Equal(HttpStatusCode.OK, isolated.StatusCode); Assert.Equal(4, calls);
        Assert.Contains(peer.Requests, request => request.GetProperty("method").GetString() == "getAuthStatus");
        Assert.Equal("rpc_forbidden", (await Assert.ThrowsAsync<ApiFault>(() => peer.Rpc.ReadAsync("getAuthStatus", new { includeToken = true }, ct))).Code);
        Assert.DoesNotContain(peer.Requests, request => request.GetProperty("method").GetString() is "turn/start" or "turn/steer" or "thread/resume");
        foreach (var path in Directory.GetFiles(fixture.Services.GetRequiredService<PrivateDocuments>().Root, "*.json"))
        { var text = await File.ReadAllTextAsync(path, ct); Assert.DoesNotContain("Synthetic dictated sentence.", text); Assert.DoesNotContain(input.AudioBase64, text); Assert.DoesNotContain(credential.GetProperty("auth").GetProperty("authToken").GetString()!, text); }
    }
    [Theory(Timeout = 30000)]
    [InlineData("workspace")]
    [InlineData("user")]
    [InlineData("refresh")]
    public async Task DictationNativeCredentialsStayBoundToCapturedIdentityAcrossTransientAccountChangesAndTokenRefresh(string change)
    {
        var ct = TestContext.Current.CancellationToken; using var corpus = await Corpus(ct); var root = corpus.RootElement;
        var original = root.GetProperty("native")[0].GetProperty("credentials"); var alternate = JsonNode.Parse(original.GetRawText())!.AsObject();
        if (change == "workspace") alternate["account"]!["workspaceRouting"]!["chatgptAccountId"] = "other-workspace";
        if (change == "user") alternate["account"]!["account"]!["email"] = "other-user@example.invalid";
        var claims = new JsonObject { ["exp"] = root.GetProperty("now").GetInt64() / 1000 + 7200, ["https://api.openai.com/auth"] = new JsonObject { ["chatgpt_account_id"] = change == "workspace" ? "other-workspace" : "synthetic-account" } };
        alternate["auth"]!["authToken"] = "fixture." + Convert.ToBase64String(NativeJson.Serialize(claims)).TrimEnd('=').Replace('+', '-').Replace('/', '_') + ".refreshed";
        using var changed = JsonDocument.Parse(NativeJson.Serialize(alternate)); var candidate = changed.RootElement;
        await using var peer = new NativeSourcePeer(); peer.Clock.Now = DateTimeOffset.FromUnixTimeMilliseconds(root.GetProperty("now").GetInt64()); peer.AccountOverride = original.GetProperty("account");
        var selected = original;
        peer.ExtraSend = (wire, request) => { var method = request.GetProperty("method").GetString(); if (method == "configRequirements/read") wire.Reply(request, selected.GetProperty("requirements")); else if (method == "getAuthStatus") wire.Reply(request, selected.GetProperty("auth")); };
        var epoch = await peer.Context.IdentityAsync(ct); var scope = peer.Context.Capture(epoch); int calls = 0;
        using var client = new HttpClient(new Handler((_, _) => { calls++; return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{\"text\":\"bound\"}") }); }));
        var native = new NativeDictation(client, peer.Clock);
        async Task<NativeAuthSnapshot> Acquire(CancellationToken token)
        {
            selected = candidate; peer.AccountOverride = candidate.GetProperty("account");
            try { return await peer.Context.DictationAuthAsync(scope, token); }
            finally { selected = original; peer.AccountOverride = original.GetProperty("account"); }
        }
        var work = native.TranscribeAsync(DictationCache.Decode(root.GetProperty("input").Deserialize<DictationRequest>(ApiJson.Wire)!), "ru-RU", Acquire, token => peer.Context.RequireAsync(scope, token), ct);
        if (change == "refresh") { Assert.Equal("bound", await work); Assert.Equal(1, calls); }
        else { Assert.Equal("source_changed", (await Assert.ThrowsAsync<ApiFault>(() => work)).Code); Assert.Equal(0, calls); }
        Assert.Equal(epoch, await peer.Context.IdentityAsync(ct));
    }
}
