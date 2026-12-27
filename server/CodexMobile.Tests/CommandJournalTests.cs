using System.Text.Json;
using CodexMobile.Contracts;
using CodexMobile.Core;
using CodexMobile.Core.Commands;
using CodexMobile.Core.Persistence;
using CodexMobile.Infrastructure.Persistence;
using Xunit;

namespace CodexMobile.Tests;

internal sealed class MemoryArchive : IReceiptArchive
{
    public Dictionary<string, JsonElement> Rows { get; } = new(StringComparer.Ordinal);
    public bool Exists { get; set; }
    public bool Refuse { get; set; }
    public Task VerifyAsync(CancellationToken cancellationToken = default)
    { if (!Exists || Refuse) throw new IOException("Synthetic archive refusal."); return Task.CompletedTask; }
    public async Task<JsonElement?> GetAsync(string key, CancellationToken cancellationToken = default)
    { await VerifyAsync(cancellationToken); return Rows.TryGetValue(key, out var row) ? row.Clone() : null; }
    public Task PutAsync(IReadOnlyDictionary<string, JsonElement> rows, bool required, CancellationToken cancellationToken = default)
    {
        if (Refuse || required && !Exists) throw new IOException("Synthetic archive refusal.");
        foreach (var row in rows) Rows[row.Key] = row.Value.Clone(); Exists = true; return Task.CompletedTask;
    }
    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}

public sealed class CommandJournalTests
{
    private static JsonElement Payload(int value = 1) => JsonSerializer.SerializeToElement(new { text = "Synthetic durable request", value }, ApiJson.Wire);
    private static string Operation() => Guid.NewGuid().ToString();
    private static Task<CommandEffect> Sent() => Task.FromResult(new CommandEffect(CommandAction.Send));

    [Fact]
    public async Task MessageReadbackRequiresACommittedSourceBoundReceiptAcrossReopen()
    {
        var ct = TestContext.Current.CancellationToken;
        var documents = new MemoryDocuments();
        var archive = new MemoryArchive();
        await using var journal = new CommandJournal(documents, archive);
        var legacy = Operation();
        var accepted = Operation();
        var unknown = Operation();
        var unsaved = Operation();
        await journal.ExecuteAsync("device", legacy, Payload(), CommandAction.Send, Sent, cancellationToken: ct);
        await journal.ExecuteAsync("device", accepted, Payload(), CommandAction.Send, Sent, cancellationToken: ct, messageSourceEpoch: "original");
        await journal.ExecuteAsync("device", unknown, Payload(), CommandAction.Send,
            () => throw new ApiFault(504, "command_outcome_unknown", "Synthetic acknowledgement loss."), cancellationToken: ct, messageSourceEpoch: "original");
        Task<CommandEffect> Uncommitted() { documents.RefuseWrites = true; return Sent(); }
        await Assert.ThrowsAsync<ApiFault>(() => journal.ExecuteAsync("device", unsaved, Payload(), CommandAction.Send,
            Uncommitted, cancellationToken: ct, messageSourceEpoch: "original"));
        documents.RefuseWrites = false;
        Assert.Null(await journal.ReadMessageReceiptAsync("device", "original", unsaved, Payload(), ct));

        await using var reopened = new CommandJournal(documents, archive);
        Assert.Null(await reopened.ReadMessageReceiptAsync("device", "original", legacy, Payload(), ct));
        Assert.Null(await reopened.ReadMessageReceiptAsync("device", "original", unknown, Payload(), ct));
        Assert.Null(await reopened.ReadMessageReceiptAsync("device", "original", unsaved, Payload(), ct));
        Assert.Null(await reopened.ReadMessageReceiptAsync("device", "different-source", accepted, Payload(), ct));
        Assert.Equal(new CommandResult(accepted, CommandState.Accepted, CommandAction.Send),
            await reopened.ReadMessageReceiptAsync("device", "original", accepted, Payload(), ct));
    }

    [Fact]
    public async Task EditReceiptsSurviveRestartAndDoNotBlockAnUnrelatedCommand()
    {
        var ct = TestContext.Current.CancellationToken;
        var documents = new MemoryDocuments();
        var archive = new MemoryArchive();
        var accepted = Operation();
        var uncertain = Operation();
        const string scope = "source:edit-message";

        await using (var journal = new CommandJournal(documents, archive))
        {
            await journal.ExecuteAsync(scope, accepted, Payload(), CommandAction.EditMessage,
                () => Task.FromResult(new CommandEffect(CommandAction.EditMessage)), cancellationToken: ct);
            await journal.ExecuteAsync(scope, uncertain, Payload(), CommandAction.EditMessage,
                () => throw new ApiFault(504, "command_outcome_unknown", "Synthetic acknowledgement loss."), cancellationToken: ct);
        }

        await using var reopened = new CommandJournal(documents, archive);
        var unexpectedDispatches = 0;
        Task<CommandEffect> Replay()
        {
            unexpectedDispatches++;
            return Task.FromResult(new CommandEffect(CommandAction.Settings));
        }

        Assert.Equal(new CommandResult(accepted, CommandState.Accepted, CommandAction.Settings),
            await reopened.ExecuteAsync(scope, accepted, Payload(), CommandAction.Settings, Replay, cancellationToken: ct));
        Assert.Equal(new CommandResult(uncertain, CommandState.Uncertain, CommandAction.Settings),
            await reopened.ExecuteAsync(scope, uncertain, Payload(), CommandAction.Settings, Replay, cancellationToken: ct));
        Assert.Equal(0, unexpectedDispatches);
        Assert.Equal(CommandState.Accepted,
            (await reopened.ExecuteAsync("device", Operation(), Payload(), CommandAction.Send, Sent, cancellationToken: ct)).Status);
        using var snapshot = JsonDocument.Parse((await documents.ReadAsync("operations.json", 1024 * 1024, ct))!);
        var rows = snapshot.RootElement.GetProperty("rows");
        foreach (var operation in new[] { accepted, uncertain })
            Assert.Equal("settings", rows.GetProperty(LegacyJson.Key(scope, operation)).GetProperty("result").GetProperty("action").GetString());
    }

    [Fact]
    public async Task ReservationMustCommitBeforeDispatchAndConcurrentRetriesCoalesce()
    {
        var documents = new MemoryDocuments { RefuseWrites = true }; var archive = new MemoryArchive();
        await using var journal = new CommandJournal(documents, archive); var operation = Operation(); var ct = TestContext.Current.CancellationToken; var calls = 0;
        var allow = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        async Task<CommandEffect> Work() { Interlocked.Increment(ref calls); await allow.Task.WaitAsync(ct); return new(CommandAction.Send); }
        var refused = await Assert.ThrowsAsync<ApiFault>(() => journal.ExecuteAsync("device", operation, Payload(), CommandAction.Send, Work, cancellationToken: ct));
        Assert.Equal("operation_storage_unavailable", refused.Code); Assert.Equal(0, calls); Assert.Empty(documents.Data);
        documents.RefuseWrites = false;
        var first = journal.ExecuteAsync("device", operation, Payload(), CommandAction.Send, Work, cancellationToken: ct);
        var second = journal.ExecuteAsync("device", operation, Payload(), CommandAction.Send, Work, cancellationToken: ct);
        Assert.Equal(1, calls); Assert.False(second.IsCompleted); allow.SetResult();
        Assert.Equal(CommandState.Accepted, (await first).Status); Assert.Equal(CommandState.Accepted, (await second).Status); Assert.Equal(1, calls);
        await using var reopened = new CommandJournal(documents, archive);
        Assert.Equal(CommandState.Accepted, (await reopened.ExecuteAsync("device", operation, Payload(), CommandAction.Send, Work, cancellationToken: ct)).Status); Assert.Equal(1, calls);
    }

    [Fact]
    public async Task UnsavedCompletionRetriesPersistenceOnlyAndCannotLeakThroughAnotherSnapshot()
    {
        var documents = new MemoryDocuments(); var archive = new MemoryArchive(); var operation = Operation(); var ct = TestContext.Current.CancellationToken; var calls = 0;
        await using var journal = new CommandJournal(documents, archive);
        Task<CommandEffect> Work() { calls++; documents.RefuseWrites = true; return Sent(); }
        await Assert.ThrowsAsync<ApiFault>(() => journal.ExecuteAsync("device", operation, Payload(), CommandAction.Send, Work, cancellationToken: ct));
        await Assert.ThrowsAsync<ApiFault>(() => journal.ExecuteAsync("device", operation, Payload(), CommandAction.Send, Work, cancellationToken: ct));
        Assert.Equal(1, calls); documents.RefuseWrites = false;
        await journal.ExecuteAsync("device", Operation(), Payload(2), CommandAction.Send, Sent, cancellationToken: ct);
        using (var disk = JsonDocument.Parse(documents.Data["operations.json"]))
            Assert.Equal("uncertain", disk.RootElement.GetProperty("rows").GetProperty(LegacyJson.Key("device", operation)).GetProperty("result").GetProperty("status").GetString());
        await using var restartedBeforeSettlement = new CommandJournal(new MemoryDocuments { Data = { ["operations.json"] = documents.Data["operations.json"].ToArray() } }, archive);
        Assert.Equal(CommandState.Uncertain, (await restartedBeforeSettlement.ExecuteAsync("device", operation, Payload(), CommandAction.Send, Work, cancellationToken: ct)).Status); Assert.Equal(1, calls);
        Assert.Equal(CommandState.Accepted, (await journal.ExecuteAsync("device", operation, Payload(), CommandAction.Send, Work, cancellationToken: ct)).Status); Assert.Equal(1, calls);
    }

    [Fact]
    public async Task UnknownOutcomeNeverReexecutesAndChangedPayloadOrDeviceCannotBorrowItsReceipt()
    {
        var documents = new MemoryDocuments(); var archive = new MemoryArchive(); var operation = Operation(); var calls = 0; var ct = TestContext.Current.CancellationToken;
        Task<CommandEffect> Unknown() { calls++; throw new ApiFault(504, "command_outcome_unknown", "Synthetic lost acknowledgement.") { OwnerDiagnostic = "owner_transport" }; }
        await using var journal = new CommandJournal(documents, archive);
        Assert.Equal(CommandState.Uncertain, (await journal.ExecuteAsync("device", operation, Payload(), CommandAction.Queue, Unknown, cancellationToken: ct)).Status);
        await using var restarted = new CommandJournal(documents, archive);
        Assert.Equal(CommandState.Uncertain, (await restarted.ExecuteAsync("device", operation, Payload(), CommandAction.Queue, Unknown, cancellationToken: ct)).Status); Assert.Equal(1, calls);
        Assert.Equal("operation_conflict", (await Assert.ThrowsAsync<ApiFault>(() => restarted.ExecuteAsync("device", operation, Payload(9), CommandAction.Queue, Unknown, cancellationToken: ct))).Code);
        Assert.Equal(CommandState.Accepted, (await restarted.ExecuteAsync("other-device", operation, Payload(), CommandAction.Send, Sent, cancellationToken: ct)).Status);
        Assert.True(await restarted.ReconcileQueueAsync("device", operation, Payload(), ct));
        Assert.Equal(CommandState.Accepted, (await restarted.ExecuteAsync("device", operation, Payload(), CommandAction.Queue, Unknown, cancellationToken: ct)).Status); Assert.Equal(1, calls);
    }

    [Fact]
    public async Task KnownRefusalBecomesCleanupProofOnlyAfterItsSettlementCommits()
    {
        var documents = new MemoryDocuments(); var archive = new MemoryArchive(); var operation = Operation(); var ct = TestContext.Current.CancellationToken; var calls = 0;
        await using var journal = new CommandJournal(documents, archive);
        Task<CommandEffect> Refusal() { calls++; documents.RefuseWrites = true; throw new ApiFault(422, "command_rejected", "Synthetic owner refusal."); }
        Assert.Equal("operation_storage_unavailable", (await Assert.ThrowsAsync<ApiFault>(() => journal.ExecuteAsync("device", operation, Payload(), CommandAction.Send, Refusal, cancellationToken: ct))).Code);
        Assert.False(await journal.IsRefusedAsync("device", operation, LegacyJson.Revision(Payload()), ct));
        documents.RefuseWrites = false;
        Assert.Equal("command_rejected", (await Assert.ThrowsAsync<ApiFault>(() => journal.ExecuteAsync("device", operation, Payload(), CommandAction.Send, Refusal, cancellationToken: ct))).Code);
        Assert.True(await journal.IsRefusedAsync("device", operation, LegacyJson.Revision(Payload()), ct)); Assert.Equal(1, calls);
        Assert.False(await journal.IsRefusedAsync("device", operation, LegacyJson.Revision(Payload(99)), ct));
    }

    [Fact]
    public async Task PreDispatchTurnRetryCanRetryPreparationButDispatchedUncertaintyCannot()
    {
        var documents = new MemoryDocuments(); var archive = new MemoryArchive(); var operation = Operation(); var ct = TestContext.Current.CancellationToken;
        await using var journal = new CommandJournal(documents, archive);
        Task<CommandEffect> Preparation() => throw PreDispatchRetry.From(new ApiFault(503, "source_busy", "Synthetic preparation refusal.", true));
        await Assert.ThrowsAsync<ApiFault>(() => journal.ExecuteAsync("device", operation, Payload(), CommandAction.RetryTurn, Preparation, cancellationToken: ct));
        Assert.Null(await journal.ReplayTurnRetryAsync("device", operation, Payload(), cancellationToken: ct));
        Assert.Equal(CommandState.Accepted, (await journal.ExecuteAsync("device", operation, Payload(), CommandAction.RetryTurn, () => Task.FromResult(new CommandEffect(CommandAction.RetryTurn)), cancellationToken: ct)).Status);
        Assert.Equal(CommandState.Accepted, (await journal.ReplayTurnRetryAsync("device", operation, Payload(), cancellationToken: ct))!.Status);
    }

    [Fact]
    public async Task CallerCancellationDoesNotForgetAnAlreadyAdmittedOwnerAction()
    {
        var documents = new MemoryDocuments(); var archive = new MemoryArchive(); var operation = Operation(); var ct = TestContext.Current.CancellationToken;
        await using var journal = new CommandJournal(documents, archive); using var client = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var completed = new TaskCompletionSource<CommandEffect>(TaskCreationOptions.RunContinuationsAsynchronously); var calls = 0;
        Task<CommandEffect> Work() { calls++; return completed.Task; }
        var first = journal.ExecuteAsync("device", operation, Payload(), CommandAction.Send, Work, cancellationToken: client.Token);
        client.Cancel(); await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);
        var second = journal.ExecuteAsync("device", operation, Payload(), CommandAction.Send, Work, cancellationToken: ct);
        completed.SetResult(new(CommandAction.Send)); Assert.Equal(CommandState.Accepted, (await second).Status); Assert.Equal(1, calls);
    }

    [Fact]
    public async Task UnsavedSettlementOwnsItsThreadSnapshotUntilPersistenceRecovers()
    {
        var documents = new MemoryDocuments(); var archive = new MemoryArchive(); var operation = Operation(); var ct = TestContext.Current.CancellationToken; var calls = 0;
        var extra = new Dictionary<string, JsonElement> { ["futureField"] = JsonSerializer.SerializeToElement("original") };
        var thread = new ThreadSummary("fixture-destination", "Synthetic", 1, "idle", false, null) { Additional = extra };
        Task<CommandEffect> Work() { calls++; documents.RefuseWrites = true; return Task.FromResult(new CommandEffect(CommandAction.Create, thread)); }
        await using var journal = new CommandJournal(documents, archive);
        await Assert.ThrowsAsync<ApiFault>(() => journal.ExecuteAsync("device", operation, Payload(), CommandAction.Create, Work, cancellationToken: ct));
        extra["futureField"] = JsonSerializer.SerializeToElement("changed outside the journal"); documents.RefuseWrites = false;
        var result = await journal.ExecuteAsync("device", operation, Payload(), CommandAction.Create, Work, cancellationToken: ct);
        Assert.Equal(1, calls); Assert.Equal("original", result.Thread!.Additional!["futureField"].GetString());
        result.Thread.Additional["futureField"] = JsonSerializer.SerializeToElement("mutated returned result");
        var repeat = await journal.ExecuteAsync("device", operation, Payload(), CommandAction.Create, Work, cancellationToken: ct);
        Assert.Equal("original", repeat.Thread!.Additional!["futureField"].GetString());
    }

    [Fact]
    public async Task OpenJournalReaderKeepsItsSnapshotAcrossAtomicReplacement()
    {
        using var directory = new TestDirectory();
        var ct = TestContext.Current.CancellationToken;
        var documents = new PrivateDocuments(directory.Root);
        const string path = "operations.json";
        var original = """{"schema":1,"rows":{}}"""u8.ToArray();
        var replacement = """{"schema":1,"rows":{},"revision":2}"""u8.ToArray();
        await documents.WriteAsync(path, original, ct);

        await documents.WriteAsync("next.json", replacement, ct);
        Task? publish = null;
        var snapshot = await documents.ReadStreamAsync(path, async (stream, token) =>
        {
            publish = NativeFileSystem.PublishAsync(Path.Combine(directory.Root, "next.json"),
                Path.Combine(directory.Root, path), token);
            using var bytes = new MemoryStream();
            await stream.CopyToAsync(bytes, token);
            return bytes.ToArray();
        }, ct);
        Assert.Equal(original, snapshot);
        Assert.NotNull(publish);
        await publish;
        Assert.Equal(replacement, await documents.ReadAsync(path, replacement.Length, ct));
    }

    [Fact]
    public async Task RealArchiveKeepsOldReceiptsAfterHotEvictionAndRejectsChecksumTampering()
    {
        using var directory = new TestDirectory(); var ct = TestContext.Current.CancellationToken;
        var documents = new PrivateDocuments(directory.Root); var operation = Operation();
        await using (var journal = new CommandJournal(documents, new SqliteReceiptArchive(directory.Root, "operations")))
        {
            await journal.ExecuteAsync("device", operation, Payload(), CommandAction.Send, Sent, cancellationToken: ct);
            for (var index = 0; index < 260; index++) await journal.ExecuteAsync("device", Operation(), Payload(index), CommandAction.Send, Sent, cancellationToken: ct);
        }
        using (var disk = JsonDocument.Parse((await documents.ReadAsync("operations.json", 1024 * 1024, ct))!))
        { Assert.Equal(2, disk.RootElement.GetProperty("schema").GetInt32()); Assert.Equal(256, disk.RootElement.GetProperty("rows").EnumerateObject().Count()); }
        await using (var restarted = new CommandJournal(documents, new SqliteReceiptArchive(directory.Root, "operations")))
            Assert.Equal(CommandState.Accepted, (await restarted.ExecuteAsync("device", operation, Payload(), CommandAction.Send, () => throw new InvalidOperationException("Must not dispatch an archived receipt."), cancellationToken: ct)).Status);
        using (var database = new Microsoft.Data.Sqlite.SqliteConnection(new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder { DataSource = Path.Combine(directory.Root, "operations.archive.sqlite"), Pooling = false }.ToString()))
        {
            await database.OpenAsync(ct); using var command = database.CreateCommand(); command.CommandText = "UPDATE receipts SET digest='tampered' WHERE key=$key"; command.Parameters.AddWithValue("$key", LegacyJson.Key("device", operation)); await command.ExecuteNonQueryAsync(ct);
        }
        await using var corrupt = new CommandJournal(documents, new SqliteReceiptArchive(directory.Root, "operations"));
        Assert.Equal("operation_storage_unavailable", (await Assert.ThrowsAsync<ApiFault>(() => corrupt.ExecuteAsync("device", operation, Payload(), CommandAction.Send, Sent, cancellationToken: ct))).Code);
    }

    [Fact]
    public async Task ActiveRowsAndUncommittedReservationsCannotEscapeThroughColdArchival()
    {
        var documents = new MemoryDocuments(); var archive = new MemoryArchive(); var ct = TestContext.Current.CancellationToken;
        await using var journal = new CommandJournal(documents, archive);
        var release = new TaskCompletionSource<CommandEffect>(TaskCreationOptions.RunContinuationsAsynchronously);
        var operations = Enumerable.Range(0, 256).Select(_ => Operation()).ToArray();
        var tasks = operations.Select(operation => journal.ExecuteAsync("device", operation, Payload(), CommandAction.Send, () => release.Task, cancellationToken: ct)).ToArray();
        try
        {
            var fresh = Operation(); documents.RefuseWrites = true; var sent = 0;
            Task<CommandEffect> Work() { sent++; return Sent(); }
            await Assert.ThrowsAsync<ApiFault>(() => journal.ExecuteAsync("device", fresh, Payload(2), CommandAction.Send, Work, cancellationToken: ct));
            Assert.Equal(0, sent); Assert.False(archive.Rows.ContainsKey(LegacyJson.Key("device", fresh)));
            documents.RefuseWrites = false;
            Assert.Equal(CommandState.Accepted, (await journal.ExecuteAsync("device", fresh, Payload(2), CommandAction.Send, Work, cancellationToken: ct)).Status);
            Assert.Equal(1, sent);
            foreach (var operation in operations) Assert.False(archive.Rows.ContainsKey(LegacyJson.Key("device", operation)));
            release.SetResult(new(CommandAction.Send)); await Task.WhenAll(tasks);
            using var snapshot = JsonDocument.Parse(documents.Data["operations.json"]);
            Assert.True(snapshot.RootElement.GetProperty("rows").EnumerateObject().Count() <= 256);
            Assert.Equal(CommandState.Accepted, (await journal.ExecuteAsync("device", fresh, Payload(2), CommandAction.Send, Work, cancellationToken: ct)).Status); Assert.Equal(1, sent);
        }
        finally { release.TrySetResult(new(CommandAction.Send)); await Task.WhenAll(tasks); }
    }

    [Fact]
    public async Task SourceReadbackCanConfirmOnlyTheExactRenameAndShutdownRejectsNewMutations()
    {
        var documents = new MemoryDocuments(); var archive = new MemoryArchive(); var ct = TestContext.Current.CancellationToken; var operation = Operation();
        var intent = JsonSerializer.SerializeToElement(new { kind = "rename", epoch = "account", thread = "fixture", operationId = operation, name = "New name" }, ApiJson.Wire);
        Task<CommandEffect> Unknown() => throw new ApiFault(504, "command_outcome_unknown", "Synthetic acknowledgement loss.");
        var journal = new CommandJournal(documents, archive);
        await journal.ExecuteAsync("device", operation, intent, CommandAction.Settings, Unknown, cancellationToken: ct);
        Assert.Equal("source_changed", (await Assert.ThrowsAsync<ApiFault>(() => journal.ConfirmRenameAsync("device", operation, intent, () => throw ApiFault.SourceChanged(), ct))).Code);
        var wrong = JsonSerializer.SerializeToElement(new { kind = "rename", epoch = "other-account", thread = "fixture", operationId = operation, name = "New name" }, ApiJson.Wire);
        Assert.Equal("operation_conflict", (await Assert.ThrowsAsync<ApiFault>(() => journal.ConfirmRenameAsync("device", operation, wrong, () => Task.CompletedTask, ct))).Code);
        Assert.Equal(CommandState.Accepted, (await journal.ConfirmRenameAsync("device", operation, intent, () => Task.CompletedTask, ct)).Status);
        await journal.DisposeAsync();
        Assert.Equal("operation_storage_unavailable", (await Assert.ThrowsAsync<ApiFault>(() => journal.ReconcileQueueAsync("device", operation, intent, ct))).Code);
        Assert.Equal("operation_storage_unavailable", (await Assert.ThrowsAsync<ApiFault>(() => journal.ConfirmRenameAsync("device", operation, intent, () => Task.CompletedTask, ct))).Code);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AmbiguousReplacementAcknowledgementCannotRepeatAnOwnerAction(bool reservation)
    {
        var documents = new MemoryDocuments { RefuseAfterPublication = reservation }; var archive = new MemoryArchive(); var ct = TestContext.Current.CancellationToken; var operation = Operation(); var calls = 0;
        await using var journal = new CommandJournal(documents, archive);
        Task<CommandEffect> Work() { calls++; documents.RefuseAfterPublication = true; return Sent(); }
        Assert.Equal("operation_storage_unavailable", (await Assert.ThrowsAsync<ApiFault>(() => journal.ExecuteAsync("device", operation, Payload(), CommandAction.Send, Work, cancellationToken: ct))).Code);
        Assert.Equal(reservation ? 0 : 1, calls);
        var copy = new MemoryDocuments(); copy.Data["operations.json"] = documents.Data["operations.json"].ToArray();
        await using var reopened = new CommandJournal(copy, archive);
        Assert.Equal(reservation ? CommandState.Uncertain : CommandState.Accepted, (await reopened.ExecuteAsync("device", operation, Payload(), CommandAction.Send, Work, cancellationToken: ct)).Status);
        Assert.Equal(reservation ? 0 : 1, calls);
        documents.RefuseAfterPublication = false;
        Task<CommandEffect> Recovered() { calls++; return Sent(); }
        Assert.Equal(CommandState.Accepted, (await journal.ExecuteAsync("device", operation, Payload(), CommandAction.Send, Recovered, cancellationToken: ct)).Status); Assert.Equal(1, calls);
    }

    [Fact]
    public async Task CompletedButUnsavedSettlementsStayProtectedUntilEachExactRetryCommits()
    {
        var documents = new MemoryDocuments(); var archive = new MemoryArchive(); var ct = TestContext.Current.CancellationToken;
        await using var journal = new CommandJournal(documents, archive);
        var release = new TaskCompletionSource<CommandEffect>(TaskCreationOptions.RunContinuationsAsynchronously);
        var operations = Enumerable.Range(0, 256).Select(_ => Operation()).ToArray(); var sends = 0;
        Task<CommandEffect> Work() { sends++; return release.Task; }
        var tasks = operations.Select(operation => journal.ExecuteAsync("device", operation, Payload(), CommandAction.Send, Work, cancellationToken: ct)).ToArray();
        try
        {
            documents.RefuseWrites = true; release.SetResult(new(CommandAction.Send));
            foreach (var task in tasks) Assert.Equal("operation_storage_unavailable", (await Assert.ThrowsAsync<ApiFault>(() => task)).Code);
            Assert.Equal(256, sends);
            var fresh = Operation(); var freshSends = 0;
            Task<CommandEffect> Fresh() { freshSends++; return Sent(); }
            await Assert.ThrowsAsync<ApiFault>(() => journal.ExecuteAsync("device", fresh, Payload(99), CommandAction.Send, Fresh, cancellationToken: ct));
            // At this point running is empty. These assertions specifically need
            // settlements protection, not merely active-task protection.
            Assert.Empty(archive.Rows); Assert.Equal(0, freshSends);
            documents.RefuseWrites = false;
            Assert.Equal(CommandState.Accepted, (await journal.ExecuteAsync("device", fresh, Payload(99), CommandAction.Send, Fresh, cancellationToken: ct)).Status);
            Assert.Empty(archive.Rows);
            foreach (var operation in operations)
                Assert.Equal(CommandState.Accepted, (await journal.ExecuteAsync("device", operation, Payload(), CommandAction.Send, Work, cancellationToken: ct)).Status);
            Assert.Equal(256, sends); Assert.Equal(1, freshSends);
            using var snapshot = JsonDocument.Parse(documents.Data["operations.json"]);
            Assert.True(snapshot.RootElement.GetProperty("rows").EnumerateObject().Count() <= 256);
            Assert.Equal(CommandState.Accepted, (await journal.ExecuteAsync("device", fresh, Payload(99), CommandAction.Send, Fresh, cancellationToken: ct)).Status); Assert.Equal(1, freshSends);
        }
        finally
        {
            documents.RefuseWrites = false; release.TrySetResult(new(CommandAction.Send));
            foreach (var task in tasks) try { await task; } catch (ApiFault) { }
        }
    }
}
