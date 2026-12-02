using System.Net;
using System.Net.Http.Json;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using CodexMobile.Contracts;
using CodexMobile.Core;
using CodexMobile.Core.Authorization;
using CodexMobile.Core.Hosting;
using CodexMobile.Host;
using CodexMobile.Infrastructure.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Xunit;

namespace CodexMobile.Tests;

public sealed class DesktopApplicationTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static TaskCompletionSource Signal() => new(TaskCreationOptions.RunContinuationsAsynchronously);
    private sealed class Port : IDesktopApplicationHost
    {
        public bool Configured { get; init; } = true;
        public string Host { get; } = Guid.NewGuid().ToString();
        public int Reads, Starts;
        public List<string> Operations { get; } = [];
        public TaskCompletionSource Entered { get; } = Signal();
        public TaskCompletionSource Admitted { get; } = Signal();
        public TaskCompletionSource ReadEntered { get; } = Signal();
        public TaskCompletionSource? BeforeAdmission, AfterAdmission, Reading;
        public bool Uncertain;
        public async Task<DesktopApplicationStatus> ReadAsync(CancellationToken ct)
        { Interlocked.Increment(ref Reads); ReadEntered.TrySetResult(); if (Reading is not null) await Reading.Task.WaitAsync(ct); return new(1, true, false, Host, true, null); }
        public async Task<DesktopApplicationResult> StartAsync(DesktopApplicationStart request, string privateOperation, Action admit, CancellationToken ct)
        {
            Entered.TrySetResult(); if (BeforeAdmission is not null) await BeforeAdmission.Task.WaitAsync(ct);
            admit(); Interlocked.Increment(ref Starts); lock (Operations) Operations.Add(privateOperation);
            Admitted.TrySetResult();
            if (AfterAdmission is not null) await AfterAdmission.Task.WaitAsync(ct);
            return new(request.OperationId, Uncertain ? "uncertain" : "accepted", Uncertain ? null : true);
        }
    }
    private static ServerFixture Fixture(Port port, TestClock? clock = null) => new() { ConfigureServices = services =>
    {
        services.RemoveAll<IDesktopApplicationHost>(); services.AddSingleton<IDesktopApplicationHost>(port);
        if (clock is not null) { services.RemoveAll<TimeProvider>(); services.AddSingleton<TimeProvider>(clock); }
    } };

    [Fact]
    public async Task OfflinePcRefreshRetainsPermanentPhoneKeyAndEnablesOnlyDesktopActivation()
    {
        var port = new Port(); var clock = new TestClock(); await using var fixture = Fixture(port, clock);
        var (phone, original) = await fixture.Phone(); using var client = phone;
        fixture.Source.Available = false; clock.Now += TimeSpan.FromMinutes(6);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/v1/desktop", Ct)).StatusCode);
        var response = await client.PostAsJsonAsync("/v1/auth/refresh", new RefreshRequest(original.RefreshToken, Guid.NewGuid().ToString()), Ct); response.EnsureSuccessStatusCode();
        var refreshed = (await response.Content.ReadFromJsonAsync<DeviceSession>(Ct))!;
        Assert.Equal(original.RefreshToken, refreshed.RefreshToken); Assert.Equal(original.ServerId, refreshed.ServerId); Assert.Equal(original.AccountEpoch, refreshed.AccountEpoch);
        client.DefaultRequestHeaders.Authorization = new("Bearer", refreshed.AccessToken);
        var status = (await client.GetFromJsonAsync<DesktopApplicationStatus>("/v1/desktop", Ct))!;
        Assert.True(status.Supported); Assert.True(status.CanStart); Assert.Equal(0, port.Starts);
        var input = new DesktopApplicationStart(Guid.NewGuid().ToString(), status.HostInstance!);
        var started = await client.PostAsJsonAsync("/v1/desktop/start", input, Ct); started.EnsureSuccessStatusCode();
        Assert.Equal(new(input.OperationId, "accepted", true), await started.Content.ReadFromJsonAsync<DesktopApplicationResult>(Ct)); Assert.Equal(1, port.Starts);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await client.GetAsync("/v1/session", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.PostAsJsonAsync("/v1/auth/refresh", new RefreshRequest(new string('x', 43), Guid.NewGuid().ToString()), Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsync("/v1/auth/logout", null, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.PostAsJsonAsync("/v1/auth/refresh", new RefreshRequest(original.RefreshToken, Guid.NewGuid().ToString()), Ct)).StatusCode);
    }

    [Fact]
    public async Task DirectServerKeepsLegacyRefreshBoundaryAndTruthfulUnsupportedDesktopStatus()
    {
        await using var fixture = new ServerFixture(); var (phone, session) = await fixture.Phone(); using var client = phone;
        var status = (await client.GetFromJsonAsync<DesktopApplicationStatus>("/v1/desktop", Ct))!;
        Assert.False(status.Supported); Assert.False(status.CanStart); Assert.Null(status.HostInstance);
        fixture.Source.Available = false;
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await client.PostAsJsonAsync("/v1/auth/refresh", new RefreshRequest(session.RefreshToken, Guid.NewGuid().ToString()), Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotImplemented, (await client.PostAsJsonAsync("/v1/desktop/start", new DesktopApplicationStart(Guid.NewGuid().ToString(), Guid.NewGuid().ToString()), Ct)).StatusCode);
    }

    [Fact]
    public async Task DesktopHttpRequiresDeviceAuthorityAndClosedBoundedFields()
    {
        var port = new Port(); await using var fixture = Fixture(port); using var anonymous = fixture.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/v1/desktop", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.PostAsJsonAsync("/v1/desktop/start", new { }, Ct)).StatusCode);
        using var pc = fixture.Pc(); Assert.Equal(HttpStatusCode.Unauthorized, (await pc.GetAsync("/v1/desktop", Ct)).StatusCode);
        var (phone, _) = await fixture.Phone(); using var client = phone;
        foreach (var body in new[] { "{}", "null", "[]", "{\"operationId\":null,\"expectedHost\":\"" + port.Host + "\"}", "{\"operationId\":\"bad\",\"expectedHost\":\"bad\"}",
            JsonSerializer.Serialize(new { operationId = Guid.NewGuid().ToString(), expectedHost = port.Host, command = "turn/start" }),
            "{\"operationId\":\"" + Guid.NewGuid() + "\",\"operationId\":\"" + Guid.NewGuid() + "\",\"expectedHost\":\"" + port.Host + "\"}" })
            Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsync("/v1/desktop/start", new StringContent(body, Encoding.UTF8, "application/json"), Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, (await client.PostAsync("/v1/desktop/start", new StringContent(new string(' ', 1025), Encoding.UTF8, "application/json"), Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync("/v1/desktop?command=start", Ct)).StatusCode);
        Assert.Equal(0, port.Starts);
    }

    [Fact]
    public async Task ConcurrentAndDisconnectedCallersReuseOneScopedActivationAndExactUncertainOutcome()
    {
        var port = new Port { AfterAdmission = Signal(), Uncertain = true }; await using var app = new DesktopApplication(port);
        var request = new DesktopApplicationStart(Guid.NewGuid().ToString(), port.Host); using var cancel = new CancellationTokenSource();
        var abandoned = app.StartAsync(request, "phone-a", () => { }, cancel.Token); await port.Entered.Task.WaitAsync(Ct); cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => abandoned);
        var retained = app.StartAsync(request, "phone-a", () => { }, Ct); port.AfterAdmission.SetResult();
        var result = await retained; Assert.Equal("uncertain", result.Status); Assert.Equal(result, await app.StartAsync(request, "phone-a", () => { }, Ct)); Assert.Equal(1, port.Starts);
        await app.StartAsync(request, "phone-b", () => { }, Ct); Assert.Equal(2, port.Starts); Assert.NotEqual(port.Operations[0], port.Operations[1]);
        var conflict = await Assert.ThrowsAsync<ApiFault>(() => app.StartAsync(request with { ExpectedHost = Guid.NewGuid().ToString() }, "phone-a", () => { }, Ct)); Assert.Equal("operation_conflict", conflict.Code);
    }

    [Fact]
    public async Task RevokedPhoneCannotCrossAQueuedFinalActivationBoundary()
    {
        var port = new Port { BeforeAdmission = Signal() }; await using var fixture = Fixture(port); var (phone, _) = await fixture.Phone(); using var client = phone;
        var start = client.PostAsJsonAsync("/v1/desktop/start", new DesktopApplicationStart(Guid.NewGuid().ToString(), port.Host), Ct);
        await port.Entered.Task.WaitAsync(Ct); Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsync("/v1/auth/logout", null, Ct)).StatusCode);
        port.BeforeAdmission.SetResult(); Assert.Equal(HttpStatusCode.Unauthorized, (await start).StatusCode); Assert.Equal(0, port.Starts);
    }

    [Fact]
    public async Task DesktopDisposalDrainsAdmittedWorkAndRefusesNewAdmission()
    {
        var port = new Port { AfterAdmission = Signal() }; var app = new DesktopApplication(port);
        var operation = app.StartAsync(new(Guid.NewGuid().ToString(), port.Host), "scope", () => { }, Ct);
        await port.Entered.Task.WaitAsync(Ct);
        // Final admission is held only after the side effect, so drain must join it.
        await port.Admitted.Task.WaitAsync(Ct);
        var closing = app.DisposeAsync().AsTask(); Assert.False(closing.IsCompleted);
        Assert.Equal("server_closing", (await Assert.ThrowsAsync<ApiFault>(() => app.ReadAsync(Ct))).Code);
        port.AfterAdmission.SetResult(); await Task.WhenAll(operation, closing, app.DisposeAsync().AsTask()); Assert.Equal(1, port.Starts);
    }

    [Fact]
    public async Task DesktopStatusReadsCoalesceAndCallerCancellationDoesNotCancelOwnedRead()
    {
        var port = new Port { Reading = Signal() }; await using var app = new DesktopApplication(port); using var cancel = new CancellationTokenSource();
        var first = app.ReadAsync(cancel.Token); var second = app.ReadAsync(Ct); cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first); port.Reading.SetResult(); Assert.True((await second).CanStart); Assert.Equal(1, port.Reads);
    }

    [Fact]
    public async Task HostCloseClosesStorageAdmissionBeforeWaitingForDesktopReplies()
    {
        var port = new Port { Reading = Signal() }; await using var fixture = Fixture(port); using var client = fixture.CreateClient();
        var desktop = fixture.Services.GetRequiredService<DesktopApplication>(); var reading = desktop.ReadAsync(Ct); await port.ReadEntered.Task.WaitAsync(Ct);
        var maintenance = fixture.Services.GetRequiredService<CodexMobile.Core.Storage.StorageMaintenance>();
        var closing = fixture.Services.GetRequiredService<CodexMobile.Server.Hosting.ServerLifetime>().DisposeAsync().AsTask();
        try
        {
            Assert.False(closing.IsCompleted);
            Assert.Equal("server_closing", Assert.Throws<ApiFault>(() => { _ = maintenance.RunAsync(Ct); }).Code);
            await Assert.ThrowsAsync<ObjectDisposedException>(() => fixture.Services.GetRequiredService<CodexMobile.Core.Attachments.AttachmentStore>().ExpireAsync());
            var settings = fixture.Services.GetRequiredService<CodexMobile.Server.Hosting.ServerSettings>();
            await Assert.ThrowsAsync<IOException>(() => CodexMobile.Infrastructure.Persistence.StateLease.AcquireAsync(settings.StateDirectory, settings.Port, Ct));
        }
        finally { port.Reading.SetResult(); await Task.WhenAll(reading, closing); }
    }

    private sealed class ForbiddenBackend : IBackendFactory, IBridgeProbe
    {
        public Task<IBackendProcess> StartAsync(HostSettings settings, CancellationToken cancellationToken) => throw new InvalidOperationException("Activation must not start a backend.");
        public Task<BridgeHealth> ReadAsync(HostSettings settings, int processId, CancellationToken cancellationToken) => throw new InvalidOperationException("No backend owns this synthetic peer.");
    }
    private sealed class Launch : IBridgeApplication
    {
        public int Starts; public bool Running;
        public bool IsRunning() => Running;
        public Task<bool> StartAsync() { Starts++; Running = true; return Task.FromResult(true); }
    }

    [Fact]
    public async Task RealUserPipeAdapterLaunchesThroughProductionControlServerWithoutLeakingPrivateStatus()
    {
        using var directory = new TestDirectory(); var settings = new HostSettings { StateDirectory = Path.Combine(directory.Root, "state"), RuntimeDirectory = Path.Combine(directory.Root, "runtime"), CodexExecutable = Path.Combine(directory.Root, "codex"), CodexHome = Path.Combine(directory.Root, "home"), ProtectedStateDirectory = Path.Combine(directory.Root, "production"), ProtectedStateDirectories = [Path.Combine(directory.Root, "tray")] };
        var backend = new ForbiddenBackend(); var launch = new Launch(); await using var supervisor = new BackendSupervisor(settings, backend, backend);
        await using var control = new BridgeControlServer(settings, supervisor, launch, () => throw new InvalidOperationException("Remote activation must never quit the host.")); await control.Ready;
        var adapter = new BridgeApplicationHost(true, settings.StateDirectory); var status = await adapter.ReadAsync(Ct);
        Assert.True(status.CanStart); Assert.False(status.Running); Assert.Equal(0, launch.Starts);
        var publicJson = JsonSerializer.Serialize(status, ApiJson.Wire); Assert.DoesNotContain(directory.Root, publicJson); Assert.DoesNotContain("hostPid", publicJson); Assert.DoesNotContain("backend", publicJson);
        var request = new DesktopApplicationStart(Guid.NewGuid().ToString(), status.HostInstance!); var privateOperation = Guid.NewGuid().ToString();
        var started = await adapter.StartAsync(request, privateOperation, () => { }, Ct); Assert.Equal("accepted", started.Status);
        Assert.Equal("accepted", (await adapter.StartAsync(request, privateOperation, () => { }, Ct)).Status); Assert.Equal(1, launch.Starts);
        Assert.True((await adapter.ReadAsync(Ct)).Running);
        if (Environment.GetEnvironmentVariable("CODEX_MOBILE_RECEIPT_FIXTURES") is string fixtureDirectory)
        {
            const string stableHost = "00000000-0000-4000-8000-000000000001", stableOperation = "00000000-0000-4000-8000-000000000002";
            await File.WriteAllTextAsync(Path.Combine(fixtureDirectory, "csharp-desktop-observed.json"), JsonSerializer.Serialize(new { stopped = status with { HostInstance = stableHost }, running = (await adapter.ReadAsync(Ct)) with { HostInstance = stableHost }, accepted = started with { OperationId = stableOperation } }, ApiJson.Wire), Ct);
        }
        var stale = await Assert.ThrowsAsync<ApiFault>(() => adapter.StartAsync(request with { ExpectedHost = Guid.NewGuid().ToString() }, Guid.NewGuid().ToString(), () => { }, Ct)); Assert.Equal("desktop_host_changed", stale.Code); Assert.Equal(1, launch.Starts);
    }

    [Fact]
    public async Task MissingPipeReportsUnavailableAndRefusesActivationBeforeDispatch()
    {
        using var directory = new TestDirectory(); var port = new BridgeApplicationHost(true, directory.Root);
        Assert.Null((await port.ReadAsync(Ct)).Running);
        var fault = await Assert.ThrowsAsync<ApiFault>(() => port.StartAsync(new(Guid.NewGuid().ToString(), Guid.NewGuid().ToString()), Guid.NewGuid().ToString(), () => Assert.Fail("An absent pipe cannot dispatch."), Ct)); Assert.Equal("desktop_unavailable", fault.Code);
    }

    [Theory(Timeout = 30000)]
    [InlineData(true)]
    [InlineData(false)]
    public async Task DesktopQueueWakeUsesOnlyTheCurrentBackendHostAndAnExactThreadId(bool currentBackend)
    {
        var ct = TestContext.Current.CancellationToken;
        using var directory = new TestDirectory();
        var adapter = new BridgeApplicationHost(true, directory.Root);
        var thread = Guid.NewGuid().ToString();
        var host = Guid.NewGuid().ToString();
        var status = new BridgeControlStatus(1, "synthetic", true, host, 1, "http://127.0.0.1:17923",
            new(BridgePhase.Ready, currentBackend ? Environment.ProcessId : -1), true);
        await using var pipe = new NamedPipeServerStream(BridgeControlWire.PipeName(directory.Root), PipeDirection.InOut,
            1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        var peer = Task.Run(async () =>
        {
            foreach (var command in currentBackend
                ? new[] { "codex-queue-wake-status", "codex-queue-wake-status", "codex-queue-wake" }
                : new[] { "codex-queue-wake-status", "codex-queue-wake-status" })
            {
                await pipe.WaitForConnectionAsync(ct);
                var request = await BridgeControlWire.ReadAsync<BridgeControlRequest>(pipe, ct);
                Assert.Equal(command, request.Command);
                Assert.Equal(thread, request.ThreadId);
                Assert.Equal(command == "codex-queue-wake" ? host : null, request.ExpectedHost);
                await BridgeControlWire.WriteAsync(pipe, new BridgeControlReply(request.OperationId, null, status), ct);
                pipe.Disconnect();
            }
        }, ct);
        Assert.False(await adapter.AvailableAsync("malformed:thread", ct));
        Assert.Equal(currentBackend, await adapter.AvailableAsync(thread, ct));
        var checkedAuthority = 0;
        Assert.Equal(currentBackend, await adapter.RequestAsync(thread, () => checkedAuthority++, ct));
        Assert.Equal(currentBackend ? 1 : 0, checkedAuthority);
        await peer;
    }

    [Fact]
    public async Task LostPrivatePipeReplyAfterDispatchIsUncertainAndNeverSilentlyRetried()
    {
        using var directory = new TestDirectory();
        await using var pipe = new NamedPipeServerStream(BridgeControlWire.PipeName(directory.Root), PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        var peer = Task.Run(async () => { await pipe.WaitForConnectionAsync(Ct); var request = await BridgeControlWire.ReadAsync<BridgeControlRequest>(pipe, Ct); Assert.Equal("codex-start", request.Command); pipe.Disconnect(); }, Ct);
        await using var app = new DesktopApplication(new BridgeApplicationHost(true, directory.Root)); var request = new DesktopApplicationStart(Guid.NewGuid().ToString(), Guid.NewGuid().ToString());
        var result = await app.StartAsync(request, "scope", () => { }, Ct); Assert.Equal("uncertain", result.Status); await peer;
        Assert.Equal(result, await app.StartAsync(request, "scope", () => { }, Ct));
    }
}
