using System.Text.Json.Nodes;
using CodexMobile.Core.Push;
using CodexMobile.Infrastructure.Codex;
using Xunit;

namespace CodexMobile.Tests;

public sealed partial class PushObserverTests
{
    [Theory(Timeout = 30000)]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DelayedRawNativePublicationCannotEraseANewerDesktopCompletion(bool completed)
    {
        await using var h = new NativePushHarness(); var ct = TestContext.Current.CancellationToken;
        var entered = Signal(); var release = Signal(); var armed = false; var held = 0; var frame = 0;
        h.Subscriptions.Changed += notice =>
        {
            if (!armed || notice.Current?["threadRuntimeStatus"]?["type"]?.GetValue<string>() != (completed ? "idle" : "active")
                || Interlocked.CompareExchange(ref held, 1, 0) != 0) return;
            entered.TrySetResult(); release.Task.Wait(ct);
        };
        h.Reads.State = completed ? new("older", "inProgress", "active") : new("previous", "completed", "idle");
        await h.Start(); armed = true;
        h.Reads.State = new("older", completed ? "completed" : "inProgress", completed ? "idle" : "active");
        var publishing = h.Subscriptions.RefreshAsync(ct);
        try
        {
            await entered.Task.WaitAsync(ct); h.Desktop.Available = true;
            var running = new NativePushState("newer", "inProgress", "active");
            var finished = new NativePushState("newer", "completed", "idle");
            Volatile.Write(ref frame, 1);
            h.Desktop.Emit(new(h.Source.Thread with { Phase = "running" }, null, running.Project(), () => true, () => false));
            Volatile.Write(ref frame, 2);
            h.Desktop.Emit(new(h.Source.Thread with { Phase = "idle" }, running.Project(), finished.Project(), () => true, () => Volatile.Read(ref frame) == 2));
            h.Reads.State = new("newer", "completed", "unloaded");
        }
        finally { release.TrySetResult(); }
        await publishing; h.Clock.Now = h.Clock.Now.AddSeconds(5); await h.Observer.TickAsync();
        Assert.Equal(PushProtocol.Digest("completed:chat:newer"), Assert.Single(h.Box.Events).EventId);
        Assert.True(h.Desktop.Verifications >= 2); Assert.Equal(0, h.Source.Writes);
    }

    [Fact(Timeout = 30000)]
    public async Task DelayedRawNativeCompletionSurvivesTheSameTurnDesktopBaselineHandoff()
    {
        await using var h = new NativePushHarness(); var ct = TestContext.Current.CancellationToken;
        var entered = Signal(); var release = Signal(); var armed = false; var held = 0;
        h.Subscriptions.Changed += notice =>
        {
            if (!armed || PushTransitions.Transition(notice.Thread.Id, false, notice.Previous, notice.Current)?.Kind != "completed"
                || Interlocked.CompareExchange(ref held, 1, 0) != 0) return;
            entered.TrySetResult(); release.Task.Wait(ct);
        };
        await h.Start(); armed = true; h.Reads.State = new("turn", "completed", "idle");
        var publishing = h.Subscriptions.RefreshAsync(ct);
        try
        {
            await entered.Task.WaitAsync(ct); h.Desktop.Available = true;
            h.Desktop.Emit(DesktopObservation(h, null, new("turn", "completed", "idle")));
            h.Reads.State = new("turn", "completed", "unloaded");
        }
        finally { release.TrySetResult(); }
        await publishing; h.Clock.Now = h.Clock.Now.AddSeconds(5); await h.Observer.TickAsync();
        Assert.Equal(PushProtocol.Digest("completed:chat:turn"), Assert.Single(h.Box.Events).EventId);
        Assert.True(h.Desktop.Verifications >= 2); Assert.Equal(0, h.Source.Writes);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task CompletedProgressWitnessCannotNominateAgainAfterExpiryOrAdmission(bool naturalDesktopTransition, bool admitted)
    {
        await using var h = new NativePushHarness(); h.Desktop.Available = true;
        h.Reads.State = new("previous", "completed", "unloaded"); await h.Start();
        var previous = new NativePushState("previous", "completed", "idle");
        h.Desktop.Emit(DesktopObservation(h, null, previous));
        var running = new NativePushState("turn", "inProgress", "active");
        h.Reads.State = new("turn", "inProgress", "unloaded"); await h.Subscriptions.RefreshAsync(Ct);
        if (naturalDesktopTransition) h.Desktop.Emit(DesktopObservation(h, previous.Project(), running));
        var finished = new NativePushState("turn", "completed", "idle");
        h.Reads.State = new("turn", "completed", "unloaded"); await h.Subscriptions.RefreshAsync(Ct);
        h.Source.QueueKind = admitted ? "empty" : "truncated";
        h.Desktop.Emit(DesktopObservation(h, naturalDesktopTransition ? running.Project() : previous.Project(), finished));
        h.Clock.Now = h.Clock.Now.AddSeconds(5); await h.Observer.TickAsync();
        Assert.Equal(admitted ? 1 : 0, h.Box.Events.Length);
        // Expired rejection stays expired; successful admission stays consumed
        // after the durable seen-event receipt's two-day lifetime.
        h.Clock.Now = admitted ? h.Clock.Now.AddDays(3) : h.Clock.Now.AddSeconds(31);
        await h.Observer.TickAsync(); h.Source.QueueKind = "empty";
        h.Desktop.Emit(DesktopObservation(h, finished.Project(), finished));
        h.Clock.Now = h.Clock.Now.AddSeconds(5); await h.Observer.TickAsync();
        Assert.Equal(admitted ? 1 : 0, h.Box.Events.Length); Assert.Equal(0, h.Source.Writes);
    }

    [Theory]
    [InlineData("completed")]
    [InlineData("unknown")]
    public async Task APreviousFusedFrameCannotInvalidateALaterRawDesktopCompletion(string nativeRead)
    {
        await using var h = new NativePushHarness(); h.Desktop.Available = true;
        h.Reads.State = new("previous", "completed", "unloaded"); await h.Start();
        var previous = new NativePushState("previous", "completed", "idle"); h.Desktop.Emit(DesktopObservation(h, null, previous));
        h.Reads.State = new("first", "inProgress", "unloaded"); await h.Subscriptions.RefreshAsync(Ct);
        var first = new NativePushState("first", "completed", "idle");
        h.Reads.State = new("first", "completed", "unloaded"); await h.Subscriptions.RefreshAsync(Ct);
        h.Desktop.Emit(DesktopObservation(h, previous.Project(), first));
        h.Clock.Now = h.Clock.Now.AddSeconds(5); await h.Observer.TickAsync();
        Assert.Equal(PushProtocol.Digest("completed:chat:first"), Assert.Single(h.Box.Events).EventId);
        // Native misses the second start; Desktop observes its full transition.
        var secondRunning = new NativePushState("second", "inProgress", "active");
        var second = new NativePushState("second", "completed", "idle");
        h.Desktop.Emit(DesktopObservation(h, first.Project(), secondRunning));
        h.Desktop.Emit(DesktopObservation(h, secondRunning.Project(), second));
        h.Reads.State = nativeRead == "unknown" ? new(null, null, "unknown") : new("second", "completed", "unloaded");
        await h.Subscriptions.RefreshAsync(Ct);
        h.Reads.State = new("second", "completed", "unloaded"); await h.Subscriptions.RefreshAsync(Ct);
        h.Clock.Now = h.Clock.Now.AddSeconds(5); await h.Observer.TickAsync();
        Assert.Equal(2, h.Box.Events.Length);
        Assert.Equal(PushProtocol.Digest("completed:chat:second"), h.Box.Events[1].EventId); Assert.Equal(0, h.Source.Writes);
    }

    [Theory(Timeout = 30000)]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DelayedFusedNominationCannotOverwriteANewerMetadataOrRawCompletion(bool rawCompletion)
    {
        await using var h = new NativePushHarness(); h.Desktop.Available = true;
        var ct = TestContext.Current.CancellationToken; var entered = Signal(); var release = Signal(); var held = 0; var frame = 0;
        h.Subscriptions.Changed += notice =>
        {
            if (PushTransitions.Transition(notice.Thread.Id, false, notice.Previous, notice.Current)?.Kind != "completed"
                || Interlocked.CompareExchange(ref held, 1, 0) != 0) return;
            entered.TrySetResult(); release.Task.Wait(ct);
        };
        PushObservation Frame(JsonObject? previous, NativePushState state, int version) => new(h.Source.Thread with { Phase = state.Phase }, previous, state.Project(),
            () => true, () => state.Idle && Volatile.Read(ref frame) == version);
        h.Reads.State = new("previous", "completed", "unloaded"); await h.Start();
        var previous = new NativePushState("previous", "completed", "idle"); h.Desktop.Emit(Frame(null, previous, 0));
        h.Reads.State = new("first", "inProgress", "unloaded"); await h.Subscriptions.RefreshAsync(ct);
        var first = new NativePushState("first", "completed", "idle");
        h.Reads.State = new("first", "completed", "unloaded"); await h.Subscriptions.RefreshAsync(ct);
        Volatile.Write(ref frame, 1); var publishing = Task.Run(() => h.Desktop.Emit(Frame(previous.Project(), first, 1)), ct);
        var next = rawCompletion ? new NativePushState("second", "completed", "idle") : first;
        try
        {
            await entered.Task.WaitAsync(ct);
            if (rawCompletion)
            {
                var running = new NativePushState("second", "inProgress", "active");
                Volatile.Write(ref frame, 2); h.Desktop.Emit(Frame(first.Project(), running, 2));
                Volatile.Write(ref frame, 3); h.Desktop.Emit(Frame(running.Project(), next, 3));
            }
            else { Volatile.Write(ref frame, 2); h.Desktop.Emit(Frame(first.Project(), first, 2)); }
            h.Reads.State = new(next.TurnId, "completed", "unloaded");
        }
        finally { release.TrySetResult(); }
        await publishing; h.Clock.Now = h.Clock.Now.AddSeconds(5); await h.Observer.TickAsync();
        Assert.Equal(PushProtocol.Digest($"completed:chat:{next.TurnId}"), Assert.Single(h.Box.Events).EventId);
        Assert.True(h.Desktop.Verifications >= 2); Assert.Equal(0, h.Source.Writes);
    }

    [Fact(Timeout = 30000)]
    public async Task LateMetadataCannotExtendTheOriginalFusedAdmissionWindow()
    {
        await using var h = new NativePushHarness(); h.Desktop.Available = true;
        var ct = TestContext.Current.CancellationToken; var entered = Signal(); var release = Signal(); var held = 0;
        h.Subscriptions.Changed += notice =>
        {
            if (PushTransitions.Transition(notice.Thread.Id, false, notice.Previous, notice.Current)?.Kind != "completed"
                || Interlocked.CompareExchange(ref held, 1, 0) != 0) return;
            entered.TrySetResult(); release.Task.Wait(ct);
        };
        h.Reads.State = new("previous", "completed", "unloaded"); await h.Start();
        var previous = new NativePushState("previous", "completed", "idle"); h.Desktop.Emit(DesktopObservation(h, null, previous));
        h.Reads.State = new("turn", "inProgress", "unloaded"); await h.Subscriptions.RefreshAsync(ct);
        var finished = new NativePushState("turn", "completed", "idle");
        h.Reads.State = new("turn", "completed", "unloaded"); await h.Subscriptions.RefreshAsync(ct);
        var publishing = Task.Run(() => h.Desktop.Emit(DesktopObservation(h, previous.Project(), finished)), ct);
        try
        {
            await entered.Task.WaitAsync(ct);
            // Its first publication reaches the observer late, but still inside
            // the original native completion's monotonic retry window.
            h.Clock.Now = h.Clock.Now.AddSeconds(29);
            h.Desktop.Emit(DesktopObservation(h, finished.Project(), finished));
        }
        finally { release.TrySetResult(); }
        await publishing;
        h.Clock.Now = h.Clock.Now.AddSeconds(2);
        h.Desktop.Emit(DesktopObservation(h, finished.Project(), finished));
        h.Clock.Now = h.Clock.Now.AddSeconds(5); await h.Observer.TickAsync();
        Assert.Empty(h.Box.Events); Assert.Equal(0, h.Source.Writes);
    }

    [Theory]
    [InlineData("active", false)]
    [InlineData("unloaded", false)]
    [InlineData("active", true)]
    [InlineData("unloaded", true)]
    public async Task NativeObservedTurnCompletionSurvivesDesktopRuntimeBeforeTurnMetadata(string nativeRuntime, bool staleDesktopIdle)
    {
        await using var h = new NativePushHarness(); h.Desktop.Available = true;
        h.Reads.State = new("previous", "completed", "unloaded"); await h.Start();
        var previous = new NativePushState("previous", "completed", "idle");
        h.Desktop.Emit(DesktopObservation(h, null, previous));

        // The owner can publish runtime before its new turn/history metadata.
        // Native newest-turn summaries already identify the same running turn,
        // even when the shared reader sees process-local notLoaded metadata.
        var runningDesktop = previous.Project();
        if (!staleDesktopIdle) runningDesktop["threadRuntimeStatus"] = new JsonObject { ["type"] = "active" };
        h.Desktop.Emit(new(h.Source.Thread with { Phase = staleDesktopIdle ? "idle" : "running" },
            previous.Project(), runningDesktop, () => true, () => staleDesktopIdle));
        h.Reads.State = new("turn", "inProgress", nativeRuntime); await h.Subscriptions.RefreshAsync(Ct);

        var completed = new NativePushState("turn", "completed", "idle");
        h.Reads.State = new("turn", "completed", "unloaded"); await h.Subscriptions.RefreshAsync(Ct);
        h.Desktop.Emit(new(h.Source.Thread with { Phase = "idle" }, runningDesktop, completed.Project(), () => true, () => true));
        h.Clock.Now = h.Clock.Now.AddSeconds(5); await h.Observer.TickAsync();

        var notification = Assert.Single(h.Box.Events);
        Assert.Equal(PushProtocol.Digest("completed:chat:turn"), notification.EventId);
        Assert.True(h.Desktop.Verifications >= 2); Assert.Equal(0, h.Source.Writes);
        h.Clock.Now = h.Clock.Now.AddSeconds(10); await h.Observer.TickAsync();
        Assert.Single(h.Box.Events);
    }

    [Fact]
    public async Task CompletedNativeAndDesktopBaselinesWithoutObservedTurnProgressDoNotNotify()
    {
        await using var h = new NativePushHarness(); h.Desktop.Available = true;
        h.Reads.State = new("turn", "completed", "unloaded"); await h.Start();
        var completed = new NativePushState("turn", "completed", "idle");
        h.Desktop.Emit(DesktopObservation(h, null, completed));
        await h.Subscriptions.RefreshAsync(Ct);
        h.Clock.Now = h.Clock.Now.AddSeconds(10); await h.Observer.TickAsync();
        Assert.Empty(h.Box.Events); Assert.Equal(0, h.Source.Writes);
    }

    [Theory(Timeout = 30000)]
    [InlineData(true)]
    [InlineData(false)]
    public async Task LateNativeInvalidationRetainsANewerCompletionButClearsMetadataOnlyRefresh(bool newerCompletion)
    {
        await using var h = new NativePushHarness(); h.Desktop.Available = true;
        var ct = TestContext.Current.CancellationToken;
        var entered = Signal(); var release = Signal(); var hold = false;
        h.Subscriptions.Changed += notice =>
        {
            if (!hold || notice.Current is not null) return;
            entered.TrySetResult(); release.Task.Wait(ct);
        };
        h.Reads.State = new("previous", "completed", "unloaded"); await h.Start();
        var previous = new NativePushState("previous", "completed", "idle"); h.Desktop.Emit(DesktopObservation(h, null, previous));
        h.Reads.State = new("first", "inProgress", "unloaded"); await h.Subscriptions.RefreshAsync(Ct);
        var first = new NativePushState("first", "completed", "idle");
        h.Reads.State = new("first", "completed", "unloaded"); await h.Subscriptions.RefreshAsync(Ct);
        h.Desktop.Emit(DesktopObservation(h, previous.Project(), first));
        hold = true;
        h.Reads.State = newerCompletion ? new("second", "inProgress", "unloaded") : new(null, null, "unknown");
        var updating = h.Subscriptions.RefreshAsync(Ct);
        try
        {
            await entered.Task.WaitAsync(ct);
            var next = newerCompletion ? new NativePushState("second", "completed", "idle") : first;
            h.Desktop.Emit(DesktopObservation(h, first.Project(), next));
            h.Reads.State = new(next.TurnId, "completed", "unloaded");
        }
        finally { hold = false; release.TrySetResult(); }
        await updating;
        h.Clock.Now = h.Clock.Now.AddSeconds(5); await h.Observer.TickAsync();
        if (newerCompletion) Assert.Equal(PushProtocol.Digest("completed:chat:second"), Assert.Single(h.Box.Events).EventId);
        else Assert.Empty(h.Box.Events);
        Assert.Equal(0, h.Source.Writes);
    }

    [Theory]
    [InlineData("failure")]
    [InlineData("unknown")]
    [InlineData("newer-running")]
    [InlineData("newer-completed")]
    public async Task NativeProgressFusionDoesNotBridgeAReadGapOrANewerTurn(string change)
    {
        await using var h = new NativePushHarness(); h.Desktop.Available = true;
        h.Reads.State = new("previous", "completed", "unloaded"); await h.Start();
        var previous = new NativePushState("previous", "completed", "idle"); h.Desktop.Emit(DesktopObservation(h, null, previous));
        h.Reads.State = new("turn", "inProgress", "unloaded"); await h.Subscriptions.RefreshAsync(Ct);
        h.Reads.Fail = change == "failure";
        h.Reads.State = change == "unknown" ? new(null, null, "unknown")
            : new("newer", change == "newer-running" ? "inProgress" : "completed", "unloaded");
        await h.Subscriptions.RefreshAsync(Ct); h.Reads.Fail = false;
        if (change is "failure" or "unknown") { h.Reads.State = new("turn", "completed", "unloaded"); await h.Subscriptions.RefreshAsync(Ct); }
        var completed = new NativePushState("turn", "completed", "idle");
        h.Desktop.Emit(DesktopObservation(h, previous.Project(), completed));
        h.Desktop.Emit(DesktopObservation(h, completed.Project(), completed));
        h.Clock.Now = h.Clock.Now.AddSeconds(5); await h.Observer.TickAsync();
        Assert.Empty(h.Box.Events); Assert.Equal(0, h.Source.Writes);
    }

    [Fact]
    public async Task DesktopCompletionBeforeAnObservedNativeProgressReadReturnsStillNotifies()
    {
        await using var h = new NativePushHarness(); h.Desktop.Available = true;
        h.Reads.State = new("previous", "completed", "unloaded"); await h.Start();
        var previous = new NativePushState("previous", "completed", "idle"); h.Desktop.Emit(DesktopObservation(h, null, previous));
        var finished = new NativePushState("turn", "completed", "idle"); var first = true;
        h.Reads.Read = (_, _) =>
        {
            if (!first) return Task.FromResult(new NativePushState("turn", "completed", "unloaded"));
            first = false; h.Desktop.Emit(DesktopObservation(h, null, finished));
            return Task.FromResult(new NativePushState("turn", "inProgress", "unloaded"));
        };
        await h.Subscriptions.RefreshAsync(Ct);
        h.Clock.Now = h.Clock.Now.AddSeconds(5); await h.Observer.TickAsync();
        Assert.Equal(PushProtocol.Digest("completed:chat:turn"), Assert.Single(h.Box.Events).EventId);
        Assert.True(h.Desktop.Verifications >= 2); Assert.Equal(0, h.Source.Writes);
    }
}
