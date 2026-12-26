using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using CodexMobile.Contracts;
using CodexMobile.Core;
using CodexMobile.Core.Codex;
using CodexMobile.Core.Commands;
using CodexMobile.Core.Composer;
using CodexMobile.Core.Persistence;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace CodexMobile.Tests;

internal sealed class ComposerFixtureSource : ICodexSource, IComposerSpeedSource
{
    public bool Hold;
    public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public ConcurrentQueue<ComposerSpeedChange> Delivered { get; } = new();
    public Capabilities Capabilities => new() { Composer = true };
    public SourceHealth Health => new("ready", null);
    public Task<string> IdentityAsync(CancellationToken ct) => Task.FromResult("epoch");
    public async Task ChangeSpeedAsync(string id, ComposerSpeedChange request, CommandContext authority, CancellationToken ct)
    { await authority.Admit(); authority.Check(); Delivered.Enqueue(request); Entered.TrySetResult(); if (Hold) await Release.Task; }
    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}

public sealed class ComposerControlHttpTests
{
    [Theory(Timeout = 60000)]
    [ClassData(typeof(HttpFixtureBatches))]
    public async Task SpeedHttpCoercionUnknownFieldsAndOrderedJournalHashMatchActualLegacyRoute(int batch)
    {
        var ct = TestContext.Current.CancellationToken; using var rows = JsonDocument.Parse(await File.ReadAllBytesAsync(Path.Combine(Environment.GetEnvironmentVariable("CODEX_MOBILE_RECEIPT_FIXTURES")!, "composer-control-http-cases.json"), ct)); Assert.Equal(22, rows.RootElement.GetArrayLength());
        foreach (var row in HttpFixtureBatches.Rows(rows.RootElement, batch))
        {
            var source = new ComposerFixtureSource(); await using var server = new ServerFixture { OverrideSource = source }; var (phone, _) = await server.Phone(); using var client = phone;
            using var content = new StringContent(row.GetProperty("raw").Deserialize<string>(ApiJson.Wire)!, Encoding.UTF8, "application/json"); using var response = await client.PostAsync("/v1/threads/chat/composer/speed", content, ct);
            Assert.Equal(row.GetProperty("status").GetInt32(), (int)response.StatusCode);
            if (response.IsSuccessStatusCode)
            {
                Assert.Equal(row.GetProperty("response").Deserialize<CommandResult>(ApiJson.Wire), await response.Content.ReadFromJsonAsync<CommandResult>(ApiJson.Wire, ct));
                Assert.Equal(row.GetProperty("delivered")[0].GetProperty("request").Deserialize<ComposerSpeedChange>(ApiJson.Wire), Assert.Single(source.Delivered));
                using var journal = JsonDocument.Parse((await server.Services.GetRequiredService<IPrivateDocuments>().ReadAsync("operations.json", 131072, ct))!);
                Assert.Equal(row.GetProperty("payloadHash").GetString(), journal.RootElement.GetProperty("rows").EnumerateObject().Single().Value.GetProperty("hash").GetString());
            }
            else
            {
                Assert.Empty(source.Delivered); using var error = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(ct));
                Assert.Equal(row.GetProperty("response").GetProperty("error").GetString(), error.RootElement.GetProperty("error").GetString());
            }
        }
    }
    [Fact(Timeout = 60000)]
    public async Task SpeedNativeHttpAckAndUnknownReadbackReplayAcrossDevicesAndHostRecreationWithoutRedispatch()
    {
        var ct = TestContext.Current.CancellationToken;
        foreach (var name in new[] { "fast", "missing-readback" })
        {
            using var directory = new TestDirectory(); var state = Path.Combine(directory.Root, "state"); var row = await NativeComposerControlTests.Case("desktop", "speed", name, ct);
            await using var peer = new ComposerControlPeer(row); var request = row.GetProperty("input").Deserialize<ComposerSpeedChange>(ApiJson.Wire)!; DeviceSession original; CommandResult result;
            await using (var server = new ServerFixture { OverrideSource = peer.Source, StateDirectory = state })
            {
                server.UseRealHttp(); var (phone, session) = await server.Phone(); original = session; using var client = phone; var (another, _) = await server.Phone(); using var other = another;
                using var response = await client.PostAsJsonAsync("/v1/threads/chat/composer/speed", request, ApiJson.Wire, ct); response.EnsureSuccessStatusCode(); result = (await response.Content.ReadFromJsonAsync<CommandResult>(ApiJson.Wire, ct))!;
                Assert.Equal(name == "fast" ? CommandState.Accepted : CommandState.Uncertain, result.Status); Assert.Equal(CommandAction.Settings, result.Action);
                using var replay = await client.PostAsJsonAsync("/v1/threads/chat/composer/speed", request, ApiJson.Wire, ct); replay.EnsureSuccessStatusCode(); Assert.Equal(result, await replay.Content.ReadFromJsonAsync<CommandResult>(ApiJson.Wire, ct));
                // Receipts are device-scoped, as in the legacy BFF. Another
                // device must pass its own live precondition instead of borrowing
                // this phone's receipt, including when this result is unknown.
                var otherRequest = name == "fast" ? request : request with { Expected = request.Expected with { Model = "changed-elsewhere" } };
                using var crossDevice = await other.PostAsJsonAsync("/v1/threads/chat/composer/speed", otherRequest, ApiJson.Wire, ct); Assert.Equal(HttpStatusCode.Conflict, crossDevice.StatusCode);
                using var conflict = await client.PostAsJsonAsync("/v1/threads/chat/composer/speed", request with { Tier = null }, ApiJson.Wire, ct); Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode); Assert.Single(peer.Writes);
            }
            // Use the same native identity in a fresh host to read the saved receipt.
            await using var freshPeer = new ComposerControlPeer(row); await using var restored = new ServerFixture { OverrideSource = freshPeer.Source, StateDirectory = state };
            using var next = restored.CreateClient(); next.DefaultRequestHeaders.Authorization = new("Bearer", original.AccessToken);
            using var saved = await next.PostAsJsonAsync("/v1/threads/chat/composer/speed", request, ApiJson.Wire, ct); saved.EnsureSuccessStatusCode(); Assert.Equal(result, await saved.Content.ReadFromJsonAsync<CommandResult>(ApiJson.Wire, ct)); Assert.Empty(freshPeer.Writes);
        }
    }
    [Fact(Timeout = 30000)]
    public async Task SpeedCallerCancellationCannotAbandonItsDurableOperationOrReleaseStateBeforeSettlement()
    {
        var ct = TestContext.Current.CancellationToken; using var directory = new TestDirectory(); var state = Path.Combine(directory.Root, "state"); var source = new ComposerFixtureSource { Hold = true };
        var server = new ServerFixture { OverrideSource = source, StateDirectory = state }; server.UseRealHttp(); var (phone, session) = await server.Phone(); using var client = phone;
        var request = new ComposerSpeedChange(Guid.NewGuid().ToString(), "model", "low", "priority", new("model", "low", null)); using var caller = CancellationTokenSource.CreateLinkedTokenSource(ct);
        try
        {
            var sending = client.PostAsJsonAsync("/v1/threads/chat/composer/speed", request, ApiJson.Wire, caller.Token); await source.Entered.Task.WaitAsync(ct); caller.Cancel(); await Assert.ThrowsAnyAsync<OperationCanceledException>(() => sending);
            var stopping = server.Services.GetRequiredService<CodexMobile.Server.Hosting.ServerLifetime>().StopAsync(ct); Assert.False(stopping.IsCompleted);
            await Assert.ThrowsAsync<IOException>(async () => await CodexMobile.Infrastructure.Persistence.StateLease.AcquireAsync(state, 17900, ct)); source.Release.TrySetResult(); await stopping; await server.DisposeAsync();
            var nextSource = new ComposerFixtureSource(); await using var reopened = new ServerFixture { OverrideSource = nextSource, StateDirectory = state }; using var next = reopened.CreateClient(); next.DefaultRequestHeaders.Authorization = new("Bearer", session.AccessToken);
            using var replay = await next.PostAsJsonAsync("/v1/threads/chat/composer/speed", request, ApiJson.Wire, ct); replay.EnsureSuccessStatusCode(); Assert.Equal(CommandState.Accepted, (await replay.Content.ReadFromJsonAsync<CommandResult>(ApiJson.Wire, ct))!.Status); Assert.Empty(nextSource.Delivered); Assert.Single(source.Delivered);
        }
        finally { source.Release.TrySetResult(); await server.DisposeAsync(); }
    }
}
