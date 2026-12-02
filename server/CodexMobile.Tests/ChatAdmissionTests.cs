using CodexMobile.Contracts;
using CodexMobile.Core;
using CodexMobile.Core.Authorization;
using CodexMobile.Core.Codex;
using CodexMobile.Core.Commands;
using CodexMobile.Core.Queues;
using Xunit;

namespace CodexMobile.Tests;

public sealed class ChatAdmissionTests
{
    [Fact(Timeout = 15000)]
    public async Task RealCommandAdmissionOnAccountChangeCannotDeadlockTheSavedQueueGateOrRotatePairing()
    {
        var ct = TestContext.Current.CancellationToken; var documents = new MemoryDocuments(); var auth = new DeviceAuthorization(documents, TimeProvider.System);
        var source = new FixtureSource(); await auth.InitializeAsync(source.Epoch, ct);
        var saved = new LegacyMobileQueue(documents); var boundary = new SourceBoundary(source, auth, saved); await boundary.EnsureAsync(ct);
        var enrollment = await auth.EnrollmentAsync(ct); var session = await auth.PairAsync(new(enrollment.Secret, "Synthetic phone", Guid.NewGuid().ToString()), boundary.Identity, ct);
        var context = new CommandAdmission(boundary, auth).Capture(source.Epoch, session.DeviceId, session.AccessToken);
        var original = new MessageRequest("saved", "Saved original", null, null, [], []);
        documents.Data["mobile-queue.json"] = SavedQueueFixture.State(SavedQueueFixture.Row(context.Scope, "chat", original));
        var page = await saved.PageAsync(context.Scope, "chat", ct); source.Epoch = "changed-source";
        var input = SavedQueueFixture.Remove(original.OperationId, page, Guid.NewGuid().ToString());
        var change = saved.RemoveAsync(context.Scope, "chat", input, context.Admit, ct);
        // A red implementation waits on its own queue gate. Keep that failed
        // test entirely in memory; never leave a native process or state lease.
        var finished = await Task.WhenAny(change, Task.Delay(TimeSpan.FromSeconds(3), ct));
        Assert.True(ReferenceEquals(change, finished), "The command admission recursively synchronized stores while holding the saved queue gate.");
        try
        {
            Assert.Equal("source_changed", (await Assert.ThrowsAsync<ApiFault>(() => change)).Code);
            var item = Assert.Single((await saved.PageAsync(context.Scope, "chat", ct)).GetProperty("items").EnumerateArray());
            Assert.Equal(original.OperationId, item.GetProperty("id").GetString());
            Assert.Equal(session.DeviceId, auth.Authorize(session.AccessToken)); await boundary.EnsureAsync(ct); Assert.Equal(source.Epoch, auth.SourceEpoch); Assert.Equal(session.DeviceId, auth.Authorize(session.AccessToken));
        }
        finally { await saved.DisposeAsync(); }
    }
}
