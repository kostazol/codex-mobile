using System.Text.Json;
using CodexMobile.Contracts;
using CodexMobile.Core;
using CodexMobile.Core.Authorization;
using CodexMobile.Core.Codex;
using CodexMobile.Core.Commands;
using Xunit;

namespace CodexMobile.Tests;

public sealed class RenameEffectSettlementTests
{
    private sealed class RenameSource : ICodexSource, IChatLifecycleSource
    {
        public string Name = "Original", Epoch = "epoch";
        public int Writes;
        public Func<Task>? BeforeDispatch, AfterConfirmed;
        public Capabilities Capabilities => new() { RenameThreads = true };
        public SourceHealth Health => new("ready", null);
        public Task<string> IdentityAsync(CancellationToken ct) => Task.FromResult(Epoch);
        public async Task RenameThreadAsync(string id, RenameThreadRequest request, CommandContext authority, CancellationToken ct)
        {
            await authority.Admit(); if (BeforeDispatch is not null) await BeforeDispatch(); authority.RequireDispatch();
            Writes++; Name = request.Name;
            // The adapter has acknowledged the mutation and verified its persisted name.
            if (AfterConfirmed is not null) await AfterConfirmed();
        }
        public Task<string> ThreadNameAsync(string id, string epoch, CancellationToken ct) => Task.FromResult(Name);
        public void InvalidateChats(string epoch) { }
        public Task<ThreadSummary> CreateThreadAsync(CreateThreadRequest request, CommandContext authority, CancellationToken ct) => throw new NotSupportedException();
        public Task<ThreadSummary> BranchThreadAsync(string id, BranchRequest request, BranchCheckpoints checkpoints, ThreadSummary? known, CommandContext authority, CancellationToken ct) => throw new NotSupportedException();
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
    private static async Task<DeviceSession> Pair(DeviceAuthorization auth, CancellationToken ct)
    {
        var enrollment = await auth.EnrollmentAsync(cancellationToken: ct);
        return await auth.PairAsync(new(enrollment.Secret, "Synthetic phone", Guid.NewGuid().ToString()), new(1, auth.Identity.ServerId, auth.Identity.AccountEpoch, new()), ct);
    }

    [Theory(Timeout = 30000)]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ConfirmedRenameSurvivesResponseTokenExpiryAndRefreshedExactRetryWithoutAnotherNativeWrite(bool reopenJournal)
    {
        var ct = TestContext.Current.CancellationToken;
        var documents = new MemoryDocuments(); var clock = new TestClock(); var auth = new DeviceAuthorization(documents, clock);
        await auth.InitializeAsync("epoch", ct); var session = await Pair(auth, ct); await using var source = new RenameSource();
        var admission = new CommandAdmission(new SourceBoundary(source, auth), auth);
        source.AfterConfirmed = () => { clock.Now = clock.Now.AddMilliseconds(DeviceAuthorization.AccessLifetimeMs + 1); return Task.CompletedTask; };
        await using var archive = new MemoryArchive(); await using var journal = new CommandJournal(documents, archive);
        await using var branches = new BranchJournal(documents, archive); var chats = new ChatLifecycle(source, journal, branches);
        var raw = JsonSerializer.SerializeToElement(new RenameThreadRequest(Guid.NewGuid().ToString(), "Confirmed name"), ApiJson.Wire);

        var expired = await Assert.ThrowsAsync<ApiFault>(() => chats.RenameAsync("chat", raw, admission.Capture("epoch", session.DeviceId, session.AccessToken), ct));
        Assert.Equal("access_expired", expired.Code); Assert.Equal(1, source.Writes); Assert.Equal("Confirmed name", source.Name);
        var refreshed = await auth.RefreshAsync(new(session.RefreshToken, Guid.NewGuid().ToString()), new(1, auth.Identity.ServerId, auth.Identity.AccountEpoch, new()), ct);
        CommandResult result;
        if (reopenJournal)
        {
            await journal.DisposeAsync(); await using var reopened = new CommandJournal(documents, archive);
            result = await new ChatLifecycle(source, reopened, branches).RenameAsync("chat", raw, admission.Capture("epoch", refreshed.DeviceId, refreshed.AccessToken), ct);
        }
        else result = await chats.RenameAsync("chat", raw, admission.Capture("epoch", refreshed.DeviceId, refreshed.AccessToken), ct);
        Assert.Equal(CommandState.Accepted, result.Status); Assert.Equal(CommandAction.Settings, result.Action); Assert.Equal(1, source.Writes);
        using var saved = JsonDocument.Parse(documents.Data["operations.json"]);
        var receipt = saved.RootElement.GetProperty("rows").EnumerateObject().Single().Value;
        Assert.False(receipt.TryGetProperty("failure", out _)); Assert.Equal("accepted", receipt.GetProperty("result").GetProperty("status").GetString());
    }

    [Fact(Timeout = 30000)]
    public async Task RevocationImmediatelyBeforeRenameDispatchStillPreventsTheNativeEffect()
    {
        var ct = TestContext.Current.CancellationToken;
        var documents = new MemoryDocuments(); var clock = new TestClock(); var auth = new DeviceAuthorization(documents, clock);
        await auth.InitializeAsync("epoch", ct); var session = await Pair(auth, ct); await using var source = new RenameSource();
        var admission = new CommandAdmission(new SourceBoundary(source, auth), auth);
        source.BeforeDispatch = () => auth.RevokeAsync(session.DeviceId, ct);
        await using var archive = new MemoryArchive(); await using var journal = new CommandJournal(documents, archive); await using var branches = new BranchJournal(documents, archive);
        var raw = JsonSerializer.SerializeToElement(new RenameThreadRequest(Guid.NewGuid().ToString(), "Refused name"), ApiJson.Wire);
        var refused = await Assert.ThrowsAsync<ApiFault>(() => new ChatLifecycle(source, journal, branches).RenameAsync("chat", raw, admission.Capture("epoch", session.DeviceId, session.AccessToken), ct));
        Assert.Equal("device_revoked", refused.Code); Assert.Equal(0, source.Writes); Assert.Equal("Original", source.Name);
    }

    [Theory(Timeout = 30000)]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ConfirmedRenameSettlesBeforeRevocationOrSourceChangeRefusesItsResponse(bool sourceChanged)
    {
        var ct = TestContext.Current.CancellationToken; var documents = new MemoryDocuments(); var clock = new TestClock(); var auth = new DeviceAuthorization(documents, clock);
        await auth.InitializeAsync("epoch", ct); var session = await Pair(auth, ct); await using var source = new RenameSource();
        var admission = new CommandAdmission(new SourceBoundary(source, auth), auth);
        source.AfterConfirmed = async () => { if (sourceChanged) source.Epoch = "other-epoch"; else await auth.RevokeAsync(session.DeviceId, ct); };
        await using var archive = new MemoryArchive(); await using var journal = new CommandJournal(documents, archive); await using var branches = new BranchJournal(documents, archive);
        var raw = JsonSerializer.SerializeToElement(new RenameThreadRequest(Guid.NewGuid().ToString(), "Confirmed name"), ApiJson.Wire);
        var refused = await Assert.ThrowsAsync<ApiFault>(() => new ChatLifecycle(source, journal, branches).RenameAsync("chat", raw, admission.Capture("epoch", session.DeviceId, session.AccessToken), ct));
        Assert.Equal(sourceChanged ? "source_changed" : "device_revoked", refused.Code); Assert.Equal(1, source.Writes); Assert.Equal("Confirmed name", source.Name);
        using var saved = JsonDocument.Parse(documents.Data["operations.json"]);
        var receipt = saved.RootElement.GetProperty("rows").EnumerateObject().Single().Value;
        Assert.False(receipt.TryGetProperty("failure", out _)); Assert.Equal("accepted", receipt.GetProperty("result").GetProperty("status").GetString());
    }
}
