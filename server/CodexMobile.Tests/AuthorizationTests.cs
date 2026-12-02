using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CodexMobile.Contracts;
using CodexMobile.Core;
using CodexMobile.Core.Authorization;
using Xunit;

namespace CodexMobile.Tests;

public sealed class AuthorizationTests
{
    private static Identity Identity(DeviceAuthorization auth) => new(1, auth.Identity.ServerId, auth.Identity.AccountEpoch, new());
    private static async Task<DeviceSession> Pair(DeviceAuthorization auth)
    {
        var enrollment = await auth.EnrollmentAsync(cancellationToken: TestContext.Current.CancellationToken);
        return await auth.PairAsync(new(enrollment.Secret, "Fixture phone", Guid.NewGuid().ToString()), Identity(auth), cancellationToken: TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task LegacyDeviceKeysAndUnknownFieldsSurviveSourceChangeAndRestart()
    {
        var store = new MemoryDocuments(); var clock = new TestClock();
        const string refresh = "synthetic-permanent-device-credential";
        var hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(refresh)));
        store.Data["devices.json"] = JsonSerializer.SerializeToUtf8Bytes(new
        {
            schema = 1, serverId = "legacy-host", accountEpoch = "legacy-device-scope", sourceEpoch = "source-before",
            retainedFutureField = "keep", devices = new[] { new { id = Guid.NewGuid().ToString(), name = "Fixture", accessHash = hash, refreshHash = hash, accessExpiresAt = 0L, refreshExpiresAt = 0L, revoked = false, keep = 17 } },
            enrollments = Array.Empty<object>()
        }, ApiJson.Wire);
        var auth = new DeviceAuthorization(store, clock); await auth.InitializeAsync(cancellationToken: TestContext.Current.CancellationToken);
        await auth.SetSourceEpochAsync("new-workspace", cancellationToken: TestContext.Current.CancellationToken);
        var restarted = new DeviceAuthorization(store, clock); await restarted.InitializeAsync(cancellationToken: TestContext.Current.CancellationToken);
        var result = await restarted.RefreshAsync(new(refresh, Guid.NewGuid().ToString()), Identity(restarted), cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal("legacy-host", result.ServerId); Assert.Equal("legacy-device-scope", result.AccountEpoch);
        Assert.Equal(refresh, result.RefreshToken); Assert.Equal(DeviceAuthorization.PermanentDeviceExpiry, result.RefreshExpiresAt);
        using var persisted = JsonDocument.Parse(store.Data["devices.json"]);
        Assert.Equal("keep", persisted.RootElement.GetProperty("retainedFutureField").GetString());
        Assert.Equal(17, persisted.RootElement.GetProperty("devices")[0].GetProperty("keep").GetInt32());
    }

    [Fact]
    public async Task LostPairAcknowledgementReusesResultButChangedPayloadConflicts()
    {
        var auth = new DeviceAuthorization(new MemoryDocuments(), new TestClock()); await auth.InitializeAsync(cancellationToken: TestContext.Current.CancellationToken);
        var enrollment = await auth.EnrollmentAsync(cancellationToken: TestContext.Current.CancellationToken); var request = new PairRequest(enrollment.Secret, "Fixture", Guid.NewGuid().ToString());
        var first = await auth.PairAsync(request, Identity(auth), cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(first, await auth.PairAsync(request, Identity(auth), cancellationToken: TestContext.Current.CancellationToken)); Assert.Single(auth.Devices());
        var conflict = await Assert.ThrowsAsync<ApiFault>(() => auth.PairAsync(request with { DeviceName = "Changed" }, Identity(auth), cancellationToken: TestContext.Current.CancellationToken));
        Assert.Equal("operation_conflict", conflict.Code);
        var consumed = await Assert.ThrowsAsync<ApiFault>(() => auth.PairAsync(request with { OperationId = Guid.NewGuid().ToString() }, Identity(auth), cancellationToken: TestContext.Current.CancellationToken));
        Assert.Equal("enrollment_invalid", consumed.Code);
    }

    [Fact]
    public async Task RefreshKeepsPermanentKeyAndExpiresOnlyAccess()
    {
        var clock = new TestClock(); var auth = new DeviceAuthorization(new MemoryDocuments(), clock); await auth.InitializeAsync(cancellationToken: TestContext.Current.CancellationToken);
        var first = await Pair(auth); Assert.Equal(first.DeviceId, auth.Authorize(first.AccessToken));
        clock.Now += TimeSpan.FromMinutes(6);
        Assert.Equal("access_expired", Assert.Throws<ApiFault>(() => auth.Authorize(first.AccessToken)).Code);
        var request = new RefreshRequest(first.RefreshToken, Guid.NewGuid().ToString());
        var next = await auth.RefreshAsync(request, Identity(auth), cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(first.RefreshToken, next.RefreshToken); Assert.NotEqual(first.AccessToken, next.AccessToken);
        Assert.Equal(next, await auth.RefreshAsync(request, Identity(auth), cancellationToken: TestContext.Current.CancellationToken));
        await auth.RevokeAsync(first.DeviceId, cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal("device_revoked", Assert.Throws<ApiFault>(() => auth.Authorize(next.AccessToken)).Code);
        Assert.Equal("device_revoked", (await Assert.ThrowsAsync<ApiFault>(() => auth.RefreshAsync(request, Identity(auth), cancellationToken: TestContext.Current.CancellationToken))).Code);
    }

    [Fact]
    public async Task FailedAuthorizationCommitNeverPublishesAndFailedRevocationFailsClosed()
    {
        var store = new MemoryDocuments(); var clock = new TestClock(); var auth = new DeviceAuthorization(store, clock); await auth.InitializeAsync(cancellationToken: TestContext.Current.CancellationToken);
        var enrollment = await auth.EnrollmentAsync(cancellationToken: TestContext.Current.CancellationToken); var before = store.Data["devices.json"].ToArray();
        var request = new PairRequest(enrollment.Secret, "Fixture", Guid.NewGuid().ToString()); store.RefuseWrites = true;
        Assert.Equal("auth_storage_unavailable", (await Assert.ThrowsAsync<ApiFault>(() => auth.PairAsync(request, Identity(auth), cancellationToken: TestContext.Current.CancellationToken))).Code);
        Assert.Empty(auth.Devices()); Assert.Equal(before, store.Data["devices.json"]);
        store.RefuseWrites = false; var result = await auth.PairAsync(request, Identity(auth), cancellationToken: TestContext.Current.CancellationToken);
        store.RefuseWrites = true; await Assert.ThrowsAsync<ApiFault>(() => auth.RevokeAsync(result.DeviceId, cancellationToken: TestContext.Current.CancellationToken));
        Assert.Equal("device_revoked", Assert.Throws<ApiFault>(() => auth.Authorize(result.AccessToken)).Code);
        store.RefuseWrites = false; await auth.RevokeAsync(result.DeviceId, cancellationToken: TestContext.Current.CancellationToken);
        var restarted = new DeviceAuthorization(store, clock); await restarted.InitializeAsync(cancellationToken: TestContext.Current.CancellationToken); Assert.Empty(restarted.Devices());
    }

    [Fact]
    public async Task AnonymousLoginExhaustionCannotStarveKnownDevicesBehindSameProxy()
    {
        var auth = new DeviceAuthorization(new MemoryDocuments(), new TestClock()); await auth.InitializeAsync(cancellationToken: TestContext.Current.CancellationToken); var session = await Pair(auth);
        for (var i = 0; i < 30; i++) Assert.Throws<ApiFault>(() => auth.AdmitRefresh("proxy", new("not-a-device", Guid.NewGuid().ToString())));
        auth.AdmitRefresh("proxy", new(session.RefreshToken, Guid.NewGuid().ToString()));
        auth.AdmitPair("proxy", new((await auth.EnrollmentAsync(cancellationToken: TestContext.Current.CancellationToken)).Secret, "Other fixture", Guid.NewGuid().ToString()));
    }

    [Fact]
    public async Task RateWindowAdvancementDoesNotAgeDeviceCredentials()
    {
        var clock = new TestClock();
        var rateClock = new TestClock();
        var auth = new DeviceAuthorization(new MemoryDocuments(), clock, rateClock);
        await auth.InitializeAsync(cancellationToken: TestContext.Current.CancellationToken);
        var session = await Pair(auth);

        auth.Rate("fixture", 1);
        rateClock.Now += TimeSpan.FromMilliseconds(DeviceAuthorization.RateWindowMs - 1);
        Assert.Equal("rate_limited", Assert.Throws<ApiFault>(() => auth.Rate("fixture", 1)).Code);
        rateClock.Now += TimeSpan.FromMilliseconds(1);
        auth.Rate("fixture", 1);

        rateClock.Now += TimeSpan.FromMinutes(6);
        Assert.Equal(session.DeviceId, auth.Authorize(session.AccessToken));
        clock.Now += TimeSpan.FromMilliseconds(DeviceAuthorization.AccessLifetimeMs);
        Assert.Equal("access_expired", Assert.Throws<ApiFault>(() => auth.Authorize(session.AccessToken)).Code);
    }

    [Fact]
    public async Task MalformedOrFutureStateIsPreservedForExplicitRecovery()
    {
        var store = new MemoryDocuments(); store.Data["devices.json"] = Encoding.UTF8.GetBytes("{\"schema\":99}"); var before = store.Data["devices.json"].ToArray();
        await Assert.ThrowsAnyAsync<Exception>(() => new DeviceAuthorization(store, new TestClock()).InitializeAsync(cancellationToken: TestContext.Current.CancellationToken));
        Assert.Equal(before, store.Data["devices.json"]);
    }
}
