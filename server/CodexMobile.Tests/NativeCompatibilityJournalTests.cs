using System.Text.Json;
using System.Text.Json.Nodes;
using CodexMobile.Contracts;
using CodexMobile.Core;
using CodexMobile.Core.Commands;
using Xunit;

namespace CodexMobile.Tests;

public sealed class NativeCompatibilityJournalTests
{
    private static JsonElement Payload() => JsonSerializer.SerializeToElement(new { text = "Synthetic compatibility request" }, ApiJson.Wire);

    [Fact]
    public async Task KnownCompatibilityRefusalKeepsItsActionOnExactRetryAndJournalReopen()
    {
        var documents = new MemoryDocuments(); var archive = new MemoryArchive(); var operation = Guid.NewGuid().ToString();
        var ct = TestContext.Current.CancellationToken; var calls = 0;
        Task<CommandEffect> Refuse()
        {
            calls++;
            throw new ApiFault(422, "command_rejected", "The PC server adapter needs an update.", true) { RequiredAction = "adapt_pc_server" };
        }
        await using (var journal = new CommandJournal(documents, archive))
        {
            var first = await Assert.ThrowsAsync<ApiFault>(() => journal.ExecuteAsync("synthetic-device", operation, Payload(), CommandAction.Queue, Refuse, cancellationToken: ct));
            Assert.Equal("adapt_pc_server", first.RequiredAction); Assert.Equal("adapt_pc_server", first.Body.RequiredAction);
            var replay = await Assert.ThrowsAsync<ApiFault>(() => journal.ExecuteAsync("synthetic-device", operation, Payload(), CommandAction.Queue, Refuse, cancellationToken: ct));
            Assert.Equal(422, replay.Status); Assert.Equal("command_rejected", replay.Code); Assert.True(replay.Retryable);
            Assert.Equal("adapt_pc_server", replay.Body.RequiredAction); Assert.Equal(1, calls);
        }
        var saved = documents.Data["operations.json"].ToArray();
        await using var reopened = new CommandJournal(documents, archive);
        var restored = await Assert.ThrowsAsync<ApiFault>(() => reopened.ExecuteAsync("synthetic-device", operation, Payload(), CommandAction.Queue, Refuse, cancellationToken: ct));
        Assert.Equal("adapt_pc_server", restored.RequiredAction); Assert.Equal(422, restored.Status);
        Assert.Equal(1, calls); Assert.Equal(saved, documents.Data["operations.json"]);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LegacyFailureWithoutActionNeedsNoMigrationOrRedispatch(bool hasRetryable)
    {
        var documents = new MemoryDocuments(); var archive = new MemoryArchive(); var operation = Guid.NewGuid().ToString();
        var ct = TestContext.Current.CancellationToken; var calls = 0;
        Task<CommandEffect> Refuse()
        {
            calls++;
            throw new ApiFault(422, "command_rejected", "Synthetic known refusal.", hasRetryable);
        }
        await using (var journal = new CommandJournal(documents, archive))
            await Assert.ThrowsAsync<ApiFault>(() => journal.ExecuteAsync("synthetic-device", operation, Payload(), CommandAction.Queue, Refuse, cancellationToken: ct));
        var file = JsonNode.Parse(documents.Data["operations.json"])!.AsObject();
        var stored = Assert.Single(file["rows"]!.AsObject()).Value!["failure"]!.AsObject();
        stored.Remove("requiredAction");
        if (!hasRetryable) stored.Remove("retryable");
        Assert.Equal(hasRetryable ? 4 : 3, stored.Count);
        documents.Data["operations.json"] = JsonSerializer.SerializeToUtf8Bytes(file, ApiJson.Wire);
        var saved = documents.Data["operations.json"].ToArray();
        await using var reopened = new CommandJournal(documents, archive);
        var restored = await Assert.ThrowsAsync<ApiFault>(() => reopened.ExecuteAsync("synthetic-device", operation, Payload(), CommandAction.Queue, Refuse, cancellationToken: ct));
        Assert.Equal(422, restored.Status); Assert.Equal("command_rejected", restored.Code); Assert.Equal(hasRetryable, restored.Retryable);
        Assert.Null(restored.RequiredAction); Assert.Null(restored.Body.RequiredAction);
        Assert.DoesNotContain("requiredAction", JsonSerializer.Serialize(restored.Body, ApiJson.Wire), StringComparison.Ordinal);
        Assert.Equal(1, calls); Assert.Equal(saved, documents.Data["operations.json"]);
    }

    [Fact]
    public async Task AmbiguousDeliveryDoesNotAcquireCompatibilityMetadataOrReplay()
    {
        var documents = new MemoryDocuments(); var archive = new MemoryArchive(); var operation = Guid.NewGuid().ToString();
        var ct = TestContext.Current.CancellationToken; var calls = 0;
        Task<CommandEffect> Unknown()
        {
            calls++;
            throw new ApiFault(504, "command_outcome_unknown", "Synthetic lost acknowledgement.")
            { OwnerDiagnostic = "owner_transport", RequiredAction = "adapt_pc_server" };
        }
        await using (var journal = new CommandJournal(documents, archive))
        {
            Assert.Equal(CommandState.Uncertain, (await journal.ExecuteAsync("synthetic-device", operation, Payload(), CommandAction.Queue, Unknown, cancellationToken: ct)).Status);
            Assert.Equal(CommandState.Uncertain, (await journal.ExecuteAsync("synthetic-device", operation, Payload(), CommandAction.Queue, Unknown, cancellationToken: ct)).Status);
            Assert.Equal(1, calls);
        }
        await using var reopened = new CommandJournal(documents, archive);
        Assert.Equal(CommandState.Uncertain, (await reopened.ExecuteAsync("synthetic-device", operation, Payload(), CommandAction.Queue, Unknown, cancellationToken: ct)).Status);
        Assert.Equal(1, calls);
        Assert.DoesNotContain("requiredAction", System.Text.Encoding.UTF8.GetString(documents.Data["operations.json"]), StringComparison.Ordinal);
    }
}
