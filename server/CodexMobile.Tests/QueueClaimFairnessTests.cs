using System.Text.Json;
using CodexMobile.Core;
using CodexMobile.Core.Queues;
using Xunit;

namespace CodexMobile.Tests;

public sealed class QueueClaimFairnessTests
{
    [Theory(Timeout = 30000)]
    [InlineData(true, QueueEvidence.Unknown, QueueEvidence.Unknown)]
    [InlineData(false, QueueEvidence.Absent, QueueEvidence.Absent)]
    [InlineData(false, QueueEvidence.Unknown, QueueEvidence.Absent)]
    public async Task ThreeSameThreadClaimsEventuallyInspectAndSettleThirdBehindPermanentlyUnresolvedRows(bool unknownClaims, QueueEvidence first, QueueEvidence second)
    {
        var ct = TestContext.Current.CancellationToken; var documents = new MemoryDocuments(); var clock = new TestClock();
        await using var claims = new QueueClaims(documents, clock);
        foreach (var id in new[] { "a", "b", "c" })
        {
            var native = JsonSerializer.SerializeToElement(new { id, clientUserMessageId = "client-" + id, input = new[] { new { type = "text", text = "Private original " + id } } });
            var replacement = JsonSerializer.SerializeToElement(new { id = "replacement-" + id, clientUserMessageId = "replacement-client-" + id, input = Array.Empty<object>() });
            var error = await Assert.ThrowsAsync<ApiFault>(() => claims.ExecuteAsync("scope", "chat", "operation-" + id, async hooks =>
            {
                await hooks.ReserveAsync(native); await hooks.ClaimedAsync(); await hooks.ReplacingAsync(replacement);
                throw id == "c" || unknownClaims ? new ApiFault(504, "command_outcome_unknown", "Synthetic lost acknowledgement.")
                    : new ApiFault(422, "command_rejected", "Synthetic replacement refused before dispatch.");
            }, sourceEpoch: "epoch", ct: ct));
            Assert.Equal(id == "c" || unknownClaims ? "command_outcome_unknown" : "command_rejected", error.Code);
        }
        clock.Now = clock.Now.AddMinutes(1); var inspected = new List<string>();
        for (var pass = 0; pass < 4; pass++)
        {
            var count = 0;
            await claims.ReconcileAsync("scope", "chat", items =>
            {
                count++; var id = items[0].GetProperty("id").GetString()!; inspected.Add(id);
                Assert.Equal("replacement-" + id, items[1].GetProperty("id").GetString());
                return Task.FromResult(id == "a" ? first : id == "b" ? second : QueueEvidence.Delivered);
            }, () => Task.CompletedTask, "epoch", ct: ct);
            Assert.InRange(count, 0, 2); clock.Now = clock.Now.AddSeconds(6);
        }
        Assert.Contains("c", inspected);
        var receipt = Assert.Single(await claims.ResolutionsAsync("scope", "chat", "epoch", ct), row => row.OperationId == "operation-c");
        Assert.Equal("delivered", receipt.Outcome);
        var remaining = await claims.PageAsync("scope", "chat", "epoch", ct);
        Assert.Equal(2, remaining.Length); Assert.All(remaining, row => Assert.Equal(unknownClaims ? "uncertain" : "queued", row.State));
        await using var restarted = new QueueClaims(documents, clock);
        Assert.Equal("delivered", Assert.Single(await restarted.ResolutionsAsync("scope", "chat", "epoch", ct), row => row.OperationId == "operation-c").Outcome);
        Assert.Equal(2, (await restarted.PageAsync("scope", "chat", "epoch", ct)).Length);
    }

    [Fact(Timeout = 30000)]
    public async Task CachedUnknownInspectionsCannotConsumeEverySlotBeforeThirdClaimInspection()
    {
        var ct = TestContext.Current.CancellationToken; var documents = new MemoryDocuments(); var clock = new TestClock();
        await using var claims = new QueueClaims(documents, clock);
        foreach (var id in new[] { "a", "b", "c" })
        {
            var native = JsonSerializer.SerializeToElement(new { id, clientUserMessageId = "client-" + id, input = new[] { new { type = "text", text = "Private original " + id } } });
            await Assert.ThrowsAsync<ApiFault>(() => claims.ExecuteAsync("scope", "chat", "operation-" + id, async hooks =>
            {
                await hooks.ReserveAsync(native); await hooks.ClaimedAsync();
                throw new ApiFault(504, "command_outcome_unknown", "Synthetic lost acknowledgement.");
            }, sourceEpoch: "epoch", ct: ct));
        }
        clock.Now = clock.Now.AddMinutes(1); var inspected = new List<string>();
        for (var pass = 0; pass < 3; pass++)
        {
            var count = 0;
            await claims.ReconcileAsync("scope", "chat", items =>
            {
                count++; var id = items[0].GetProperty("id").GetString()!; inspected.Add(id);
                return Task.FromResult(id == "c" ? QueueEvidence.Delivered : QueueEvidence.Unknown);
            }, () => Task.CompletedTask, "epoch", ct: ct);
            Assert.InRange(count, 0, 2);
        }
        Assert.Equal(new[] { "a", "b", "c" }, inspected);
        Assert.Equal("delivered", Assert.Single(await claims.ResolutionsAsync("scope", "chat", "epoch", ct)).Outcome);
        Assert.Equal(2, (await claims.PageAsync("scope", "chat", "epoch", ct)).Length);
    }
}
