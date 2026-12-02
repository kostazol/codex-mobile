using System.Text.Json;
using System.Text.Json.Nodes;
using CodexMobile.Contracts;
using CodexMobile.Core;
using CodexMobile.Core.Commands;
using CodexMobile.Infrastructure.Codex;
using CodexMobile.Infrastructure.Codex.Catalog;
using CodexMobile.Infrastructure.Codex.Chats;
using Xunit;

namespace CodexMobile.Tests;

internal sealed class MembershipTools(CatalogState state) : IDesktopProjectTools
{
    private readonly HashSet<string> consumedAttempts = new(StringComparer.Ordinal);
    internal List<string> Attempts { get; } = [];
    internal int Writes, Reads;
    internal int Confirmations;
    internal bool Confirmed;
    internal Action? BeforeConfirmation;
    internal bool LostAck, ApplyLostAck, Refuse, NoWireAfterAdmission, Available = true;
    internal string? UnavailableProjectReadId, RefuseId;
    internal Action? BeforeAdmission;
    internal Action? BeforeAssignmentRead;
    internal DesktopProjectAssignment? Displayed;
    internal DesktopProject[] Projects = [new("legacy", "local", "local")];
    public Task<DesktopProject[]> ProjectsAsync(string id, string turn, CancellationToken ct)
    {
        Reads++;
        if (!Available || id == UnavailableProjectReadId)
            throw new ApiFault(503, "desktop_projects_unavailable", "Synthetic offline Desktop.", true);
        return Task.FromResult(Projects);
    }
    public Task<DesktopProjectAssignment?> ReadProjectAssignmentAsync(string id, string turn, CancellationToken ct)
    {
        BeforeAssignmentRead?.Invoke();
        return Task.FromResult(Displayed);
    }
    public Task<bool> HasProjectAsync(string id, string project, string turn, CancellationToken ct)
    {
        Confirmations++;
        BeforeConfirmation?.Invoke();
        return Task.FromResult(Confirmed);
    }
    public async Task<bool> AssignAsync(string id, string project, string turn, string operation, Func<Task> admit, CancellationToken ct)
    {
        BeforeAdmission?.Invoke(); await admit(); if (NoWireAfterAdmission) throw ApiFault.SourceChanged(); Writes++;
        Assert.Equal("legacy", project); Assert.Equal("turn", turn); Assert.True(Guid.TryParse(operation, out _));
        Attempts.Add(operation);
        // Desktop consumes its call identity even when the first lookup refuses
        // before changing membership. Reusing it produces an unknown RPC result.
        if (!consumedAttempts.Add(operation)) throw new ApiFault(504, "desktop_project_outcome_unknown", "Synthetic reused Desktop attempt identity.");
        if (Refuse || id == RefuseId) return false;
        if (!LostAck || ApplyLostAck)
        {
            var saved = JsonNode.Parse(state.Saved.GetRawText())!.AsObject();
            if (saved["thread-project-assignments"] is { } assignments)
                assignments[id] = new JsonObject { ["projectKind"] = "local", ["projectId"] = project };
            state.Saved = JsonSerializer.SerializeToElement(saved);
        }
        if (LostAck) throw new ApiFault(504, "desktop_project_outcome_unknown", "Synthetic lost acknowledgement.");
        return true;
    }
}

internal sealed class MembershipPeer : IAsyncDisposable
{
    internal NativeSourcePeer Native { get; } = new();
    internal MemoryDocuments Documents { get; } = new();
    internal CatalogState State { get; } = new(Path.GetFullPath(Path.Combine(Path.GetTempPath(), "membership-profile")));
    internal MembershipTools Tools { get; }
    internal DesktopProjectMemberships Memberships { get; }
    internal MembershipAvailability Availability { get; }
    private readonly bool useAvailability;
    internal bool HasTurn;
    internal HashSet<string> ReadyIds { get; } = new(StringComparer.Ordinal);
    internal string ProjectId = "native";
    internal JsonElement[] NativeProjects = [];
    internal MembershipPeer(bool availability = false)
    {
        useAvailability = availability;
        State.Saved = JsonSerializer.SerializeToElement(new Dictionary<string, object>
        {
            ["local-projects"] = new { legacy = new { name = "Same name", rootPaths = new[] { State.ProfileHome } }, other = new { name = "Same name", rootPaths = new[] { State.ProfileHome } } },
            ["thread-project-assignments"] = new { }, ["projectless-thread-ids"] = Array.Empty<string>(),
            ["app-server-project-id-by-legacy-project-id-by-host"] = new Dictionary<string, object> { ["local:" + State.ProfileHome] = new { legacy = "native", other = "different" }, ["local:another-profile"] = new { other = "native" } }
        });
        Native.ThreadForId = id => JsonSerializer.SerializeToElement(new { id, projectId = ProjectId, ephemeral = false, archived = false });
        Native.ExtraSend = (stream, request) =>
        {
            if (request.GetProperty("method").GetString() == "project/list")
            {
                stream.Reply(request, new { data = NativeProjects });
                return;
            }
            Assert.Equal("thread/turns/list", request.GetProperty("method").GetString());
            var id = request.GetProperty("params").GetProperty("threadId").GetString()!;
            stream.Reply(request, new { data = HasTurn || ReadyIds.Contains(id) ? new[] { new { id = "turn", status = "inProgress" } } : [] });
        };
        Tools = new(State); Availability = new(Tools); Memberships = New();
    }
    internal DesktopProjectMemberships New() => new(Native.Context, State, Documents, Tools, Native.Clock, runWorker: false,
        availability: useAvailability ? Availability : null);
    internal async Task Record(string id = "created")
    {
        var ct = TestContext.Current.CancellationToken; var epoch = await Native.Context.IdentityAsync(ct); var scope = Native.Context.Capture(epoch);
        var target = await Memberships.PrepareAsync(scope, "native", ct);
        await Memberships.RecordAsync(scope, target, id, Guid.NewGuid().ToString(), new CommandContext(epoch, "device", () => Task.CompletedTask, () => { }), ct);
    }
    internal async Task RecordAlias()
    {
        var ct = TestContext.Current.CancellationToken;
        var epoch = await Native.Context.IdentityAsync(ct);
        var scope = Native.Context.Capture(epoch);
        var target = await Memberships.PrepareAsync(scope, ProjectId, "legacy", ct);
        Assert.Equal(new DesktopProjectTarget(ProjectId, "legacy"), target);
        await Memberships.RecordAsync(scope, target, "created", Guid.NewGuid().ToString(),
            new CommandContext(epoch, "device", () => Task.CompletedTask, () => { }), ct);
    }
    internal void UseAliasProfile(string proof = "metadata")
    {
        var saved = new JsonObject();
        if (proof == "exact") ProjectId = "legacy";
        if (proof == "local-map") saved["app-server-project-id-by-legacy-project-id-by-host"] = new JsonObject
        { ["local:" + State.ProfileHome] = new JsonObject { ["legacy"] = ProjectId } };
        State.Saved = JsonSerializer.SerializeToElement(saved);
        var row = new JsonObject { ["id"] = ProjectId, ["name"] = "Native fixture" };
        if (proof == "metadata") row["metadata"] = new JsonObject { ["codex.localProjectId"] = "legacy" };
        NativeProjects = [JsonSerializer.SerializeToElement(row)];
    }
    internal JsonElement[] Rows()
    {
        using var document = JsonDocument.Parse(Documents.Data[DesktopProjectMemberships.DocumentPath]); return document.RootElement.GetProperty("rows").EnumerateArray().Select(x => x.Clone()).ToArray();
    }
    internal JsonElement[] AvailabilityRows()
    {
        if (!Documents.Data.TryGetValue(DesktopProjectMemberships.AvailabilityDocumentPath, out var bytes)) return [];
        using var document = JsonDocument.Parse(bytes); return document.RootElement.GetProperty("rows").EnumerateArray().Select(row => row.Clone()).ToArray();
    }
    internal void Assignment(string? project)
    {
        var saved = JsonNode.Parse(State.Saved.GetRawText())!.AsObject();
        if (project is null) saved["projectless-thread-ids"] = new JsonArray("created");
        else saved["thread-project-assignments"]!["created"] = new JsonObject { ["projectKind"] = "local", ["projectId"] = project };
        State.Saved = JsonSerializer.SerializeToElement(saved);
    }
    internal void DesktopAccount(string user, string account)
    {
        var saved = JsonNode.Parse(State.Saved.GetRawText())!;
        saved["electron-account-renderer-state-v1"] = new JsonObject { ["owner"] = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new[] { user, account }))) };
        saved["electron-persisted-atom-state"] = new JsonObject { ["local-document-identity"] = new JsonObject { ["userId"] = user, ["accountId"] = account } };
        State.Saved = JsonSerializer.SerializeToElement(saved);
    }
    public async ValueTask DisposeAsync() { await Memberships.DisposeAsync(); await Native.DisposeAsync(); }
}

internal sealed class MembershipAvailability(MembershipTools tools) : IDesktopThreadAvailability
{
    internal int Announcements;
    internal bool Archived, KeepRefusing, LoseNotification, BeforeWireFailure;
    internal int Reconciliations, ReadbackFailures;
    internal Action? BeforeAdmission, BeforeNotification;

    public async Task<bool> AnnounceAsync(NativeReadScope scope, string id, Func<Task> admit, CancellationToken ct)
    {
        if (Archived) return false;
        BeforeAdmission?.Invoke();
        await admit();
        if (BeforeWireFailure) throw new DesktopAvailabilityNotDispatched(new ApiFault(503, "desktop_projects_unavailable", "Synthetic Desktop IPC disconnect before wire dispatch.", true));
        BeforeNotification?.Invoke();
        Announcements++;
        if (LoseNotification) throw new ApiFault(503, "desktop_projects_unavailable", "Synthetic notification disconnect.");
        if (!KeepRefusing) tools.Refuse = false;
        return true;
    }
    public Task<bool> ReconcileAsync(NativeReadScope scope, string id, CancellationToken ct)
    {
        Reconciliations++;
        if (ReadbackFailures-- > 0) throw new ApiFault(503, "desktop_projects_unavailable", "Synthetic unknown archive readback.");
        return Task.FromResult(!Archived);
    }
}

public sealed class DesktopProjectMembershipTests
{
    [Theory]
    [InlineData("metadata")]
    [InlineData("local-map")]
    [InlineData("exact")]
    public async Task UnmigratedProjectWritesOnlyAfterFirstTurnAndSettlesOnExactDesktopReadback(string proof)
    {
        await using var p = new MembershipPeer();
        var ct = TestContext.Current.CancellationToken;
        p.UseAliasProfile(proof); p.Tools.Displayed = new(null);
        await p.RecordAlias();
        await p.Memberships.SynchronizeAsync(ct);
        Assert.Equal(0, p.Tools.Writes);
        p.HasTurn = true;
        await p.Memberships.SynchronizeAsync(ct);
        Assert.Equal(1, p.Tools.Writes);
        Assert.True(Assert.Single(p.Rows()).GetProperty("dispatched").GetBoolean());
        await using var reopened = p.New();
        await reopened.SynchronizeAsync(ct);
        Assert.Equal(1, p.Tools.Writes);
        Assert.Single(p.Rows());
        p.Tools.Displayed = new("legacy");
        await reopened.SynchronizeAsync(ct);
        Assert.Empty(p.Rows());
    }

    [Fact]
    public async Task UnmigratedProjectDoesNotReplaceADesktopAssignmentThatAppearsBeforeDispatch()
    {
        await using var p = new MembershipPeer();
        var ct = TestContext.Current.CancellationToken;
        p.UseAliasProfile(); p.HasTurn = true; p.Tools.Displayed = new(null);
        await p.RecordAlias();
        p.Tools.BeforeAdmission = () => p.Tools.Displayed = new("another-project");
        Assert.Equal("source_changed", (await Assert.ThrowsAsync<ApiFault>(() => p.Memberships.SynchronizeAsync(ct))).Code);
        Assert.Equal(0, p.Tools.Writes);
        Assert.False(Assert.Single(p.Rows()).GetProperty("dispatched").GetBoolean());
        await p.Memberships.SynchronizeAsync(ct);
        Assert.Empty(p.Rows());
        Assert.Equal("another-project", Assert.IsType<DesktopProjectAssignment>(p.Tools.Displayed).ProjectId);
    }

    [Fact]
    public async Task UnmigratedProjectRequiresCurrentAliasAndExactLocalUnassignedDesktopRow()
    {
        await using var p = new MembershipPeer();
        var ct = TestContext.Current.CancellationToken;
        p.UseAliasProfile(); p.HasTurn = true;
        await p.RecordAlias();
        await p.Memberships.SynchronizeAsync(ct);
        Assert.Equal(0, p.Tools.Writes); Assert.Single(p.Rows());
        p.Tools.Displayed = new(null);
        p.Tools.Projects = [new("legacy", "local", "local"), new("native", "local", "local")];
        await p.Memberships.SynchronizeAsync(ct);
        Assert.Equal(0, p.Tools.Writes); Assert.Single(p.Rows());
        p.Tools.Projects = [new("legacy", "local", "local"), new("legacy", "remote", "other")];
        await p.Memberships.SynchronizeAsync(ct);
        Assert.Equal(0, p.Tools.Writes); Assert.Single(p.Rows());
        p.Tools.Projects = [new("legacy", "local", "local")];
        p.NativeProjects = [JsonSerializer.SerializeToElement(new { id = "native", name = "Alias removed" })];
        await p.Memberships.SynchronizeAsync(ct);
        Assert.Equal(0, p.Tools.Writes); Assert.Single(p.Rows());
    }

    [Fact]
    public async Task UnmigratedProjectChecksSavedProjectlessIntentAfterDesktopRead()
    {
        await using var p = new MembershipPeer();
        var ct = TestContext.Current.CancellationToken;
        p.UseAliasProfile(); p.HasTurn = true; p.Tools.Displayed = new(null);
        await p.RecordAlias();
        var reads = 0;
        p.Tools.BeforeAssignmentRead = () => { if (++reads == 2) p.Assignment(null); };
        Assert.Equal("source_changed", (await Assert.ThrowsAsync<ApiFault>(() => p.Memberships.SynchronizeAsync(ct))).Code);
        Assert.Equal(0, p.Tools.Writes);
        Assert.False(Assert.Single(p.Rows()).GetProperty("dispatched").GetBoolean());
    }

    [Fact]
    public async Task SidebarRefusalAnnouncesAvailabilityOnceBeforeTheNextOrdinaryMove()
    {
        await using var p = new MembershipPeer(availability: true); var ct = TestContext.Current.CancellationToken;
        await p.Record(); p.HasTurn = true; p.Tools.Refuse = true;
        p.Availability.BeforeNotification = () => Assert.False(Assert.Single(p.AvailabilityRows()).GetProperty("reconciled").GetBoolean());
        await p.Memberships.SynchronizeAsync(ct);
        Assert.Equal(1, p.Tools.Writes); Assert.Equal(1, p.Availability.Announcements);
        Assert.False(Assert.Single(p.Rows()).GetProperty("dispatched").GetBoolean());
        await p.Memberships.SynchronizeAsync(ct);
        Assert.Empty(p.Rows()); Assert.Equal(2, p.Tools.Attempts.Distinct().Count());
        Assert.DoesNotContain(p.Native.Requests, r => r.GetProperty("method").GetString() is "thread/resume" or "turn/start" or "thread/archive" or "thread/unarchive" or "thread/name/set");
    }

    [Fact]
    public async Task RestartDoesNotRepeatAnAvailabilityNotificationOrReuseTheRefusedMoveIdentity()
    {
        await using var p = new MembershipPeer(availability: true); var ct = TestContext.Current.CancellationToken;
        await p.Record(); p.HasTurn = true; p.Tools.Refuse = true; p.Availability.KeepRefusing = true;
        await p.Memberships.SynchronizeAsync(ct); await p.Memberships.DisposeAsync();
        await using var reopened = p.New();
        await reopened.SynchronizeAsync(ct);
        Assert.Equal(1, p.Availability.Announcements); Assert.Equal(2, p.Tools.Attempts.Distinct().Count());
        p.Tools.Refuse = false; await reopened.SynchronizeAsync(ct); Assert.Empty(p.Rows());
    }

    [Fact]
    public async Task NotificationDisconnectRetainsItsFenceWhileAnOrdinaryMoveCanLaterConfirmMembership()
    {
        await using var p = new MembershipPeer(availability: true); var ct = TestContext.Current.CancellationToken;
        await p.Record(); p.HasTurn = true; p.Tools.Refuse = true; p.Availability.LoseNotification = true;
        Assert.Equal("desktop_projects_unavailable", (await Assert.ThrowsAsync<ApiFault>(() => p.Memberships.SynchronizeAsync(ct))).Code);
        Assert.False(Assert.Single(p.AvailabilityRows()).GetProperty("reconciled").GetBoolean());
        await p.Memberships.DisposeAsync(); await using var reopened = p.New();
        p.Tools.Refuse = false; await reopened.SynchronizeAsync(ct);
        Assert.Equal(1, p.Availability.Announcements); Assert.Equal(1, p.Availability.Reconciliations); Assert.Empty(p.Rows());
    }

    [Fact]
    public async Task AnUncertainProjectMoveCannotAnnounceAvailability()
    {
        await using var p = new MembershipPeer(availability: true); var ct = TestContext.Current.CancellationToken;
        await p.Record(); p.HasTurn = true; p.Tools.LostAck = true;
        await p.Memberships.SynchronizeAsync(ct); await p.Memberships.SynchronizeAsync(ct);
        Assert.Equal(0, p.Availability.Announcements); Assert.True(Assert.Single(p.Rows()).GetProperty("dispatched").GetBoolean());
    }

    [Fact]
    public async Task AccountChangeAtAvailabilityAdmissionPreservesThePreparedIntent()
    {
        await using var p = new MembershipPeer(availability: true); var ct = TestContext.Current.CancellationToken;
        await p.Record(); p.HasTurn = true; p.Tools.Refuse = true;
        p.Availability.BeforeAdmission = () => p.Native.AccountId = "another-account";
        Assert.Equal("source_changed", (await Assert.ThrowsAsync<ApiFault>(() => p.Memberships.SynchronizeAsync(ct))).Code);
        Assert.Equal(0, p.Availability.Announcements);
        Assert.Empty(p.AvailabilityRows());
    }

    [Fact]
    public async Task AnArchivedCreationRetiresItsIntentWithoutAnAvailabilityNotification()
    {
        await using var p = new MembershipPeer(availability: true); var ct = TestContext.Current.CancellationToken;
        await p.Record(); p.HasTurn = true; p.Tools.Refuse = true; p.Availability.Archived = true;
        await p.Memberships.SynchronizeAsync(ct);
        Assert.Equal(0, p.Availability.Announcements); Assert.Empty(p.Rows());
    }

    [Fact]
    public async Task BeforeWireNotificationFailureRestoresEligibilityAcrossRestart()
    {
        await using var p = new MembershipPeer(availability: true); var ct = TestContext.Current.CancellationToken;
        await p.Record(); p.HasTurn = true; p.Tools.Refuse = true; p.Availability.BeforeWireFailure = true;
        Assert.Equal("desktop_projects_unavailable", (await Assert.ThrowsAsync<ApiFault>(() => p.Memberships.SynchronizeAsync(ct))).Code);
        Assert.Empty(p.AvailabilityRows()); Assert.Equal(0, p.Availability.Announcements);
        await p.Memberships.DisposeAsync(); await using var reopened = p.New(); p.Availability.BeforeWireFailure = false;
        await reopened.SynchronizeAsync(ct); await reopened.SynchronizeAsync(ct);
        Assert.Equal(1, p.Availability.Announcements); Assert.Empty(p.Rows());
    }

    [Fact]
    public async Task UnknownArchiveReadbackIsReconciledAcrossRestartWithoutRepeatingAvailability()
    {
        await using var p = new MembershipPeer(availability: true); var ct = TestContext.Current.CancellationToken;
        await p.Record(); p.HasTurn = true; p.Tools.Refuse = true; p.Availability.LoseNotification = true;
        await Assert.ThrowsAsync<ApiFault>(() => p.Memberships.SynchronizeAsync(ct));
        await p.Memberships.DisposeAsync(); await using var reopened = p.New(); p.Availability.ReadbackFailures = 1;
        await Assert.ThrowsAsync<ApiFault>(() => reopened.SynchronizeAsync(ct));
        p.Availability.Archived = true; await reopened.SynchronizeAsync(ct);
        Assert.Equal(1, p.Availability.Announcements); Assert.Equal(1, p.Tools.Writes); Assert.Empty(p.Rows());
    }

    private sealed record LegacyPending(string Epoch, string ThreadId, string NativeProjectId, string? DesktopProjectId, string OperationId, bool Dispatched = false, string? DesktopOwner = null);
    private sealed record LegacyDocument(int Schema, LegacyPending[] Rows);

    [Fact]
    public async Task AvailabilitySidecarPreservesTheStrictPreviousMembershipDocumentForRollback()
    {
        await using var p = new MembershipPeer(availability: true); var ct = TestContext.Current.CancellationToken;
        await p.Record(); p.HasTurn = true; p.Tools.Refuse = true; p.Availability.KeepRefusing = true;
        await p.Memberships.SynchronizeAsync(ct);
        var legacy = JsonSerializer.Deserialize<LegacyDocument>(p.Documents.Data[DesktopProjectMemberships.DocumentPath], ApiJson.Requests);
        Assert.NotNull(legacy); Assert.Equal(1, legacy.Schema); Assert.False(Assert.Single(legacy.Rows).Dispatched);
        Assert.Single(p.AvailabilityRows());
    }

    [Theory]
    [InlineData("mapping")]
    [InlineData("project")]
    public async Task PendingArchiveReconciliationSurvivesRemovedProjectMappingAcrossRestart(string removed)
    {
        await using var p = new MembershipPeer(availability: true); var ct = TestContext.Current.CancellationToken;
        await p.Record(); p.HasTurn = true; p.Tools.Refuse = true; p.Availability.LoseNotification = true;
        await Assert.ThrowsAsync<ApiFault>(() => p.Memberships.SynchronizeAsync(ct)); await p.Memberships.DisposeAsync();
        var saved = JsonNode.Parse(p.State.Saved.GetRawText())!;
        if (removed == "mapping") saved["app-server-project-id-by-legacy-project-id-by-host"] = new JsonObject();
        else saved["local-projects"]!.AsObject().Remove("legacy");
        p.State.Saved = JsonSerializer.SerializeToElement(saved); p.Availability.Archived = true;
        await using var reopened = p.New(); await reopened.SynchronizeAsync(ct);
        Assert.Equal(1, p.Availability.Reconciliations); Assert.Equal(1, p.Availability.Announcements); Assert.Empty(p.Rows());
    }

    [Fact]
    public async Task PendingArchiveReconciliationPreservesTheRecordedDesktopOwnerFence()
    {
        await using var p = new MembershipPeer(availability: true); var ct = TestContext.Current.CancellationToken;
        p.DesktopAccount("original-user", "workspace-one"); await p.Record(); p.HasTurn = true; p.Tools.Refuse = true; p.Availability.LoseNotification = true;
        await Assert.ThrowsAsync<ApiFault>(() => p.Memberships.SynchronizeAsync(ct)); await p.Memberships.DisposeAsync();
        p.DesktopAccount("another-user", "workspace-one"); p.Availability.Archived = true;
        await using var reopened = p.New(); await reopened.SynchronizeAsync(ct);
        Assert.Equal(0, p.Availability.Reconciliations); Assert.Single(p.Rows());
    }

    [Fact]
    public async Task EmptyCreationIsDurableAndFirstRealTurnJoinsTheExactDesktopProject()
    {
        await using var p = new MembershipPeer(); var ct = TestContext.Current.CancellationToken;
        await p.Record(); Assert.Single(p.Rows()); await p.Memberships.SynchronizeAsync(ct);
        Assert.Equal(0, p.Tools.Writes); Assert.Single(p.Rows());
        p.HasTurn = true; await p.Memberships.SynchronizeAsync(ct);
        Assert.Equal(1, p.Tools.Writes); Assert.Empty(p.Rows());
        Assert.Equal("legacy", p.State.Saved.GetProperty("thread-project-assignments").GetProperty("created").GetProperty("projectId").GetString());
        Assert.DoesNotContain(p.Native.Requests, r => r.GetProperty("method").GetString() is "thread/resume" or "turn/start" or "thread/name/set");
    }

    [Fact]
    public async Task RestartRetainsEmptyIntentAndOfflineDesktopDoesNotLoseIt()
    {
        await using var p = new MembershipPeer(); var ct = TestContext.Current.CancellationToken; await p.Record(); await p.Memberships.DisposeAsync();
        await using var reopened = p.New(); p.HasTurn = true; p.Tools.Available = false;
        Assert.Equal("desktop_projects_unavailable", (await Assert.ThrowsAsync<ApiFault>(() => reopened.SynchronizeAsync(ct))).Code);
        Assert.False(Assert.Single(p.Rows()).GetProperty("dispatched").GetBoolean()); p.Tools.Available = true;
        await reopened.SynchronizeAsync(ct); await reopened.SynchronizeAsync(ct); Assert.Equal(1, p.Tools.Writes); Assert.Empty(p.Rows());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LostAcknowledgementIsReadbackOnlyAcrossRestart(bool applied)
    {
        await using var p = new MembershipPeer(); var ct = TestContext.Current.CancellationToken; await p.Record(); p.HasTurn = true;
        p.Tools.LostAck = true; p.Tools.ApplyLostAck = applied; await p.Memberships.SynchronizeAsync(ct);
        Assert.True(Assert.Single(p.Rows()).GetProperty("dispatched").GetBoolean()); await p.Memberships.DisposeAsync();
        await using var reopened = p.New(); await reopened.SynchronizeAsync(ct); await reopened.SynchronizeAsync(ct);
        Assert.Equal(1, p.Tools.Writes); if (applied) Assert.Empty(p.Rows()); else Assert.Single(p.Rows());
    }

    [Fact]
    public async Task CurrentDesktopReadbackSettlesAnUncertainMoveAcrossRestartWithoutReplayingIt()
    {
        await using var p = new MembershipPeer(); var ct = TestContext.Current.CancellationToken;
        await p.Record(); p.HasTurn = true; p.Tools.LostAck = true;
        await p.Memberships.SynchronizeAsync(ct);
        Assert.True(Assert.Single(p.Rows()).GetProperty("dispatched").GetBoolean());
        await p.Memberships.DisposeAsync(); p.Tools.Confirmed = true;
        await using var reopened = p.New();
        await reopened.SynchronizeAsync(ct); await reopened.SynchronizeAsync(ct);
        Assert.Empty(p.Rows()); Assert.Equal(1, p.Tools.Writes); Assert.Equal(1, p.Tools.Confirmations);
    }

    [Theory]
    [InlineData("owner")]
    [InlineData("native-project")]
    public async Task ChangedAuthorityAfterCurrentDesktopReadbackKeepsTheUncertainIntent(string changed)
    {
        await using var p = new MembershipPeer(); var ct = TestContext.Current.CancellationToken;
        p.DesktopAccount("original-user", "workspace-one"); await p.Record();
        p.HasTurn = true; p.Tools.LostAck = true; await p.Memberships.SynchronizeAsync(ct);
        p.Tools.Confirmed = true;
        p.Tools.BeforeConfirmation = () =>
        {
            if (changed == "owner") p.DesktopAccount("another-user", "workspace-one");
            else p.ProjectId = "different";
        };
        await p.Memberships.SynchronizeAsync(ct);
        Assert.Single(p.Rows()); Assert.Equal(1, p.Tools.Writes); Assert.Equal(1, p.Tools.Confirmations);
    }

    [Fact]
    public async Task AccountChangeDuringCurrentDesktopReadbackCannotSettleAnotherSourcesIntent()
    {
        await using var p = new MembershipPeer(); var ct = TestContext.Current.CancellationToken;
        await p.Record(); p.HasTurn = true; p.Tools.LostAck = true;
        await p.Memberships.SynchronizeAsync(ct); p.Tools.Confirmed = true;
        p.Tools.BeforeConfirmation = () => p.Native.AccountId = "another-account";
        var error = await Assert.ThrowsAsync<ApiFault>(() => p.Memberships.SynchronizeAsync(ct));
        Assert.Equal("source_changed", error.Code); Assert.Single(p.Rows()); Assert.Equal(1, p.Tools.Writes);
    }

    [Theory]
    [InlineData("other")]
    [InlineData(null)]
    public async Task NewDesktopAssignmentOrProjectlessDecisionWins(string? project)
    {
        await using var p = new MembershipPeer(); await p.Record(); p.HasTurn = true; p.Assignment(project);
        await p.Memberships.SynchronizeAsync(TestContext.Current.CancellationToken); Assert.Empty(p.Rows()); Assert.Equal(0, p.Tools.Writes);
    }

    [Fact]
    public async Task SourceSwitchAndNativeProjectMoveNeverMutateDesktop()
    {
        await using var p = new MembershipPeer(); var ct = TestContext.Current.CancellationToken; await p.Record(); p.HasTurn = true;
        p.Native.AccountId = "another-account"; await p.Memberships.SynchronizeAsync(ct); Assert.Equal(0, p.Tools.Writes); Assert.Single(p.Rows());
        p.Native.AccountId = "workspace-one"; p.ProjectId = "different"; await p.Memberships.SynchronizeAsync(ct); Assert.Empty(p.Rows()); Assert.Equal(0, p.Tools.Writes);
    }

    [Fact]
    public async Task AccountSwitchAtTheFinalWriterRefusesWithoutDispatch()
    {
        await using var p = new MembershipPeer(); await p.Record(); p.HasTurn = true; p.Tools.BeforeAdmission = () => p.Native.AccountId = "another-account";
        Assert.Equal("source_changed", (await Assert.ThrowsAsync<ApiFault>(() => p.Memberships.SynchronizeAsync(TestContext.Current.CancellationToken))).Code);
        Assert.Equal(0, p.Tools.Writes); Assert.False(Assert.Single(p.Rows()).GetProperty("dispatched").GetBoolean());
    }

    [Fact]
    public async Task KnownNoWireRefusalAfterReservationCanRecoverWithoutAnUncertainReplay()
    {
        await using var p = new MembershipPeer(); await p.Record(); p.HasTurn = true; p.Tools.NoWireAfterAdmission = true;
        Assert.Equal("source_changed", (await Assert.ThrowsAsync<ApiFault>(() => p.Memberships.SynchronizeAsync(TestContext.Current.CancellationToken))).Code);
        Assert.Equal(0, p.Tools.Writes); Assert.False(Assert.Single(p.Rows()).GetProperty("dispatched").GetBoolean());
        p.Tools.NoWireAfterAdmission = false; await p.Memberships.SynchronizeAsync(TestContext.Current.CancellationToken); Assert.Equal(1, p.Tools.Writes); Assert.Empty(p.Rows());
    }

    [Fact]
    public async Task PendingEmptyChatsCannotStarveALaterRealMessage()
    {
        await using var p = new MembershipPeer(); for (var i = 0; i < 5; i++) await p.Record("created-" + i);
        p.ReadyIds.Add("created-4"); await p.Memberships.SynchronizeAsync(TestContext.Current.CancellationToken); Assert.Equal(0, p.Tools.Writes);
        await p.Memberships.SynchronizeAsync(TestContext.Current.CancellationToken); Assert.Equal(1, p.Tools.Writes); Assert.Equal(4, p.Rows().Length);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RetryableDesktopFailureDoesNotBlockALaterReadyChat(bool failAvailability)
    {
        const string earlier = "earlier";
        const string later = "later";
        await using var p = new MembershipPeer(availability: failAvailability);
        var ct = TestContext.Current.CancellationToken;
        await p.Record(earlier);
        var operationId = Assert.Single(p.Rows()).GetProperty("operationId").GetString();
        await p.Record(later);
        p.HasTurn = true;
        if (failAvailability)
        {
            p.Tools.RefuseId = earlier;
            p.Availability.BeforeWireFailure = true;
        }
        else p.Tools.UnavailableProjectReadId = earlier;

        var failure = await Assert.ThrowsAsync<ApiFault>(() => p.Memberships.SynchronizeAsync(ct));

        Assert.Equal("desktop_projects_unavailable", failure.Code);
        Assert.True(failure.Retryable);
        var assignments = p.State.Saved.GetProperty("thread-project-assignments");
        Assert.True(assignments.TryGetProperty(later, out var laterAssignment), "The later ready chat must be assigned in the same scan.");
        Assert.Equal("legacy", laterAssignment.GetProperty("projectId").GetString());
        Assert.False(assignments.TryGetProperty(earlier, out _));
        var pending = Assert.Single(p.Rows());
        Assert.Equal(earlier, pending.GetProperty("threadId").GetString());
        Assert.Equal(operationId, pending.GetProperty("operationId").GetString());
        Assert.False(pending.GetProperty("dispatched").GetBoolean());

        p.Tools.UnavailableProjectReadId = null;
        p.Tools.RefuseId = null;
        p.Availability.BeforeWireFailure = false;
        await p.Memberships.SynchronizeAsync(ct);

        Assert.Empty(p.Rows());
        Assert.Equal("legacy", p.State.Saved.GetProperty("thread-project-assignments").GetProperty(earlier).GetProperty("projectId").GetString());
    }

    [Fact]
    public async Task AnUnresolvedDesktopAccountDoesNotBlockNativeIntentAndCannotWriteAnotherAccount()
    {
        await using var p = new MembershipPeer(); p.DesktopAccount("desktop-user", "another-account");
        await p.Record(); p.HasTurn = true; await p.Memberships.SynchronizeAsync(TestContext.Current.CancellationToken); Assert.Equal(0, p.Tools.Writes);
        p.DesktopAccount("desktop-user", "workspace-one");
        await p.Memberships.SynchronizeAsync(TestContext.Current.CancellationToken); Assert.Equal(1, p.Tools.Writes); Assert.Empty(p.Rows());
    }

    [Fact]
    public async Task DesktopUserChangeWithinTheSameWorkspacePreservesTheOriginalOwnersIntent()
    {
        await using var p = new MembershipPeer(); p.DesktopAccount("original-user", "workspace-one"); await p.Record(); p.HasTurn = true;
        p.DesktopAccount("another-user", "workspace-one"); await p.Memberships.SynchronizeAsync(TestContext.Current.CancellationToken);
        Assert.Equal(0, p.Tools.Writes); Assert.Single(p.Rows());
        p.DesktopAccount("original-user", "workspace-one"); await p.Memberships.SynchronizeAsync(TestContext.Current.CancellationToken); Assert.Equal(1, p.Tools.Writes); Assert.Empty(p.Rows());
    }

    [Fact]
    public async Task AStaleRendererIdentityCannotAdmitDesktopMembership()
    {
        await using var p = new MembershipPeer(); p.DesktopAccount("desktop-user", "workspace-one");
        var saved = JsonNode.Parse(p.State.Saved.GetRawText())!; saved["electron-persisted-atom-state"]!["local-document-identity"]!["userId"] = "another-user";
        p.State.Saved = JsonSerializer.SerializeToElement(saved); await p.Record(); p.HasTurn = true;
        await p.Memberships.SynchronizeAsync(TestContext.Current.CancellationToken); Assert.Equal(0, p.Tools.Writes); Assert.Single(p.Rows());
    }

    [Fact]
    public async Task MalformedOrNewerJournalIsPreservedAndFailsBeforeAdmission()
    {
        await using var p = new MembershipPeer(); var bytes = System.Text.Encoding.UTF8.GetBytes("{\"schema\":99,\"rows\":[]}"); p.Documents.Data[DesktopProjectMemberships.DocumentPath] = bytes;
        Assert.Equal("project_membership_storage_unavailable", (await Assert.ThrowsAsync<ApiFault>(() => p.Record())).Code);
        Assert.Equal(bytes, p.Documents.Data[DesktopProjectMemberships.DocumentPath]); Assert.Equal(0, p.Tools.Writes);
    }

    [Fact]
    public async Task KnownSidebarRefusalWaitsForDiscoveryWithoutLosingIntent()
    {
        await using var p = new MembershipPeer(); await p.Record(); p.HasTurn = true; p.Tools.Refuse = true;
        await p.Memberships.SynchronizeAsync(TestContext.Current.CancellationToken); Assert.False(Assert.Single(p.Rows()).GetProperty("dispatched").GetBoolean());
        p.Tools.Refuse = false; await p.Memberships.SynchronizeAsync(TestContext.Current.CancellationToken); Assert.Empty(p.Rows()); Assert.Equal(2, p.Tools.Writes);
    }

    [Fact]
    public async Task KnownSidebarRefusalRetriesWithAFreshDesktopAttemptAfterRestart()
    {
        await using var p = new MembershipPeer(); var ct = TestContext.Current.CancellationToken;
        await p.Record(); p.HasTurn = true; p.Tools.Refuse = true;
        var operation = Assert.Single(p.Rows()).GetProperty("operationId").GetString();
        var operationsAtAdmission = new List<string?>();
        p.Tools.BeforeAdmission = () => operationsAtAdmission.Add(Assert.Single(p.Rows()).GetProperty("operationId").GetString());
        await p.Memberships.SynchronizeAsync(ct);
        var prepared = Assert.Single(p.Rows());
        Assert.False(prepared.GetProperty("dispatched").GetBoolean()); Assert.Equal(operation, prepared.GetProperty("operationId").GetString());
        var firstAttempt = Assert.Single(p.Tools.Attempts);
        await p.Memberships.DisposeAsync(); p.Tools.Refuse = false;
        await using var reopened = p.New();
        await reopened.SynchronizeAsync(ct); await reopened.SynchronizeAsync(ct);
        Assert.Empty(p.Rows()); Assert.Equal(2, p.Tools.Writes); Assert.Equal(2, p.Tools.Attempts.Count);
        Assert.NotEqual(firstAttempt, p.Tools.Attempts[1]);
        Assert.Equal(2, operationsAtAdmission.Count); Assert.All(operationsAtAdmission, value => Assert.Equal(operation, value));
        Assert.Equal("legacy", p.State.Saved.GetProperty("thread-project-assignments").GetProperty("created").GetProperty("projectId").GetString());
    }

    [Theory]
    [InlineData(2)]
    [InlineData(4)]
    public async Task SeveralKnownSidebarRefusalsUseDistinctAttemptsAndRetainTheOriginalCreationOperation(int refusals)
    {
        await using var p = new MembershipPeer(); var ct = TestContext.Current.CancellationToken;
        await p.Record(); p.HasTurn = true; p.Tools.Refuse = true;
        var operation = Assert.Single(p.Rows()).GetProperty("operationId").GetString();
        var operationsAtAdmission = new List<string?>();
        p.Tools.BeforeAdmission = () => operationsAtAdmission.Add(Assert.Single(p.Rows()).GetProperty("operationId").GetString());
        for (var index = 0; index < refusals; index++)
        {
            await p.Memberships.SynchronizeAsync(ct);
            var prepared = Assert.Single(p.Rows());
            Assert.False(prepared.GetProperty("dispatched").GetBoolean()); Assert.Equal(operation, prepared.GetProperty("operationId").GetString());
            Assert.Equal(index + 1, p.Tools.Writes); Assert.Equal(index + 1, p.Tools.Attempts.Distinct(StringComparer.Ordinal).Count());
        }
        p.Tools.Refuse = false; await p.Memberships.SynchronizeAsync(ct); await p.Memberships.SynchronizeAsync(ct);
        Assert.Empty(p.Rows()); Assert.Equal(refusals + 1, p.Tools.Writes);
        Assert.Equal(refusals + 1, p.Tools.Attempts.Count); Assert.Equal(refusals + 1, p.Tools.Attempts.Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(refusals + 1, operationsAtAdmission.Count); Assert.All(operationsAtAdmission, value => Assert.Equal(operation, value));
        Assert.Equal(0, p.Tools.Confirmations);
    }

    [Fact]
    public async Task LostAcknowledgementNeverRedispatchesEvenWhenAFreshDesktopAttemptCouldSucceed()
    {
        await using var p = new MembershipPeer(); var ct = TestContext.Current.CancellationToken;
        await p.Record(); p.HasTurn = true; p.Tools.LostAck = true;
        var operation = Assert.Single(p.Rows()).GetProperty("operationId").GetString();
        await p.Memberships.SynchronizeAsync(ct);
        var firstAttempt = Assert.Single(p.Tools.Attempts);
        var reserved = Assert.Single(p.Rows());
        Assert.True(reserved.GetProperty("dispatched").GetBoolean()); Assert.Equal(operation, reserved.GetProperty("operationId").GetString());
        p.Tools.LostAck = false;
        await p.Memberships.SynchronizeAsync(ct); await p.Memberships.SynchronizeAsync(ct);
        await p.Memberships.DisposeAsync(); await using var reopened = p.New();
        await reopened.SynchronizeAsync(ct); await reopened.SynchronizeAsync(ct);
        reserved = Assert.Single(p.Rows());
        Assert.True(reserved.GetProperty("dispatched").GetBoolean()); Assert.Equal(operation, reserved.GetProperty("operationId").GetString());
        Assert.Equal(1, p.Tools.Writes); Assert.Equal(firstAttempt, Assert.Single(p.Tools.Attempts)); Assert.Equal(4, p.Tools.Confirmations);
        p.Tools.Confirmed = true; await reopened.SynchronizeAsync(ct);
        Assert.Empty(p.Rows()); Assert.Equal(1, p.Tools.Writes); Assert.Equal(firstAttempt, Assert.Single(p.Tools.Attempts));
    }

    [Fact]
    public async Task AmbiguousReverseMappingNeverGuessesFromNamesOrFolders()
    {
        await using var p = new MembershipPeer(); var saved = JsonNode.Parse(p.State.Saved.GetRawText())!;
        saved["app-server-project-id-by-legacy-project-id-by-host"]!["local:" + p.State.ProfileHome]!["other"] = "native";
        p.State.Saved = JsonSerializer.SerializeToElement(saved);
        await p.Record(); p.HasTurn = true; await p.Memberships.SynchronizeAsync(TestContext.Current.CancellationToken);
        Assert.Equal(JsonValueKind.Null, Assert.Single(p.Rows()).GetProperty("desktopProjectId").ValueKind); Assert.Equal(0, p.Tools.Writes);
    }

    [Fact]
    public async Task StoragePublicationFailureCannotBecomeAnAcceptedCreationIntent()
    {
        await using var p = new MembershipPeer(); p.Documents.RefuseAfterPublication = true;
        Assert.Equal("project_membership_storage_unavailable", (await Assert.ThrowsAsync<ApiFault>(() => p.Record())).Code);
        p.Documents.RefuseAfterPublication = false;
        Assert.Equal("project_membership_storage_unavailable", (await Assert.ThrowsAsync<ApiFault>(() => p.Memberships.SynchronizeAsync(TestContext.Current.CancellationToken))).Code);
        Assert.Equal(0, p.Tools.Writes);
    }

    [Fact]
    public async Task ClosingDrainsAnOwnedReadAndNeverWritesDesktopAfterClose()
    {
        await using var p = new MembershipPeer(); await p.Record(); p.HasTurn = true; p.Native.HoldThreads = true;
        var active = p.Memberships.SynchronizeAsync(TestContext.Current.CancellationToken);
        await p.Native.HeldThreads.Reader.ReadAsync(TestContext.Current.CancellationToken);
        await p.Memberships.DisposeAsync(); await Assert.ThrowsAnyAsync<OperationCanceledException>(() => active);
        Assert.Equal(0, p.Tools.Writes); Assert.Single(p.Rows());
    }
}
