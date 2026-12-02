using System.Text.Json;
using System.Text.Json.Nodes;
using CodexMobile.Contracts;
using CodexMobile.Core;
using CodexMobile.Core.Commands;
using CodexMobile.Infrastructure.Codex;
using CodexMobile.Infrastructure.Codex.Chats;
using Xunit;

namespace CodexMobile.Tests;

public sealed class NativeThreadTitleTests
{
    private sealed class Generator : INativeTitleGeneration
    {
        public int Calls; public string? Prompt;
        public TaskCompletionSource<string?> Result = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task<string?> GenerateAsync(NativeReadScope scope, string prompt, CommandContext authority, CancellationToken ct)
        { Interlocked.Increment(ref Calls); Prompt = prompt; Entered.TrySetResult(); return Result.Task.WaitAsync(ct); }
    }
    private sealed class Peer : IAsyncDisposable
    {
        public NativeSourcePeer Native { get; } = new();
        public Generator Generator { get; } = new();
        public NativeThreadTitles Titles { get; }
        public string Name = "New chat"; public bool Authorized = true, RejectRename;
        public int Renames, Invalidations;
        public Peer()
        {
            Native.ThreadForId = id => JsonSerializer.SerializeToElement(new { id, name = Name });
            Native.ExtraSend = (stream, request) => {
                Assert.Equal("thread/name/set", request.GetProperty("method").GetString());
                Interlocked.Increment(ref Renames);
                if (RejectRename) stream.Error(request, -32000, "Synthetic rename refusal");
                else { Name = request.GetProperty("params").GetProperty("name").GetString()!; stream.Reply(request, new { }); }
            };
            Titles = new(Native.Context, Generator, (_, _) => Interlocked.Increment(ref Invalidations));
        }
        public async Task<(NativeReadScope Scope, CommandContext Authority)> Start()
        {
            var epoch = await Native.Context.IdentityAsync(TestContext.Current.CancellationToken);
            var scope = Native.Context.Capture(epoch);
            void Check() { Native.Context.Check(scope); if (!Authorized) throw CodexMobile.Core.ApiFault.SourceChanged(); }
            return (scope, new(epoch, "synthetic-device", () => { Check(); return Task.CompletedTask; }, Check));
        }
        public async ValueTask DisposeAsync() { await Titles.DisposeAsync(); await Native.DisposeAsync(); }
    }
    [Fact(Timeout = 10000)]
    public async Task AnAcknowledgedFirstRequestGetsASemanticTitleWithoutRepeatingItsMessage()
    {
        await using var peer = new Peer(); var (scope, authority) = await peer.Start();
        var text = "Почему-то не открываются png файлы, а те картинки что открываются слишком большие. Исправь просмотр изображений.";
        peer.Name = text;
        peer.Generator.Result.SetResult("Исправить просмотр изображений");
        await peer.Titles.ScheduleAsync(scope, "synthetic-chat", text, ["picture.png"], text, authority).WaitAsync(TestContext.Current.CancellationToken);
        Assert.Equal("Исправить просмотр изображений", peer.Name); Assert.Equal(1, peer.Renames); Assert.Equal(1, peer.Invalidations);
        Assert.Contains("picture.png", peer.Generator.Prompt); Assert.DoesNotContain(peer.Native.Requests, request => request.GetProperty("method").GetString() == "turn/start");
    }
    [Theory(Timeout = 10000)]
    [InlineData("manual")]
    [InlineData("source")]
    [InlineData("device")]
    public async Task ANameOrAuthorityChangeDuringGenerationCannotBeOverwritten(string change)
    {
        await using var peer = new Peer(); var (scope, authority) = await peer.Start();
        var scheduled = peer.Titles.ScheduleAsync(scope, "synthetic-chat", "Synthetic first request", [], null, authority);
        await peer.Generator.Entered.Task.WaitAsync(TestContext.Current.CancellationToken);
        if (change == "manual") peer.Name = "My explicit name";
        if (change == "device") peer.Authorized = false;
        if (change == "source") { peer.Native.AccountId = "workspace-two"; await peer.Native.Context.IdentityAsync(TestContext.Current.CancellationToken); }
        peer.Generator.Result.SetResult("Generated title"); await scheduled;
        Assert.Equal(0, peer.Renames); Assert.Equal(0, peer.Invalidations);
    }
    [Fact(Timeout = 10000)]
    public async Task DuplicateRequestsAndRenameRefusalsNeverReplayMetadataOrUserInput()
    {
        await using var peer = new Peer { RejectRename = true }; var (scope, authority) = await peer.Start();
        var first = peer.Titles.ScheduleAsync(scope, "synthetic-chat", "First", [], null, authority);
        var duplicate = peer.Titles.ScheduleAsync(scope, "synthetic-chat", "Different", [], null, authority);
        peer.Generator.Result.SetResult("Generated title"); await Task.WhenAll(first, duplicate).WaitAsync(TestContext.Current.CancellationToken);
        await peer.Titles.ScheduleAsync(scope, "synthetic-chat", "Retry", [], null, authority);
        Assert.Equal(1, peer.Generator.Calls); Assert.Equal(1, peer.Renames); Assert.Equal("New chat", peer.Name);
    }
    [Fact(Timeout = 10000)]
    public async Task DisposalCancelsAndJoinsGenerationWithoutWritingATitle()
    {
        await using var peer = new Peer(); var (scope, authority) = await peer.Start();
        var scheduled = peer.Titles.ScheduleAsync(scope, "synthetic-chat", "First", [], null, authority);
        await peer.Generator.Entered.Task.WaitAsync(TestContext.Current.CancellationToken);
        await peer.Titles.DisposeAsync(); await scheduled; Assert.Equal(0, peer.Renames);
    }
    [Theory(Timeout = 10000)]
    [InlineData("session", false)]
    [InlineData("desktop", false)]
    [InlineData("session", true)]
    public async Task OnlyAnAcknowledgedFirstSendSchedulesBackgroundNamingWithoutWaitingForGeneration(string route, bool invalidAck)
    {
        var ct = TestContext.Current.CancellationToken;
        var row = NativeJson.Own(await NativeMessageTests.Case("session", "first-title", ct))!.AsObject();
        row["route"] = route; row["config"]!["invalidAck"] = invalidAck;
        var generator = new Generator();
        await using var peer = new NativeMessagePeer(NativeMessagePeer.Element(row), generator);
        var epoch = await peer.Start(ct);
        if (invalidAck)
        {
            var failure = await Assert.ThrowsAsync<ApiFault>(() => peer.Messages.SendAsync("chat", peer.Input, peer.Attachments, peer.Authority(epoch), false, ct));
            Assert.Equal("command_outcome_unknown", failure.Code); Assert.Equal(0, generator.Calls); return;
        }
        Assert.Equal(CommandAction.Send, await peer.Messages.SendAsync("chat", peer.Input, peer.Attachments, peer.Authority(epoch), false, ct));
        await generator.Entered.Task.WaitAsync(ct); Assert.False(generator.Result.Task.IsCompleted);
        generator.Result.TrySetResult(null);
    }
}
