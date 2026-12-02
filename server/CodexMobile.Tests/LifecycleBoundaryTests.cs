using System.Net.Http.Json;
using System.Text.Json;
using CodexMobile.Contracts;
using CodexMobile.Core.Authorization;
using CodexMobile.Core.Commands;
using CodexMobile.Core.Persistence;
using CodexMobile.Infrastructure.Codex;
using CodexMobile.Infrastructure.Codex.Catalog;
using CodexMobile.Infrastructure.Codex.Chats;
using CodexMobile.Infrastructure.Codex.Composer;
using CodexMobile.Infrastructure.Persistence;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Xunit;

namespace CodexMobile.Tests;

internal sealed class LifecycleDispatchDocuments(IPrivateDocuments inner, Func<Task> dispatched) : IPrivateDocuments
{
    private bool held;
    public Task<byte[]?> ReadAsync(string path, int maximum, CancellationToken ct = default) => inner.ReadAsync(path, maximum, ct);
    public async Task WriteAsync(string path, ReadOnlyMemory<byte> bytes, CancellationToken ct = default)
    {
        await inner.WriteAsync(path, bytes, ct);
        if (path != "branches.json" || held) return;
        using var doc = JsonDocument.Parse(bytes); if (!doc.RootElement.GetProperty("rows").EnumerateObject().Any(row => row.Value.GetProperty("dispatched").GetBoolean())) return;
        held = true; await dispatched();
    }
}

public sealed class LifecycleBoundaryTests
{
    [Theory(Timeout = 60000)]
    [InlineData("create", "device_revoked")]
    [InlineData("create", "access_expired")]
    [InlineData("materialize", "device_revoked")]
    [InlineData("materialize", "access_expired")]
    [InlineData("rename", "device_revoked")]
    [InlineData("rename", "access_expired")]
    [InlineData("create", "server_closing")]
    [InlineData("materialize", "server_closing")]
    [InlineData("rename", "server_closing")]
    public async Task FirstAndSecondCreationAndRenameWritersRecheckCapturedPhoneAuthorityAfterWaitingForTheActualWriter(string kind, string failure)
    {
        var ct = TestContext.Current.CancellationToken; var transport = new MessageWriterGate(); var clock = new AccountClock(); var rpc = new NativeRpc(transport, clock); var observations = new SessionThreadObservations(rpc); var root = Path.GetTempPath();
        await using var context = new NativeSourceContext(rpc, observations); await using var sessions = new NativeSessionConnection(context, rpc, observations); var catalog = new NativeCatalog(context, observations, clock, new CatalogState(root)); var native = new NativeChatLifecycle(context, observations, catalog, sessions, clock); var source = new NativeCodexSource(context, observations, clock, catalog, chats: native);
        transport.Inner.OnSend = request =>
        {
            switch (request.GetProperty("method").GetString())
            {
                case "initialize": case "initialized": break;
                case "account/read": transport.Inner.Reply(request, new { account = new { type = "chatgpt", id = "synthetic-user" }, workspaceRouting = new { chatgptAccountId = "workspace-one" } }); break;
                case "thread/read": transport.Inner.Reply(request, new { thread = new { id = "chat", name = "Original", cwd = root, projectId = "p1", status = new { type = "idle" } } }); break;
                case "project/list": transport.Inner.Reply(request, new { data = new[] { new { id = "p1", name = "Synthetic project" } }, nextCursor = (string?)null }); break;
                case "project/read": transport.Inner.Reply(request, new { project = new { id = "p1", name = "Synthetic project", roots = new[] { new { path = root } } } }); break;
                case "thread/start": transport.Inner.Reply(request, new { thread = new { id = "destination", projectId = "p1" }, cwd = root, model = "m" }); break;
                default: throw new InvalidOperationException("A refused rename/materialization must not send a frame.");
            }
        };
        await using var server = new ServerFixture { OverrideSource = source, ConfigureServices = services => { services.RemoveAll<TimeProvider>(); services.AddSingleton<TimeProvider>(clock); } }; var (phone, session) = await server.Phone(); using var client = phone;
        var epoch = await source.IdentityAsync(ct); var captured = server.Services.GetRequiredService<CommandAdmission>().Capture(epoch, session.DeviceId, session.AccessToken); Task? blocker = null; var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); var checks = 0; var at = kind == "materialize" ? 4 : 2;
        void Check()
        {
            checks++; captured.Check();
            if (checks != at) return;
            transport.Block = true; blocker = rpc.ReadAsync("thread/read", new { threadId = "blocker" }, ct);
            _ = transport.Entered.Task.ContinueWith(_ => ready.TrySetResult(), CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        }
        var authority = captured with { Check = Check };
        Task sending = kind == "rename" ? native.RenameThreadAsync("chat", new(Guid.NewGuid().ToString(), "New name"), authority, ct) : native.CreateThreadAsync(new(Guid.NewGuid().ToString(), "p1"), authority, ct);
        try
        {
            await ready.Task.WaitAsync(ct); Assert.False(sending.IsCompleted);
            if (failure == "server_closing") server.Services.GetRequiredService<CommandRuntime>().Close();
            else if (failure == "device_revoked") await server.Services.GetRequiredService<DeviceAuthorization>().RevokeAsync(session.DeviceId, ct); else clock.Now = DateTimeOffset.FromUnixTimeMilliseconds(session.AccessExpiresAt + 1);
            transport.Release.TrySetResult(); await blocker!; var refused = await Assert.ThrowsAsync<CodexMobile.Core.ApiFault>(() => sending);
            Assert.Equal(kind == "materialize" ? "command_outcome_unknown" : failure, refused.Code); Assert.Equal(kind == "materialize" ? 504 : failure == "server_closing" ? 503 : 401, refused.Status); Assert.True(checks >= at + 1);
            Assert.Equal(kind == "materialize" ? 1 : 0, transport.Inner.Methods.Count(method => method == "thread/start")); Assert.DoesNotContain("thread/name/set", transport.Inner.Methods); Assert.False(transport.Inner.Closed);
        }
        finally { transport.Release.TrySetResult(); if (blocker is not null) await blocker; }
    }
    [Theory(Timeout = 60000)]
    [InlineData("device_revoked")]
    [InlineData("access_expired")]
    public async Task ForkHttpAfterDurableReservationRechecksRealAuthorityAtTheQueuedWriterAndStoresKnownNonDelivery(string failure)
    {
        var ct = TestContext.Current.CancellationToken; var transport = new MessageWriterGate(); var clock = new AccountClock(); var rpc = new NativeRpc(transport, clock); var observations = new SessionThreadObservations(rpc);
        await using var context = new NativeSourceContext(rpc, observations); await using var sessions = new NativeSessionConnection(context, rpc, observations); var catalog = new NativeCatalog(context, observations, clock, new CatalogState(Path.GetTempPath())); var native = new NativeChatLifecycle(context, observations, catalog, sessions, clock); var source = new NativeCodexSource(context, observations, clock, catalog, chats: native);
        transport.Inner.OnSend = request =>
        {
            switch (request.GetProperty("method").GetString())
            {
                case "initialize": case "initialized": break;
                case "account/read": transport.Inner.Reply(request, new { account = new { type = "chatgpt", id = "synthetic-user" }, workspaceRouting = new { chatgptAccountId = "workspace-one" } }); break;
                case "thread/read": transport.Inner.Reply(request, new { thread = new { id = "chat", cwd = Path.GetTempPath(), projectId = "p1", status = new { type = "idle" } } }); break;
                case "project/list": transport.Inner.Reply(request, new { data = new[] { new { id = "p1", name = "Synthetic project" } }, nextCursor = (string?)null }); break;
                case "thread/items/list": transport.Inner.Reply(request, new { data = new[] { new { turnId = "turn", item = new { id = "message", type = "agentMessage" } } }, nextCursor = (string?)null }); break;
                default: throw new InvalidOperationException("A refused fork must not send its frame.");
            }
        };
        Task? blocker = null; var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var server = new ServerFixture { OverrideSource = source, ConfigureServices = services =>
        {
            services.RemoveAll<TimeProvider>(); services.AddSingleton<TimeProvider>(clock); services.RemoveAll<IPrivateDocuments>();
            services.AddSingleton<IPrivateDocuments>(provider => new LifecycleDispatchDocuments(provider.GetRequiredService<PrivateDocuments>(), async () =>
            {
                transport.Block = true; blocker = rpc.ReadAsync("thread/read", new { threadId = "blocker" }, ct); await transport.Entered.Task.WaitAsync(ct); ready.TrySetResult();
            }));
        } };
        server.UseRealHttp(); var (phone, session) = await server.Phone(); using var client = phone; var epoch = await source.IdentityAsync(ct); var scope = server.Services.GetRequiredService<CommandAdmission>().Capture(epoch, session.DeviceId, session.AccessToken).Scope; var input = new BranchRequest(Guid.NewGuid().ToString(), "turn", "message");
        var sending = client.PostAsJsonAsync("/v1/threads/chat/branch", input, ApiJson.Wire, ct);
        try
        {
            await ready.Task.WaitAsync(ct);
            if (failure == "device_revoked") await server.Services.GetRequiredService<DeviceAuthorization>().RevokeAsync(session.DeviceId, ct);
            else clock.Now = DateTimeOffset.FromUnixTimeMilliseconds(session.AccessExpiresAt + 1);
            transport.Release.TrySetResult(); await blocker!; using var response = await sending; Assert.Equal(401, (int)response.StatusCode);
            using var body = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(ct)); Assert.Equal(failure, body.RootElement.GetProperty("error").GetString()); Assert.DoesNotContain("thread/fork", transport.Inner.Methods); Assert.False(transport.Inner.Closed);
            var replay = await Assert.ThrowsAsync<CodexMobile.Core.ApiFault>(() => server.Services.GetRequiredService<BranchJournal>().ExecuteAsync(scope, epoch, "chat", JsonSerializer.SerializeToElement(input, ApiJson.Wire), (_, _) => throw new InvalidOperationException("A known refusal must not fork."), () => Task.CompletedTask, ct)); Assert.Equal(failure, replay.Code);
        }
        finally { transport.Release.TrySetResult(); if (blocker is not null) await blocker; }
    }
}
