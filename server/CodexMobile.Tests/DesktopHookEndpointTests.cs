using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CodexMobile.Contracts;
using CodexMobile.Core;
using CodexMobile.Core.Codex;
using Xunit;

namespace CodexMobile.Tests;

public sealed class DesktopHookEndpointTests
{
    private const string Route = "/internal/codex-hooks";
    private const string Chat = "fixture-chat";
    private const string Turn = "fixture-turn";
    private static readonly string Project = Path.Combine(Path.GetTempPath(), "hook-fixture-project");
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task HookAcceptsOnlyLoopbackPcAuthenticationAndClosedMetadata()
    {
        var source = new HookSource();
        await using var fixture = new ServerFixture { OverrideSource = source };
        using var anonymous = fixture.CreateClient();
        using var pc = fixture.Pc();
        using var foreign = fixture.Pc();
        foreign.DefaultRequestHeaders.Add("x-fixture-lan", "1");
        using var noCredentials = await anonymous.PostAsJsonAsync(Route, Signal(), Ct);
        using var wrongAddress = await foreign.PostAsJsonAsync(Route, Signal(), Ct);
        using var extra = await pc.PostAsJsonAsync(Route, new { secretToolInput = "discard" }, Ct);
        using var invalidModel = await pc.PostAsJsonAsync(Route, Signal(model: "secret free text"), Ct);
        using var malformedQuery = await pc.GetAsync(Route + $"?threadId={Chat}&turnId={Turn}&turnId=older", Ct);
        Assert.Equal(HttpStatusCode.Unauthorized, noCredentials.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, wrongAddress.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, extra.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, invalidModel.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, malformedQuery.StatusCode);
        Assert.Equal(0, source.OwnerReads);
    }

    [Fact]
    public async Task HookRequiresMatchingProjectAndLiveDesktopTurnAndPartitionsOwnerGeneration()
    {
        var source = new HookSource();
        await using var fixture = new ServerFixture { OverrideSource = source };
        using var pc = fixture.Pc();
        await Post(pc, Signal(turnId: "older-turn"));
        await Post(pc, Signal(cwd: Project + "-sibling"));
        await Post(pc, Signal(projectRoot: Project + "-sibling", cwd: Project + "-sibling"));
        Assert.Null((await Observe(pc))!.ModelAttempt);
        await Post(pc, Signal());
        Assert.Equal("fixture-model", (await Observe(pc))?.ModelAttempt?.Model);
        Assert.Null(await Observe(pc, "other-chat"));
        source.Generation++;
        Assert.Null((await Observe(pc))!.ModelAttempt);
        source.Phase = "idle";
        await Post(pc, Signal());
        Assert.Null((await Observe(pc))!.ModelAttempt);
    }

    [Fact]
    public async Task HookCorrelatesQuestionReturnAndDeduplicatesModelAttemptsWithoutSettingsOrWaitingClaims()
    {
        var source = new HookSource();
        await using var fixture = new ServerFixture { OverrideSource = source };
        using var pc = fixture.Pc();
        await Post(pc, Signal());
        await Post(pc, Signal(model: "different-model"));
        await Post(pc, Signal("PermissionRequest", eventId: null, model: null, attempt: null));
        await Post(pc, Signal("PreToolUse", eventId: "call-synthetic", model: null, attempt: null));
        await Post(pc, Signal("PostToolUse", eventId: "unrelated", model: null, attempt: null));
        var before = (await Observe(pc))!;
        Assert.Equal("fixture-model", before.ModelAttempt?.Model);
        Assert.NotNull(before.PermissionHookObservedAt);
        Assert.NotNull(before.QuestionToolEnteredAt);
        Assert.Null(before.QuestionToolReturnedAt);
        await Post(pc, Signal("PostToolUse", eventId: "call-synthetic", model: null, attempt: null));
        await Post(pc, Signal(model: "fallback-model", attempt: 2));
        var after = (await Observe(pc))!;
        Assert.NotNull(after.QuestionToolReturnedAt);
        Assert.Equal(2, after.ModelAttempt?.Attempt);
        Assert.Equal("fallback-model", after.ModelAttempt?.Model);
        using var response = await pc.GetAsync(Route + $"?threadId={Chat}&turnId={Turn}", Ct);
        var json = await response.Content.ReadAsStringAsync(Ct);
        foreach (var privateField in new[] { "cwd", "projectRoot", "call-synthetic", "reasoning", "isWaiting" })
            Assert.DoesNotContain(privateField, json, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void HookDiagnosticsExpireAndRejectLateSourceReads()
    {
        var clock = new AccountClock();
        var observations = new DesktopHookObservations(clock);
        var current = true;
        var source = new SourceSnapshot("epoch", 1, () => { if (!current) throw ApiFault.SourceChanged(); });
        observations.Record(source, Signal());
        Assert.NotNull(observations.Read(source, Chat, Turn).ModelAttempt);
        clock.Now = clock.Now.AddMinutes(5);
        Assert.Null(observations.Read(source, Chat, Turn).ModelAttempt);
        current = false;
        Assert.Throws<ApiFault>(() => observations.Record(source, Signal()));
        Assert.Throws<ApiFault>(() => observations.Read(source, Chat, Turn));
    }

    private static DesktopHookSignal Signal(string @event = "PreModelRequest", string? eventId = "mock-request",
        string? model = "fixture-model", int? attempt = 1, string turnId = Turn, string? projectRoot = null, string? cwd = null) =>
        new(@event, projectRoot ?? Project, cwd ?? Project, Chat, turnId, eventId, model, attempt);

    private static async Task Post(HttpClient pc, DesktopHookSignal signal)
    {
        using var response = await pc.PostAsJsonAsync(Route, signal, Ct);
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
    }

    private static async Task<DesktopHookReport?> Observe(HttpClient pc, string chat = Chat)
    {
        using var response = await pc.GetAsync(Route + $"?threadId={chat}&turnId={Turn}", Ct);
        response.EnsureSuccessStatusCode();
        var body = await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
        return body.GetProperty("observation").Deserialize<DesktopHookReport>(ApiJson.Wire);
    }

    private sealed class HookSource : ICodexSource, IDesktopHookAuthority
    {
        public Capabilities Capabilities => new();
        public SourceHealth Health => new("ready", null);
        public long Generation { get; set; } = 1;
        public string Phase { get; set; } = "running";
        public int OwnerReads { get; private set; }
        public Task<string> IdentityAsync(CancellationToken ct) => Task.FromResult("fixture-epoch");
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        public Task<DesktopHookTurn?> ReadHookTurnAsync(string threadId, string turnId, string epoch, CancellationToken ct)
        {
            OwnerReads++;
            var generation = Generation;
            return Task.FromResult(threadId == Chat && turnId == Turn
                ? new DesktopHookTurn(Project, Phase, new(epoch, generation, () =>
                    { if (generation != Generation) throw ApiFault.SourceChanged(); }))
                : null);
        }
    }
}
