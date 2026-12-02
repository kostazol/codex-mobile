using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using CodexMobile.Contracts;
using CodexMobile.Core;
using CodexMobile.Core.Codex;
using CodexMobile.Core.Commands;
using CodexMobile.Core.Persistence;
using CodexMobile.Infrastructure.Codex;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace CodexMobile.Tests;

public sealed class ChatArchiveTests
{
    private sealed class ArchiveSource : ICodexSource, IChatArchiveSource
    {
        internal bool Supported = true;
        internal string Epoch = "synthetic-archive-source";
        internal ApiFault? ReadinessFailure;
        internal ApiFault? PreDispatchFailure;
        internal bool LoseAcknowledgement;
        internal bool? ArchivedState;
        internal int ReadinessChecks, ArchiveChecks, Dispatches, StateReads;
        internal Action? AfterReadiness;
        internal Func<Task>? DuringDispatch;
        public Capabilities Capabilities => new() { ArchiveThreads = Supported };
        public SourceHealth Health => new("ready", null);
        public Task<string> IdentityAsync(CancellationToken ct) => Task.FromResult(Epoch);
        public async Task EnsureArchiveReadyAsync(string id, CommandContext authority, CancellationToken ct)
        {
            await authority.Admit(); ReadinessChecks++;
            if (ReadinessFailure is not null) throw ReadinessFailure;
            AfterReadiness?.Invoke();
        }
        public async Task ArchiveThreadAsync(string id, CommandContext authority, CancellationToken ct)
        {
            await authority.Admit(); ArchiveChecks++;
            if (PreDispatchFailure is not null) throw PreDispatchFailure;
            Dispatches++; if (DuringDispatch is not null) await DuringDispatch();
            if (LoseAcknowledgement) throw new ApiFault(504, "command_outcome_unknown", "Synthetic lost archive acknowledgement.");
            ArchivedState = true;
        }
        public Task<bool?> IsArchivedAsync(string id, string epoch, CancellationToken ct) { StateReads++; return Task.FromResult(ArchivedState); }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
    private static CommandContext Authority(ArchiveSource source, string scope = "synthetic-device", string? epoch = null)
    {
        epoch ??= source.Epoch;
        void Check() { if (source.Epoch != epoch) throw ApiFault.SourceChanged(); }
        return new(epoch, scope, () => { Check(); return Task.CompletedTask; }, Check);
    }
    private static ArchiveThreadRequest Request() => new(Guid.NewGuid().ToString());
    private static JsonElement Intent(string operation, string thread = "chat", string kind = "archive") =>
        JsonSerializer.SerializeToElement(new { kind, epoch = "synthetic-archive-source", thread, operationId = operation }, ApiJson.Wire);
    [Fact(Timeout = 30000)]
    public async Task ArchiveHttpAndItsReceiptRetainTheExplicitDesktopCompatibilityAction()
    {
        var ct = TestContext.Current.CancellationToken;
        var source = new ArchiveSource { PreDispatchFailure = DesktopCompatibilityFault.ArchiveHandler() };
        await using var server = new ServerFixture { OverrideSource = source }; server.UseRealHttp();
        var (phone, _) = await server.Phone(); using var client = phone; var input = Request();
        for (var attempt = 0; attempt < 2; attempt++)
        {
            using var response = await client.PostAsJsonAsync("/v1/threads/chat/archive", input, ApiJson.Wire, ct);
            Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
            using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
            Assert.Equal("desktop_incompatible", body.RootElement.GetProperty("error").GetString());
            Assert.Equal("adapt_pc_server", body.RootElement.GetProperty("requiredAction").GetString());
            source.PreDispatchFailure = null; source.ArchivedState = true;
        }
        Assert.Equal(1, source.ArchiveChecks); Assert.Equal(0, source.Dispatches); Assert.Equal(0, source.StateReads);
        var bytes = await server.Services.GetRequiredService<IPrivateDocuments>().ReadAsync("operations.json", 131072, ct);
        using var journal = JsonDocument.Parse(bytes!);
        Assert.Equal("adapt_pc_server", journal.RootElement.GetProperty("rows").EnumerateObject().Single()
            .Value.GetProperty("failure").GetProperty("requiredAction").GetString());
    }
    [Fact(Timeout = 30000)]
    public async Task ArchiveEndpointIsAdditiveAndUnsupportedSourcesDoNotAdvertiseIt()
    {
        var ct = TestContext.Current.CancellationToken;
        Assert.DoesNotContain("archiveThreads", JsonSerializer.Serialize(new Capabilities(), ApiJson.Wire), StringComparison.Ordinal);
        await using var server = new ServerFixture(); server.UseRealHttp(); var (phone, session) = await server.Phone(); using var client = phone;
        Assert.False(session.Capabilities.ArchiveThreads);
        using var response = await client.PostAsJsonAsync("/v1/threads/chat/archive", new ArchiveThreadRequest(Guid.NewGuid().ToString()), ApiJson.Wire, ct);
        Assert.Equal(HttpStatusCode.NotImplemented, response.StatusCode);
        Assert.Null(await server.Services.GetRequiredService<IPrivateDocuments>().ReadAsync("operations.json", 131072, ct));
    }
    [Theory(Timeout = 30000)]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("{}")]
    [InlineData("{\"operationId\":null}")]
    [InlineData("{\"operationId\":12}")]
    [InlineData("{\"operationId\":\"invalid\"}")]
    [InlineData("{\"operationId\":\"11111111-1111-1111-1111-111111111111\",\"extra\":true}")]
    [InlineData("{\"operationId\":\"11111111-1111-1111-1111-111111111111\",\"operationId\":\"11111111-1111-1111-1111-111111111111\"}")]
    [InlineData("{\"operationId\":\"11111111-1111-1111-1111-111111111111\",\"operationId\":\"22222222-2222-2222-2222-222222222222\"}")]
    [InlineData("{\"OperationId\":\"11111111-1111-1111-1111-111111111111\"}")]
    public async Task ArchiveHttpRejectsNonExactBodiesBeforeReadinessOrJournalReservation(string raw)
    {
        var ct = TestContext.Current.CancellationToken; var source = new ArchiveSource();
        await using var server = new ServerFixture { OverrideSource = source }; server.UseRealHttp(); var (phone, _) = await server.Phone(); using var client = phone;
        using var response = await client.PostAsync("/v1/threads/chat/archive", new StringContent(raw, Encoding.UTF8, "application/json"), ct);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode); Assert.Equal(0, source.ReadinessChecks); Assert.Equal(0, source.Dispatches);
        Assert.Null(await server.Services.GetRequiredService<IPrivateDocuments>().ReadAsync("operations.json", 131072, ct));
    }
    [Fact(Timeout = 30000)]
    public async Task ArchiveHttpRequiresDeviceAuthorityAndAValidExactThreadId()
    {
        var ct = TestContext.Current.CancellationToken; var source = new ArchiveSource();
        await using var server = new ServerFixture { OverrideSource = source }; server.UseRealHttp(); using var anonymous = server.CreateClient();
        using var unauthenticated = await anonymous.PostAsJsonAsync("/v1/threads/chat/archive", Request(), ApiJson.Wire, ct);
        Assert.Equal(HttpStatusCode.Unauthorized, unauthenticated.StatusCode);
        var (phone, _) = await server.Phone(); using var client = phone;
        using var invalid = await client.PostAsJsonAsync("/v1/threads/invalid.id/archive", Request(), ApiJson.Wire, ct);
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode); Assert.Equal(0, source.ReadinessChecks); Assert.Equal(0, source.Dispatches);
    }
    [Fact(Timeout = 30000)]
    public async Task ArchiveHttpReturnsItsDedicatedContractAndPreservesAcceptedReceiptsAcrossRestart()
    {
        var ct = TestContext.Current.CancellationToken; using var directory = new TestDirectory(); var state = Path.Combine(directory.Root, "state");
        var source = new ArchiveSource(); var input = Request(); DeviceSession saved; string accepted;
        await using (var server = new ServerFixture { OverrideSource = source, StateDirectory = state })
        {
            server.UseRealHttp(); var (phone, session) = await server.Phone(); saved = session; using var client = phone;
            Assert.True(session.Capabilities.ArchiveThreads);
            using var first = await client.PostAsJsonAsync("/v1/threads/chat/archive", input, ApiJson.Wire, ct); first.EnsureSuccessStatusCode(); accepted = await first.Content.ReadAsStringAsync(ct);
            using var result = JsonDocument.Parse(accepted); Assert.Equal(4, result.RootElement.EnumerateObject().Count());
            Assert.Equal(input.OperationId, result.RootElement.GetProperty("operationId").GetString()); Assert.Equal("accepted", result.RootElement.GetProperty("status").GetString());
            Assert.Equal("chat", result.RootElement.GetProperty("threadId").GetString()); Assert.True(result.RootElement.GetProperty("archived").GetBoolean()); Assert.False(result.RootElement.TryGetProperty("action", out _));
            using var replay = await client.PostAsJsonAsync("/v1/threads/chat/archive", input, ApiJson.Wire, ct); replay.EnsureSuccessStatusCode(); Assert.Equal(accepted, await replay.Content.ReadAsStringAsync(ct));
            Assert.Equal(1, source.ReadinessChecks); Assert.Equal(1, source.Dispatches); Assert.Equal(0, source.StateReads);
            var bytes = await server.Services.GetRequiredService<IPrivateDocuments>().ReadAsync("operations.json", 131072, ct); using var journal = JsonDocument.Parse(bytes!);
            Assert.Equal("settings", journal.RootElement.GetProperty("rows").EnumerateObject().Single().Value.GetProperty("result").GetProperty("action").GetString());
        }
        var next = new ArchiveSource { ReadinessFailure = new ApiFault(409, "archive_busy", "Synthetic busy chat.") };
        await using var reopened = new ServerFixture { OverrideSource = next, StateDirectory = state }; reopened.UseRealHttp(); using var restored = reopened.CreateClient(); restored.DefaultRequestHeaders.Authorization = new("Bearer", saved.AccessToken);
        using var again = await restored.PostAsJsonAsync("/v1/threads/chat/archive", input, ApiJson.Wire, ct); again.EnsureSuccessStatusCode(); Assert.Equal(accepted, await again.Content.ReadAsStringAsync(ct));
        Assert.Equal(0, next.ReadinessChecks); Assert.Equal(0, next.Dispatches); Assert.Equal(0, next.StateReads);
    }
    [Theory]
    [InlineData(false)]
    [InlineData(null)]
    public async Task UnknownArchiveAcknowledgementNeverReplaysAndOnlyPositiveReadbackSettles(bool? initialState)
    {
        var ct = TestContext.Current.CancellationToken; var documents = new MemoryDocuments(); var archive = new MemoryArchive(); var input = Request();
        var source = new ArchiveSource { LoseAcknowledgement = true, ArchivedState = initialState };
        await using (var journal = new CommandJournal(documents, archive))
        {
            var command = new ChatArchive(source, journal); var context = Authority(source);
            var first = await command.ArchiveAsync("chat", input, context, ct); Assert.Equal(CommandState.Uncertain, first.Status); Assert.Null(first.Archived);
            var again = await command.ArchiveAsync("chat", input, context, ct); Assert.Equal(first, again); Assert.Equal(1, source.ReadinessChecks); Assert.Equal(1, source.Dispatches);
        }
        var resumed = new ArchiveSource { ArchivedState = true, ReadinessFailure = new ApiFault(409, "archive_busy", "Must not prepare an existing uncertain intent.") };
        await using var reopened = new CommandJournal(documents, archive); var recovery = new ChatArchive(resumed, reopened);
        var settled = await recovery.ArchiveAsync("chat", input, Authority(resumed), ct); Assert.Equal(CommandState.Accepted, settled.Status); Assert.True(settled.Archived);
        Assert.Equal(0, resumed.ReadinessChecks); Assert.Equal(0, resumed.Dispatches); Assert.Equal(1, resumed.StateReads);
        Assert.Equal(settled, await recovery.ArchiveAsync("chat", input, Authority(resumed), ct)); Assert.Equal(1, resumed.StateReads);
    }
    [Fact(Timeout = 30000)]
    public async Task ArchiveHttpExposesUncertainStateUntilAffirmativeReadbackWithoutDispatchingAgain()
    {
        var ct = TestContext.Current.CancellationToken; var source = new ArchiveSource { LoseAcknowledgement = true }; var input = Request();
        await using var server = new ServerFixture { OverrideSource = source }; server.UseRealHttp(); var (phone, _) = await server.Phone(); using var client = phone;
        using var first = await client.PostAsJsonAsync("/v1/threads/chat/archive", input, ApiJson.Wire, ct); first.EnsureSuccessStatusCode();
        using (var unknown = JsonDocument.Parse(await first.Content.ReadAsByteArrayAsync(ct)))
        {
            Assert.Equal("uncertain", unknown.RootElement.GetProperty("status").GetString()); Assert.Equal(JsonValueKind.Null, unknown.RootElement.GetProperty("archived").ValueKind);
        }
        source.ArchivedState = true; source.ReadinessFailure = new ApiFault(409, "archive_busy", "Existing uncertain intent must not run preflight again.");
        using var second = await client.PostAsJsonAsync("/v1/threads/chat/archive", input, ApiJson.Wire, ct); second.EnsureSuccessStatusCode();
        using var accepted = JsonDocument.Parse(await second.Content.ReadAsByteArrayAsync(ct)); Assert.Equal("accepted", accepted.RootElement.GetProperty("status").GetString()); Assert.True(accepted.RootElement.GetProperty("archived").GetBoolean());
        Assert.Equal(1, source.ReadinessChecks); Assert.Equal(1, source.Dispatches);
    }
    [Fact]
    public async Task AVerifiedArchiveCanSettleItsLostAcknowledgementWithoutAnotherDispatch()
    {
        var ct = TestContext.Current.CancellationToken; var source = new ArchiveSource { LoseAcknowledgement = true, ArchivedState = true };
        await using var journal = new CommandJournal(new MemoryDocuments(), new MemoryArchive()); var archive = new ChatArchive(source, journal);
        var result = await archive.ArchiveAsync("chat", Request(), Authority(source), ct);
        Assert.Equal(CommandState.Accepted, result.Status); Assert.True(result.Archived); Assert.Equal(1, source.Dispatches); Assert.Equal(1, source.StateReads);
    }
    [Theory]
    [InlineData("archive_busy", 409)]
    [InlineData("archive_release_pending", 409)]
    [InlineData("archive_unavailable", 409)]
    [InlineData("archive_state_unavailable", 503)]
    public async Task InitialReadinessRefusalsLeaveNoStickyReservation(string code, int status)
    {
        var ct = TestContext.Current.CancellationToken; var documents = new MemoryDocuments(); var source = new ArchiveSource { ReadinessFailure = new ApiFault(status, code, "Synthetic readiness refusal.", true) };
        await using var journal = new CommandJournal(documents, new MemoryArchive()); var archive = new ChatArchive(source, journal); var input = Request(); var context = Authority(source);
        Assert.Equal(code, (await Assert.ThrowsAsync<ApiFault>(() => archive.ArchiveAsync("chat", input, context, ct))).Code); Assert.Empty(documents.Data); Assert.Equal(0, source.Dispatches);
        source.ReadinessFailure = null;
        Assert.Equal(CommandState.Accepted, (await archive.ArchiveAsync("chat", input, context, ct)).Status); Assert.Equal(2, source.ReadinessChecks); Assert.Equal(1, source.Dispatches);
    }
    [Fact]
    public async Task PreDispatchRecheckRefusalCannotBePromotedByAnotherActorsArchive()
    {
        var ct = TestContext.Current.CancellationToken; var documents = new MemoryDocuments(); var source = new ArchiveSource { PreDispatchFailure = new ApiFault(409, "archive_busy", "Synthetic state changed before dispatch.") };
        await using var journal = new CommandJournal(documents, new MemoryArchive()); var command = new ChatArchive(source, journal); var input = Request(); var context = Authority(source);
        Assert.Equal("archive_busy", (await Assert.ThrowsAsync<ApiFault>(() => command.ArchiveAsync("chat", input, context, ct))).Code);
        source.PreDispatchFailure = null; source.ArchivedState = true;
        Assert.Equal("archive_busy", (await Assert.ThrowsAsync<ApiFault>(() => command.ArchiveAsync("chat", input, context, ct))).Code);
        Assert.Equal(1, source.ReadinessChecks); Assert.Equal(1, source.ArchiveChecks); Assert.Equal(0, source.Dispatches); Assert.Equal(0, source.StateReads);
    }
    [Fact]
    public async Task ConcurrentArchiveRetriesShareTheReservedOwnerAction()
    {
        var ct = TestContext.Current.CancellationToken; var documents = new MemoryDocuments(); var source = new ArchiveSource(); var input = Request();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        source.DuringDispatch = async () => { entered.SetResult(); await release.Task.WaitAsync(ct); };
        await using var journal = new CommandJournal(documents, new MemoryArchive()); var command = new ChatArchive(source, journal); var authority = Authority(source);
        var first = command.ArchiveAsync("chat", input, authority, ct); await entered.Task.WaitAsync(ct);
        using (var saved = JsonDocument.Parse(documents.Data["operations.json"])) Assert.Equal("uncertain", saved.RootElement.GetProperty("rows").EnumerateObject().Single().Value.GetProperty("result").GetProperty("status").GetString());
        var second = command.ArchiveAsync("chat", input, authority, ct); Assert.False(second.IsCompleted); release.SetResult();
        Assert.Equal(CommandState.Accepted, (await first).Status); Assert.Equal(await first, await second); Assert.Equal(1, source.ReadinessChecks); Assert.Equal(1, source.Dispatches);
    }
    [Fact]
    public async Task SourceChangeDuringReadinessPreventsReservationAndDispatch()
    {
        var ct = TestContext.Current.CancellationToken; var documents = new MemoryDocuments(); var source = new ArchiveSource(); var authority = Authority(source);
        source.AfterReadiness = () => source.Epoch = "different-source";
        await using var journal = new CommandJournal(documents, new MemoryArchive()); var command = new ChatArchive(source, journal);
        Assert.Equal("source_changed", (await Assert.ThrowsAsync<ApiFault>(() => command.ArchiveAsync("chat", Request(), authority, ct))).Code); Assert.Empty(documents.Data); Assert.Equal(0, source.Dispatches);
    }
    [Fact]
    public async Task ArchiveOperationIdsCannotBorrowAnotherThreadOrRenameIntent()
    {
        var ct = TestContext.Current.CancellationToken; var source = new ArchiveSource(); var input = Request();
        await using var journal = new CommandJournal(new MemoryDocuments(), new MemoryArchive()); var command = new ChatArchive(source, journal); var authority = Authority(source);
        await command.ArchiveAsync("chat", input, authority, ct);
        Assert.Equal("operation_conflict", (await Assert.ThrowsAsync<ApiFault>(() => command.ArchiveAsync("other", input, authority, ct))).Code); Assert.Equal(1, source.Dispatches);
        Assert.Equal("operation_conflict", (await Assert.ThrowsAsync<ApiFault>(() => journal.ConfirmArchiveAsync(authority.Scope, input.OperationId, Intent(input.OperationId, kind: "rename"), authority.Admit, ct))).Code);
    }
    [Theory]
    [InlineData("known-refusal")]
    [InlineData("wrong-action")]
    [InlineData("wrong-scope")]
    [InlineData("wrong-thread")]
    [InlineData("running")]
    public async Task ArchiveConfirmationRejectsUnrelatedRefusedOrStillRunningReceipts(string scenario)
    {
        var ct = TestContext.Current.CancellationToken; var input = Request(); var payload = Intent(input.OperationId); var documents = new MemoryDocuments();
        await using var journal = new CommandJournal(documents, new MemoryArchive()); var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        async Task<CommandEffect> Work()
        {
            if (scenario == "running") { started.SetResult(); await release.Task.WaitAsync(ct); return new(CommandAction.Settings); }
            if (scenario == "known-refusal") throw new ApiFault(409, "archive_busy", "Synthetic known refusal.");
            throw new ApiFault(504, "command_outcome_unknown", "Synthetic lost acknowledgement.");
        }
        var pending = journal.ExecuteAsync("device", input.OperationId, payload, scenario == "wrong-action" ? CommandAction.Send : CommandAction.Settings, Work, cancellationToken: ct);
        if (scenario == "running") await started.Task.WaitAsync(ct);
        else if (scenario == "known-refusal") await Assert.ThrowsAsync<ApiFault>(() => pending);
        else Assert.Equal(CommandState.Uncertain, (await pending).Status);
        var before = documents.Data["operations.json"].ToArray();
        try
        {
            var failure = await Assert.ThrowsAsync<ApiFault>(() => journal.ConfirmArchiveAsync(scenario == "wrong-scope" ? "another-device" : "device", input.OperationId, scenario == "wrong-thread" ? Intent(input.OperationId, "other") : payload, () => Task.CompletedTask, ct));
            Assert.Equal("operation_conflict", failure.Code); Assert.Equal(before, documents.Data["operations.json"]);
        }
        finally { if (scenario == "running") { release.SetResult(); await pending; } }
    }
}
