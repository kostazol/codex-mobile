using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Collections.Concurrent;
using CodexMobile.Contracts;
using CodexMobile.Core;
using CodexMobile.Core.Commands;
using CodexMobile.Core.Codex;
using CodexMobile.Core.Persistence;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace CodexMobile.Tests;

internal sealed class AnswerFixtureSource : ICodexSource, IQuestionAnswerSource
{
    public string Epoch = "epoch";
    public bool LostAck;
    public bool Hold { get; set; }
    public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public ConcurrentQueue<AnswerRequest> Delivered { get; } = new();
    public Capabilities Capabilities => new() { Questions = true };
    public SourceHealth Health => new("ready", null);
    public Task<string> IdentityAsync(CancellationToken ct) => Task.FromResult(Epoch);
    public async Task AnswerAsync(string id, AnswerRequest request, CommandContext authority, CancellationToken ct)
    {
        await authority.Admit(); authority.Check(); Delivered.Enqueue(request); Entered.TrySetResult(); if (Hold) await Release.Task;
        if (LostAck) throw new ApiFault(504, "command_outcome_unknown", "Synthetic acknowledgement loss.");
    }
    public ValueTask DisposeAsync() { Release.TrySetResult(); return ValueTask.CompletedTask; }
}

public sealed class QuestionAnswerTests
{
    [Theory(Timeout = 60000)]
    [ClassData(typeof(HttpFixtureBatches))]
    public async Task AnswerHttpNormalizationAndOrderedJournalHashMatchActualLegacyRoutes(int batch)
    {
        var ct = TestContext.Current.CancellationToken; var directory = Environment.GetEnvironmentVariable("CODEX_MOBILE_RECEIPT_FIXTURES")!;
        using var rows = JsonDocument.Parse(await File.ReadAllBytesAsync(Path.Combine(directory, "answer-http-cases.json"), ct)); Assert.Equal(15, rows.RootElement.GetArrayLength());
        foreach (var row in HttpFixtureBatches.Rows(rows.RootElement, batch))
        {
            var source = new AnswerFixtureSource(); await using var server = new ServerFixture { OverrideSource = source }; var (phone, _) = await server.Phone(); using var client = phone;
            using var content = new StringContent(row.GetProperty("raw").Deserialize<string>(ApiJson.Wire)!, Encoding.UTF8, "application/json"); using var response = await client.PostAsync("/v1/threads/chat/questions/respond", content, ct);
            Assert.Equal(row.GetProperty("status").GetInt32(), (int)response.StatusCode);
            if (response.IsSuccessStatusCode)
            {
                Assert.Equal(row.GetProperty("response").Deserialize<CommandResult>(ApiJson.Wire), await response.Content.ReadFromJsonAsync<CommandResult>(ApiJson.Wire, ct));
                Assert.Equal(row.GetProperty("delivered")[0].GetProperty("request").Deserialize<AnswerRequest>(ApiJson.Wire), Assert.Single(source.Delivered));
                var bytes = await server.Services.GetRequiredService<IPrivateDocuments>().ReadAsync("operations.json", 131072, ct); using var journal = JsonDocument.Parse(bytes!);
                Assert.Equal(row.GetProperty("payloadHash").GetString(), journal.RootElement.GetProperty("rows").EnumerateObject().Single().Value.GetProperty("hash").GetString());
            }
            else Assert.Empty(source.Delivered);
        }
    }

    [Fact(Timeout = 30000)]
    public async Task AnswerReplayPreservesPayloadOrderConflictsAndHostRecreationWithoutRedispatch()
    {
        var ct = TestContext.Current.CancellationToken; using var directory = new TestDirectory(); var state = Path.Combine(directory.Root, "state"); var source = new AnswerFixtureSource(); var operation = Guid.NewGuid().ToString();
        var request = new AnswerRequest(operation, "question", "turn", "A");
        foreach (var lost in new[] { false, true })
        {
            source.LostAck = lost; var current = request with { OperationId = Guid.NewGuid().ToString() }; CommandResult? result; DeviceSession? originalSession;
            await using (var server = new ServerFixture { OverrideSource = source, StateDirectory = state })
            {
                var (phone, session) = await server.Phone(); originalSession = session; using var client = phone;
                using var response = await client.PostAsJsonAsync("/v1/threads/chat/questions/respond", current, ct); response.EnsureSuccessStatusCode(); result = await response.Content.ReadFromJsonAsync<CommandResult>(ApiJson.Wire, ct); Assert.Equal(lost ? CommandState.Uncertain : CommandState.Accepted, result!.Status);
                using var duplicate = await client.PostAsJsonAsync("/v1/threads/chat/questions/respond", current, ct); duplicate.EnsureSuccessStatusCode(); Assert.Equal(result, await duplicate.Content.ReadFromJsonAsync<CommandResult>(ApiJson.Wire, ct));
                using var changed = await client.PostAsJsonAsync("/v1/threads/chat/questions/respond", current with { Answer = "B" }, ct); Assert.Equal(HttpStatusCode.Conflict, changed.StatusCode);
                using var reordered = await client.PostAsJsonAsync("/v1/threads/chat/questions/respond", new { answer = current.Answer, turnId = current.TurnId, questionId = current.QuestionId, operationId = current.OperationId }, ct); Assert.Equal(HttpStatusCode.Conflict, reordered.StatusCode);
            }
            // Reuse the exact original phone credential and device scope.
            await using var reopened = new ServerFixture { OverrideSource = source, StateDirectory = state }; using var next = reopened.CreateClient(); next.DefaultRequestHeaders.Authorization = new("Bearer", originalSession!.AccessToken);
            using var replay = await next.PostAsJsonAsync("/v1/threads/chat/questions/respond", current, ct); replay.EnsureSuccessStatusCode(); Assert.Equal(result, await replay.Content.ReadFromJsonAsync<CommandResult>(ApiJson.Wire, ct));
        }
        Assert.Equal(2, source.Delivered.Count);
    }
    [Fact(Timeout = 30000)]
    public async Task AnswerCallerCancellationAndShutdownKeepJournalOwnershipUntilConsentSettles()
    {
        var ct = TestContext.Current.CancellationToken; var directoryPath = Environment.GetEnvironmentVariable("CODEX_MOBILE_RECEIPT_FIXTURES")!;
        using var fixtures = JsonDocument.Parse(await File.ReadAllBytesAsync(Path.Combine(directoryPath, "native-answer-cases.json"), ct)); var row = fixtures.RootElement[0];
        await using var peer = new AnswerPeer { Pending = (System.Text.Json.Nodes.JsonArray)ObservationPeer.Node(row.GetProperty("pending"))!, HoldReply = true }; await peer.Start();
        using var directory = new TestDirectory(); var state = Path.Combine(directory.Root, "state"); var server = new ServerFixture { OverrideSource = peer.Source, StateDirectory = state }; var (phone, session) = await server.Phone(); using var client = phone;
        var request = row.GetProperty("request").Deserialize<AnswerRequest>(ApiJson.Wire)!; using var caller = CancellationTokenSource.CreateLinkedTokenSource(ct);
        try
        {
            var sending = client.PostAsJsonAsync("/v1/threads/chat/questions/respond", request, caller.Token); await peer.Entered.Task.WaitAsync(ct); caller.Cancel(); await Assert.ThrowsAnyAsync<OperationCanceledException>(() => sending);
            var stopping = server.Services.GetRequiredService<CodexMobile.Server.Hosting.ServerLifetime>().StopAsync(ct); Assert.False(stopping.IsCompleted);
            await Assert.ThrowsAsync<IOException>(async () => await CodexMobile.Infrastructure.Persistence.StateLease.AcquireAsync(state, 17900, ct));
            peer.Release.TrySetResult(); await stopping; await server.DisposeAsync();
            var source = new AnswerFixtureSource(); await using var reopened = new ServerFixture { OverrideSource = source, StateDirectory = state }; using var next = reopened.CreateClient(); next.DefaultRequestHeaders.Authorization = new("Bearer", session.AccessToken);
            using var replay = await next.PostAsJsonAsync("/v1/threads/chat/questions/respond", request, ct); replay.EnsureSuccessStatusCode(); var result = (await replay.Content.ReadFromJsonAsync<CommandResult>(ApiJson.Wire, ct))!; Assert.Equal(CommandState.Uncertain, result.Status); Assert.Empty(source.Delivered); Assert.Single(peer.Replies); Assert.Empty(peer.Sends);
        }
        finally { peer.Release.TrySetResult(); await server.DisposeAsync(); }
    }
    [Fact(Timeout = 30000)]
    public async Task AnswerHttpKeepsQuestionSourceWithoutWriterExplicitlyUnsupported()
    {
        var ct = TestContext.Current.CancellationToken; await using var peer = new ObservationPeer(); await peer.Start();
        await using var server = new ServerFixture { OverrideSource = peer.Source }; var (phone, _) = await server.Phone(); using var client = phone;
        using var response = await client.PostAsJsonAsync("/v1/threads/chat/questions/respond", new { operationId = Guid.NewGuid().ToString(), questionId = "question", turnId = "turn", answer = "A" }, ct);
        Assert.Equal(HttpStatusCode.NotImplemented, response.StatusCode); Assert.Contains("not_supported", await response.Content.ReadAsStringAsync(ct));
    }
}
