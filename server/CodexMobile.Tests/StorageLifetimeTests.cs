using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using CodexMobile.Contracts;
using CodexMobile.Core;
using CodexMobile.Core.Codex;
using CodexMobile.Core.Commands;
using CodexMobile.Core.Persistence;
using CodexMobile.Core.Storage;
using CodexMobile.Infrastructure.Codex;
using CodexMobile.Infrastructure.Persistence;
using CodexMobile.Server.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Time.Testing;
using Microsoft.Data.Sqlite;
using System.Diagnostics;
using Xunit;

namespace CodexMobile.Tests;

internal sealed class HoldingStorageDocuments : IPrivateDocuments
{
    internal int Reads, Writes;
    internal TaskCompletionSource Entered = new(TaskCreationOptions.RunContinuationsAsynchronously), Release = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public async Task<byte[]?> ReadAsync(string name, int maximum, CancellationToken ct = default) { if (Interlocked.Increment(ref Reads) == 1) { Entered.TrySetResult(); await Release.Task; } return null; }
    public Task WriteAsync(string name, ReadOnlyMemory<byte> bytes, CancellationToken ct = default) { Interlocked.Increment(ref Writes); throw new InvalidOperationException("Diagnostics cannot write private state."); }
}
internal sealed class HoldingStoragePruner : ITransientStorage
{
    internal int Calls;
    internal TaskCompletionSource Entered = new(TaskCreationOptions.RunContinuationsAsynchronously), Release = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public void Prune() { Interlocked.Increment(ref Calls); Entered.TrySetResult(); Release.Task.GetAwaiter().GetResult(); }
}
internal sealed class FailingStorageReader : IStorageIndexesReader
{
    public Task<StorageIndexes> ReadAsync(CancellationToken ct = default) => throw new InvalidOperationException();
    public ValueTask DisposeAsync() => throw new IOException("Synthetic diagnostic drain failure.");
}
internal sealed class HoldingStorageSource : ICodexSource
{
    internal BlockedSourceResource Cleanup { get; } = new();
    public Capabilities Capabilities => new(); public SourceHealth Health => new("ready", null);
    public Task<string> IdentityAsync(CancellationToken ct) => Task.FromResult("synthetic");
    public ValueTask DisposeAsync() => Cleanup.DisposeAsync();
}
internal sealed class StorageTimerClock : TimeProvider
{
    internal TaskCompletionSource<Timer> Created { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    internal TaskCompletionSource<Timer> HistoryCreated { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    // Each observed timer is independently controlled because the history and
    // push tests need to run an exact tick while unrelated workers stay idle.
    internal sealed class Timer(TimerCallback callback, object? state) : ITimer
    {
        private readonly FakeTimeProvider clock = new();
        private ITimer? timer;
        internal bool Disposed { get; private set; }
        internal TimeSpan Due { get; private set; }
        internal TimeSpan Period { get; private set; }
        public bool Change(TimeSpan due, TimeSpan period)
        {
            if (Disposed) return false;
            Due = due; Period = period;
            if (timer is not null) return timer.Change(due, period);
            timer = clock.CreateTimer(callback, state, due, period);
            return true;
        }
        internal void Advance(TimeSpan duration) => clock.Advance(duration);
        internal void Fire() => Advance(Period);
        public void Dispose() { Disposed = true; timer?.Dispose(); }
        public ValueTask DisposeAsync() { Dispose(); return ValueTask.CompletedTask; }
    }
    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    { var timer = new Timer(callback, state); timer.Change(dueTime, period); if (period == TimeSpan.FromMinutes(1)) Created.TrySetResult(timer); if (period == TimeSpan.FromSeconds(2)) HistoryCreated.TrySetResult(timer); return timer; }
}

public sealed class StorageLifetimeTests
{
    [Fact(Timeout = 30000)]
    public async Task DiagnosticRejectionOfWalModeCannotCreateSidecarsOrModifyPrivateArchiveBytes()
    {
        var ct = TestContext.Current.CancellationToken; using var home = new TestDirectory(); var documents = new PrivateDocuments(home.Root); var database = Path.Combine(home.Root, "operations.archive.sqlite");
        using (var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = database, Pooling = false }.ToString()))
        { db.Open(); using var setup = db.CreateCommand(); setup.CommandText = "PRAGMA journal_mode=WAL; PRAGMA user_version=1; CREATE TABLE metadata(kind TEXT); INSERT INTO metadata VALUES('operations'); CREATE TABLE receipts(key TEXT);"; setup.ExecuteNonQuery(); }
        await documents.WriteAsync("operations.json", Encoding.UTF8.GetBytes("{\"schema\":2,\"archive\":1,\"rows\":{}}"), ct); var before = await File.ReadAllBytesAsync(database, ct); var files = Directory.GetFiles(home.Root).Order(StringComparer.Ordinal).ToArray();
        await using var reader = new StorageIndexReader(documents, home.Root); var result = await reader.ReadAsync(ct); Assert.False(result.Journals.Operations.Available); Assert.Equal("archive_unavailable", result.Journals.Operations.Reason);
        Assert.Equal(before, await File.ReadAllBytesAsync(database, ct)); Assert.Equal(files, Directory.GetFiles(home.Root).Order(StringComparer.Ordinal).ToArray());
    }
    [Fact(Timeout = 30000)]
    public async Task HostedStorageTimerUsesTheSharedOwnedPassAndStopsSchedulingBeforeItsStateDrain()
    {
        var ct = TestContext.Current.CancellationToken; var clock = new StorageTimerClock(); var pruner = new HoldingStoragePruner();
        await using var server = new ServerFixture { Maintenance = true, ConfigureServices = services => { services.RemoveAll<TimeProvider>(); services.AddSingleton<TimeProvider>(clock); services.AddSingleton<ITransientStorage>(pruner); } }; using var client = server.Pc();
        var timer = await clock.Created.Task.WaitAsync(ct); Assert.Equal(TimeSpan.FromMinutes(1), timer.Due); Assert.Equal(TimeSpan.FromMinutes(1), timer.Period); Assert.Equal(0, pruner.Calls);
        Task? closing = null;
        try
        {
            timer.Advance(TimeSpan.FromMinutes(1) - TimeSpan.FromMilliseconds(1)); Assert.False(pruner.Entered.Task.IsCompleted);
            timer.Advance(TimeSpan.FromMilliseconds(1)); await pruner.Entered.Task.WaitAsync(ct); var pass = server.Services.GetRequiredService<StorageMaintenance>().RunAsync(ct); Assert.Equal(1, pruner.Calls);
            var worker = Assert.Single(server.Services.GetServices<IHostedService>(), service => service.GetType().Name == "StorageWorker"); await worker.StopAsync(ct); Assert.True(timer.Disposed); Assert.False(pass.IsCompleted);
            timer.Advance(TimeSpan.FromMinutes(1)); closing = server.Services.GetRequiredService<ServerLifetime>().DisposeAsync().AsTask(); Assert.False(closing.IsCompleted); pruner.Release.TrySetResult(); Assert.Equal(new StorageMaintenanceResult(0, 0, 0), await pass); await closing; Assert.Equal(1, pruner.Calls);
        }
        finally { pruner.Release.TrySetResult(); if (closing is not null) await closing; }
    }
    [Fact(Timeout = 30000)]
    public async Task DiagnosticDrainFailureStillAttemptsAndAwaitsEverySourceCleanupBeforeReleasingTheStateLease()
    {
        var ct = TestContext.Current.CancellationToken; using var home = new TestDirectory(); var documents = new PrivateDocuments(home.Root); var source = new HoldingStorageSource();
        var lifetime = new ServerLifetime(new ServerSettings { StateDirectory = home.Root, Port = 17900 }, documents, new CodexMobile.Core.Authorization.DeviceAuthorization(documents, new TestClock()), source, storageReader: new FailingStorageReader());
        await lifetime.StartAsync(ct); var closing = lifetime.StopAsync(ct);
        try
        {
            // Bound the red path without leaving an uncooperative source task:
            // cleanup must be invoked before the failed first stage can finish.
            await Task.WhenAny(source.Cleanup.Started.Task, closing); Assert.True(source.Cleanup.Started.Task.IsCompletedSuccessfully, "Diagnostic failure skipped source cleanup."); Assert.False(closing.IsCompleted);
            await Assert.ThrowsAsync<IOException>(() => StateLease.AcquireAsync(home.Root, 17900, ct)); source.Cleanup.Release.TrySetResult();
            var error = await Assert.ThrowsAsync<IOException>(() => closing); Assert.Equal("Synthetic diagnostic drain failure.", error.Message); Assert.Equal(1, source.Cleanup.Disposals);
            await using var next = await StateLease.AcquireAsync(home.Root, 17900, ct);
        }
        finally { source.Cleanup.Release.TrySetResult(); await closing.ContinueWith(_ => { }, CancellationToken.None); }
    }
    [Fact(Timeout = 30000)]
    public async Task RealDiagnosticSqliteVmBudgetInterruptsExpensivePrivateViewsWithoutMutatingThemAndRecovers()
    {
        var ct = TestContext.Current.CancellationToken; using var home = new TestDirectory(); var documents = new PrivateDocuments(home.Root); var database = Path.Combine(home.Root, "operations.archive.sqlite");
        using (var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = database, Pooling = false }.ToString()))
        {
            db.Open(); using var setup = db.CreateCommand(); setup.CommandText = "PRAGMA user_version=1; PRAGMA journal_mode=DELETE; CREATE TABLE metadata(kind TEXT); INSERT INTO metadata VALUES('operations'); CREATE VIEW receipts AS WITH RECURSIVE counter(x) AS (VALUES(1) UNION ALL SELECT x+1 FROM counter WHERE x<1000000000) SELECT x FROM counter;"; setup.ExecuteNonQuery();
        }
        await documents.WriteAsync("operations.json", Encoding.UTF8.GetBytes("{\"schema\":2,\"archive\":1,\"rows\":{}}"), ct); var before = await File.ReadAllBytesAsync(database, ct);
        await using var reader = new StorageIndexReader(documents, home.Root); var watch = Stopwatch.StartNew(); var pending = reader.ReadAsync(ct); var result = await pending; await reader.DisposeAsync();
        Assert.False(result.Journals.Operations.Available); Assert.Equal("archive_unavailable", result.Journals.Operations.Reason); Assert.True(watch.Elapsed < TimeSpan.FromSeconds(8), "The SQLite VM exceeded its owned diagnostic budget."); Assert.Equal(before, await File.ReadAllBytesAsync(database, ct));
        using (var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = database, Pooling = false }.ToString())) { db.Open(); using var setup = db.CreateCommand(); setup.CommandText = "DROP VIEW receipts; CREATE TABLE receipts(key TEXT);"; setup.ExecuteNonQuery(); }
        await using var repaired = new StorageIndexReader(documents, home.Root); Assert.True((await repaired.ReadAsync(ct)).Journals.Operations.Available);
    }
    [Fact(Timeout = 30000)]
    public async Task DiagnosticsCoalesceDetachedWaitersCloseAdmissionAndDrainWithoutReadingOrWritingAnyNativeState()
    {
        var ct = TestContext.Current.CancellationToken; using var home = new TestDirectory(); Directory.CreateDirectory(home.Root); var documents = new HoldingStorageDocuments(); await using var reader = new StorageIndexReader(documents, home.Root);
        using var canceled = CancellationTokenSource.CreateLinkedTokenSource(ct); var first = reader.ReadAsync(canceled.Token);
        try
        {
            await documents.Entered.Task.WaitAsync(ct); var joined = reader.ReadAsync(ct); canceled.Cancel(); await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);
            var closing = reader.DisposeAsync().AsTask(); Assert.False(closing.IsCompleted); Assert.Equal("server_closing", Assert.Throws<ApiFault>(() => { _ = reader.ReadAsync(ct); }).Code);
            documents.Release.TrySetResult(); var result = await joined; await closing; Assert.True(result.Journals.Operations.Available); Assert.Equal(4, documents.Reads); Assert.Equal(0, documents.Writes);
        }
        finally { documents.Release.TrySetResult(); }
    }
    [Fact(Timeout = 30000)]
    public async Task PcStorageStatusNeedsOnlyLocalAdminAndRemainsReadOnlyWhileTheNativeSourceIsUnavailable()
    {
        var ct = TestContext.Current.CancellationToken; using var json = JsonDocument.Parse("{\"unavailable\":true}"); var source = new StorageFixtureSource(json.RootElement); using var home = new TestDirectory(); var state = Path.Combine(home.Root, "state"); Directory.CreateDirectory(state);
        const string metadata = "{\"schema\":1,\"entries\":{\"private-operation\":{\"data\":{\"size\":7,\"name\":\"PRIVATE_FILENAME\"}}}}"; await File.WriteAllTextAsync(Path.Combine(state, "uploads.json"), metadata, ct);
        await using var server = new ServerFixture { OverrideSource = source, StateDirectory = state }; server.UseRealHttp(); using var pc = server.Pc(); using var anonymous = server.CreateClient();
        using var denied = await anonymous.GetAsync("/internal/storage", ct); Assert.Equal(401, (int)denied.StatusCode);
        using var forged = server.Pc(); forged.DefaultRequestHeaders.Add("x-fixture-remote", "true"); forged.DefaultRequestHeaders.Add("x-forwarded-for", "127.0.0.1"); using var refused = await forged.GetAsync("/internal/storage", ct); Assert.Equal(401, (int)refused.StatusCode);
        pc.DefaultRequestHeaders.Authorization = new("Bearer", "synthetic-stale-access"); using var response = await pc.GetAsync("/internal/storage", ct); response.EnsureSuccessStatusCode(); var text = await response.Content.ReadAsStringAsync(ct); using var report = JsonDocument.Parse(text);
        Assert.Equal(1, report.RootElement.GetProperty("storage").GetProperty("uploads").GetProperty("counts").GetProperty("completedFiles").GetInt32()); Assert.DoesNotContain("PRIVATE_FILENAME", text, StringComparison.Ordinal); Assert.DoesNotContain("private-operation", text, StringComparison.Ordinal);
        Assert.Equal(metadata, await File.ReadAllTextAsync(Path.Combine(state, "uploads.json"), ct)); Assert.Equal(0, source.Reads); Assert.Equal(0, source.Inspections);
        using var health = await anonymous.GetAsync("/healthz", ct); health.EnsureSuccessStatusCode();
    }
    [Fact(Timeout = 60000)]
    public async Task StorageShutdownDrainsItsOwnedPassUnderTheLeaseAndClosesCapturedNativeWriterAuthoritySynchronously()
    {
        var ct = TestContext.Current.CancellationToken; using var cases = await NativeQueueCommandTests.Cases(ct); var row = cases.RootElement.EnumerateArray().First(value => value.GetProperty("route").GetString() == "desktop" && value.GetProperty("operation").GetString() == "enqueue" && value.GetProperty("config").GetProperty("name").GetString() == "active");
        await using var peer = new NativeQueueCommandPeer(row); var source = new NativeCodexSource(peer.Native.Context, peer.Status, peer.Native.Clock, uploads: true, messages: peer.Messages, queues: peer.Queues); var pruner = new HoldingStoragePruner();
        await using var server = new ServerFixture { OverrideSource = source, ConfigureServices = services => services.AddSingleton<ITransientStorage>(pruner) }; server.UseRealHttp(); var (phone, _) = await server.Phone(); using var client = phone;
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); peer.BeforeSet = async (_, token) => { entered.TrySetResult(); await release.Task.WaitAsync(token); };
        var sending = client.PostAsJsonAsync("/v1/threads/chat/messages", new MessageRequest(Guid.NewGuid().ToString(), "Never dispatch after host close", null, null, [], [], Delivery: "queue"), ApiJson.Wire, ct);
        Task? closing = null;
        try
        {
            await entered.Task.WaitAsync(ct); var maintenance = server.Services.GetRequiredService<StorageMaintenance>(); using var canceled = CancellationTokenSource.CreateLinkedTokenSource(ct); var first = maintenance.RunAsync(canceled.Token); await pruner.Entered.Task.WaitAsync(ct); var joined = maintenance.RunAsync(ct);
            canceled.Cancel(); await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first); Assert.Equal(1, pruner.Calls);
            closing = server.Services.GetRequiredService<ServerLifetime>().DisposeAsync().AsTask(); Assert.False(closing.IsCompleted);
            Assert.Equal("server_closing", Assert.Throws<ApiFault>(() => { _ = maintenance.RunAsync(ct); }).Code);
            // A held native read remains usable until maintenance drains. It is
            // the captured runtime authority, not premature source disposal,
            // that must reject the already prepared coordinator write.
            _ = await source.IdentityAsync(ct); release.TrySetResult(); using var response = await sending; Assert.False(response.IsSuccessStatusCode); Assert.DoesNotContain(peer.Writes, write => NativeQueueCommandPeer.Element(write).GetProperty("method").GetString() == "set");
            var settings = server.Services.GetRequiredService<ServerSettings>(); await Assert.ThrowsAsync<IOException>(() => StateLease.AcquireAsync(settings.StateDirectory, settings.Port, ct));
            pruner.Release.TrySetResult(); var result = await joined; Assert.Equal(new StorageMaintenanceResult(0, 0, 0), result); await closing;
            await using var reacquired = await StateLease.AcquireAsync(settings.StateDirectory, settings.Port, ct); Assert.Equal(1, pruner.Calls);
        }
        finally { release.TrySetResult(); pruner.Release.TrySetResult(); if (closing is not null) await closing; }
    }
}
