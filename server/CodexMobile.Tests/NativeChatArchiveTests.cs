using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Channels;
using CodexMobile.Contracts;
using CodexMobile.Core;
using CodexMobile.Core.Authorization;
using CodexMobile.Core.Codex;
using CodexMobile.Core.Commands;
using CodexMobile.Core.Persistence;
using CodexMobile.Core.Queues;
using CodexMobile.Infrastructure.Codex;
using CodexMobile.Infrastructure.Codex.Catalog;
using CodexMobile.Infrastructure.Codex.Chats;
using CodexMobile.Infrastructure.Codex.Composer;
using CodexMobile.Infrastructure.Codex.History;
using CodexMobile.Infrastructure.Codex.Queues;
using CodexMobile.Infrastructure.Codex.Observation;
using CodexMobile.Server.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace CodexMobile.Tests;

public sealed class NativeChatArchiveTests
{
    private const string Id = "archive-chat";
    private sealed class Pending : IDesktopPendingQueue
    {
        internal JsonElement Value = JsonSerializer.SerializeToElement(Array.Empty<object>());
        public Task<JsonElement> ReadAsync(string id, CancellationToken ct) => Task.FromResult(Value);
    }
    private sealed class Peer : IAsyncDisposable
    {
        internal NativeSourcePeer Native = new();
        internal FixtureDesktopFactory DesktopFactory = new();
        internal DesktopIpcClient Desktop;
        internal NativeSessionConnection Sessions;
        internal Pending Queue = new();
        internal NativeChatArchive Archive;
        internal string Runtime = "notLoaded", DesktopReply = "absent";
        internal bool Archived, Contradictory, MissingCatalog, CatalogIncomplete, QueueReadRefused, Authorized = true, PersistArchive = true, LoseArchiveAck, RefuseArchive;
        internal string[] Flags = [];
        internal JsonElement Turns = JsonSerializer.SerializeToElement(new { data = new[] { new { id = "completed-turn", status = "completed" } }, nextCursor = (string?)null });
        internal JsonElement NativeQueue = JsonSerializer.SerializeToElement(new { data = Array.Empty<object>(), nextCursor = (string?)null });
        internal JsonElement Goal = JsonSerializer.SerializeToElement(new { goal = (object?)null });
        internal int Archives;
        internal int DesktopArchives;
        internal int LegacyProbes;
        internal bool SharedDesktopQualified;
        internal bool OwnerCurrent = true, PendingCurrent = true, OwnerTurnActive, HoldDesktopAcknowledgement;
        internal bool PersistDesktopArchive = true;
        internal string DesktopPhase = "idle", OwnerName = "desktop-owner", PendingOwnerName = "desktop-owner";
        internal string DesktopOutcome = "accepted";
        internal string? ExternalPhase = "idle";
        internal string ExternalTurn = "completed-turn";
        internal readonly List<(string ThreadId, string TurnId)> ActivityReads = [];
        internal Action? AfterArchiveActivityRead;
        internal string? OwnerActiveTurn;
        internal int OwnerGenerationOffset;
        internal JsonArray OwnerRequests = [];
        internal Action? BeforeDesktopAdmission;
        internal Channel<bool> DesktopArchiveAdmitted { get; } = Channel.CreateUnbounded<bool>();
        internal TaskCompletionSource DesktopAcknowledgement { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal int Resumes, Starts;
        internal bool HoldArchiveAcknowledgement, HoldArchiveVerification;
        internal string? CatalogFault;
        internal string ModelProvider = "openai";
        internal bool RequireExplicitProvider;
        internal Channel<JsonElement> HeldArchive { get; } = Channel.CreateUnbounded<JsonElement>();
        internal Channel<JsonElement> HeldVerification { get; } = Channel.CreateUnbounded<JsonElement>();
        internal readonly List<string> ArchivedIds = [];
        private readonly CancellationTokenSource stop = new();
        private readonly Task pump;
        public string Cwd => Path.Combine(Path.GetTempPath(), "codex-archive-synthetic");
        internal Peer(bool handoff = false, bool desktopArchive = false, bool externalDesktop = false, bool legacyBus = true, bool sharedDesktop = false)
        {
            SharedDesktopQualified = sharedDesktop;
            if (!legacyBus)
                DesktopFactory.Create = () =>
                {
                    LegacyProbes++;
                    throw new ApiFault(503, "desktop_unavailable", "Synthetic missing Desktop bus.");
                };
            Desktop = new(DesktopFactory, Native.Clock);
            Sessions = new(Native.Context, Native.Rpc, Native.Observations, handoff ? Native.Clock : null);
            Archive = new(Native.Context, Sessions, Desktop, Queue,
                desktopOwners: desktopArchive ? new ArchiveOwner(this) : null,
                desktopArchive: desktopArchive || externalDesktop ? new ArchiveTools(this) : null,
                desktopActivity: externalDesktop ? new ExternalActivity(this) : null,
                useSharedDesktop: sharedDesktop ? () => SharedDesktopQualified : null);
            if (desktopArchive) DesktopReply = "owner";
            Native.ThreadForId = id => JsonSerializer.SerializeToElement(new { id, cwd = Cwd, modelProvider = ModelProvider, ephemeral = false, status = new { type = Runtime, activeFlags = Flags } });
            Native.ExtraSend = (stream, request) =>
            {
                switch (request.GetProperty("method").GetString())
                {
                    case "thread/list":
                        var parameters = request.GetProperty("params");
                        var archived = parameters.GetProperty("archived").GetBoolean();
                        if (Archived && archived && HoldArchiveVerification) { HeldVerification.Writer.TryWrite(request); break; }
                        var selectedProvider = parameters.TryGetProperty("modelProviders", out var providers)
                            && providers.ValueKind == JsonValueKind.Array && providers.GetArrayLength() == 1
                            ? providers[0].GetString() : null;
                        var found = !MissingCatalog && (Contradictory || archived == Archived)
                            && (!RequireExplicitProvider || selectedProvider == ModelProvider);
                        if (CatalogFault == "large" && !request.GetProperty("params").TryGetProperty("includedThreadIds", out _))
                            stream.Reply(request, new { data = new[] { new { id = "unrelated", cwd = Cwd } }, nextCursor = Guid.NewGuid().ToString() });
                        else if (CatalogFault == "partial" && found)
                            stream.Reply(request, new { data = new[] { new { id = Id, cwd = Cwd } }, nextCursor = "more" });
                        else if (CatalogFault == "extra" && found)
                            stream.Reply(request, new { data = new[] { new { id = "other", cwd = Cwd }, new { id = Id, cwd = Cwd } }, nextCursor = (string?)null });
                        else if (CatalogIncomplete) stream.Reply(request, new { data = Array.Empty<object>() });
                        else stream.Reply(request, new { data = found ? new[] { new { id = Id, cwd = Cwd } } : [], nextCursor = (string?)null });
                        break;
                    case "thread/turns/list": stream.Reply(request, Turns); break;
                    case "thread/queue/list":
                        if (QueueReadRefused) stream.Error(request, -32602, "Synthetic native queue unavailable");
                        else stream.Reply(request, NativeQueue);
                        break;
                    case "thread/goal/get": stream.Reply(request, Goal); break;
                    case "thread/resume":
                        Resumes++;
                        stream.Reply(request, new { thread = new { id = Id, cwd = Cwd, ephemeral = false, status = new { type = Runtime } }, model = "fixture-model" });
                        break;
                    case "turn/start": Starts++; Runtime = "active"; stream.Reply(request, new { turn = new { id = "synthetic-new-turn" } }); break;
                    case "thread/archive":
                        Archives++; ArchivedIds.Add(request.GetProperty("params").GetProperty("threadId").GetString()!);
                        if (RefuseArchive) { stream.Error(request, -32600, "Synthetic thread already has an active writer"); break; }
                        if (PersistArchive) Archived = true;
                        if (LoseArchiveAck) stream.Disconnect();
                        else if (HoldArchiveAcknowledgement) HeldArchive.Writer.TryWrite(request);
                        else stream.Reply(request, new { });
                        break;
                    default: throw new InvalidOperationException("Unexpected native method.");
                }
            };
            pump = Task.Run(async () =>
            {
                if (!legacyBus) return;
                try
                {
                    await Desktop.StartAsync(stop.Token);
                    var stream = DesktopFactory.Connections.Last();
                    await foreach (var request in stream.Sent.Reader.ReadAllAsync(stop.Token))
                    {
                        if (request["method"]?.GetValue<string>() != "thread-owner-discovery") continue;
                        if (DesktopReply == "owner") stream.Feed(JsonSerializer.Serialize(new { type = "response", requestId = request["requestId"]!.GetValue<string>(), resultType = "success", handledByClientId = "desktop-owner", result = new { supportsUntrustedAppInput = true } }));
                        else stream.Feed(JsonSerializer.Serialize(new { type = "response", requestId = request["requestId"]!.GetValue<string>(), resultType = "error", error = DesktopReply == "absent" ? "no-client-found" : "unavailable" }));
                    }
                }
                catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
            });
        }
        internal async Task<CommandContext> Authority(CancellationToken ct)
        {
            var epoch = await Native.Context.IdentityAsync(ct);
            void Check() { if (!Authorized) throw new ApiFault(401, "device_revoked", "Synthetic revoked authority."); }
            return new(epoch, "synthetic-device", () => { Check(); return Task.CompletedTask; }, Check);
        }
        internal async Task StartNative(CommandContext authority, CancellationToken ct)
        {
            var scope = Native.Context.Capture(authority.Epoch);
            using var hold = await Sessions.HoldAsync(Id, scope, ct);
            await Sessions.PrepareAsync(Id, scope, authority, ct);
            await Native.Context.CommandAsync(scope, NativeCommand.StartTurn, new { threadId = Id, input = Array.Empty<object>() }, authority.RequireDispatch, ct);
        }
        internal void CompleteVerification(JsonElement request)
        {
            HoldArchiveVerification = false;
            Native.Stream.Reply(request, new { data = new[] { new { id = Id, cwd = Cwd } }, nextCursor = (string?)null });
        }
        public async ValueTask DisposeAsync()
        { DesktopAcknowledgement.TrySetResult(); await stop.CancelAsync(); await pump; await Archive.DisposeAsync(); await Sessions.DisposeAsync(); await Desktop.DisposeAsync(); await Native.DisposeAsync(); stop.Dispose(); }
    }

    [Fact(Timeout = 10000)]
    public async Task ProductionSharedArchiveReusesTheOwnerVerifiedProjectTools()
    {
        var ct = TestContext.Current.CancellationToken;
        using var directory = new TestDirectory();
        Directory.CreateDirectory(directory.Root);
        var executable = Path.Combine(directory.Root, "synthetic-not-executed.exe");
        await File.WriteAllBytesAsync(executable, [1], ct);

        var services = new ServiceCollection();
        services.AddSingleton<TimeProvider>(TimeProvider.System);
        services.AddSingleton<IPrivateDocuments>(new MemoryDocuments());
        services.AddSingleton<IConfiguration>(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Bff:Native:Enabled"] = "true", ["Bff:Native:StartDaemon"] = "true",
            ["Bff:Native:ObservationMode"] = "shared", ["Bff:Native:CodexHome"] = directory.Root,
            ["Bff:Native:CodexExecutable"] = executable
        }).Build());
        services.AddCodexSource();
        await using var provider = services.BuildServiceProvider();
        var source = Assert.IsType<NativeCodexSource>(provider.GetRequiredService<ICodexSource>());
        var projects = WiredDependency<NativeProjectIndex>(WiredDependency<NativeCatalog>(source));
        var projectTools = WiredDependency<IDesktopThreadActivityTool>(projects);
        var archive = WiredDependency<NativeChatArchive>(source);
        Assert.Same(projectTools, WiredDependency<IDesktopThreadActivityTool>(archive));
        Assert.Same(projectTools, WiredDependency<IDesktopArchiveTools>(archive));

        static T WiredDependency<T>(object target) where T : class => Assert.IsAssignableFrom<T>(
            Assert.Single(target.GetType().GetFields(BindingFlags.Instance | BindingFlags.NonPublic), field => field.FieldType == typeof(T)).GetValue(target));
    }

    [Fact(Timeout = 30000)]
    public async Task ArchivedQueueDisplayRequiresPositiveCatalogProofAndRecoversAfterReopen()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var peer = new Peer(legacyBus: false) { Archived = true, QueueReadRefused = true };
        var native = peer.Native;
        var catalog = new NativeComposerCatalog(native.Context, native.Clock);
        await using var messages = new NativeMessages(native.Context, native.Observations, catalog, peer.Sessions);
        var retention = new NativeHistoryAttachments(native.Context, new(Path.GetTempPath()), new ObservedAttachments(), new DeviceAuthorization(new MemoryDocuments(), native.Clock), native.Clock);
        await using var queues = new NativeQueues(native.Context, native.Observations, catalog, peer.Sessions, messages, retention, time: native.Clock);
        await using var source = new NativeCodexSource(native.Context, native.Observations, native.Clock, messages: messages, queues: queues, archive: peer.Archive);
        await using var http = new ServerFixture { OverrideSource = source };
        http.UseRealHttp();
        var (phone, session) = await http.Phone();
        using var client = phone;
        var route = $"/v1/threads/{Id}/queue";
        var epoch = await native.Context.IdentityAsync(ct);
        var authority = http.Services.GetRequiredService<CommandAdmission>().CapturePairedDevice(epoch, session.DeviceId);
        var claims = http.Services.GetRequiredService<QueueClaims>();
        var operationId = Guid.NewGuid().ToString();
        var savedInput = JsonSerializer.SerializeToElement(new
        {
            id = "saved-native-row", clientUserMessageId = Guid.NewGuid().ToString(),
            input = new[] { new { type = "text", text = "Saved message" } }
        });
        await Assert.ThrowsAsync<ApiFault>(() => claims.ExecuteAsync(authority.Scope, Id, operationId, async hooks =>
        {
            await hooks.ReserveAsync(savedInput);
            await hooks.ClaimedAsync();
            throw new ApiFault(409, "synthetic_pre_dispatch_refusal", "Synthetic failed delivery.");
        }, sourceEpoch: epoch, ct: ct));

        using var archived = await client.GetAsync(route, ct);
        Assert.Equal(HttpStatusCode.OK, archived.StatusCode);
        var page = (await archived.Content.ReadFromJsonAsync<QueuePage>(ApiJson.Wire, ct))!;
        Assert.Empty(page.Items);
        Assert.StartsWith("preview-", page.Revision);
        var saved = Assert.Single(page.LegacyItems.Deserialize<QueueItem[]>(ApiJson.Wire)!);
        Assert.Equal("claimed-" + operationId, saved.Id);
        Assert.Equal("Saved message", saved.Message.Text);
        Assert.Equal("Not delivered. The original message is saved.", saved.Error);
        Assert.False(saved.CanMutate);
        Assert.False(saved.CanSendNow);
        using var mutation = await client.PostAsJsonAsync(route,
            new QueueMutationRequest(Guid.NewGuid().ToString(), "remove", page.Revision, "original"), ApiJson.Wire, ct);
        Assert.Equal(HttpStatusCode.Conflict, mutation.StatusCode);

        var strict = await Assert.ThrowsAsync<ApiFault>(() => source.ReadQueueAsync(Id, epoch, ct));
        Assert.Equal("codex_read_failed", strict.Code);

        peer.Contradictory = true;
        using var ambiguous = await client.GetAsync(route, ct);
        Assert.Equal(HttpStatusCode.BadRequest, ambiguous.StatusCode);
        peer.Contradictory = false;
        peer.Archived = false;
        using var activeFailure = await client.GetAsync(route, ct);
        Assert.Equal(HttpStatusCode.BadRequest, activeFailure.StatusCode);

        peer.QueueReadRefused = false;
        peer.NativeQueue = JsonSerializer.SerializeToElement(new
        {
            data = new[] { new { id = "original", clientUserMessageId = Guid.NewGuid().ToString(), input = new[] { new { type = "text", text = "Queue after reopen" } } } },
            nextCursor = (string?)null
        });
        client.DefaultRequestHeaders.IfNoneMatch.ParseAdd(archived.Headers.ETag!.ToString());
        using var reopened = await client.GetAsync(route, ct);
        Assert.Equal(HttpStatusCode.OK, reopened.StatusCode);
        var fresh = (await reopened.Content.ReadFromJsonAsync<QueuePage>(ApiJson.Wire, ct))!;
        Assert.NotEqual(page.Revision, fresh.Revision);
        Assert.Equal("original", Assert.Single(fresh.Items).Id);
        var restoredActions = Assert.Single(fresh.LegacyItems.Deserialize<QueueItem[]>(ApiJson.Wire)!);
        Assert.Equal(saved.Id, restoredActions.Id);
        Assert.True(restoredActions.CanSendNow);
        Assert.Equal(0, peer.Resumes + peer.Starts + peer.Archives + peer.DesktopArchives);
    }

    private sealed class ArchiveOwner(Peer peer) : INativeOwnerAccess
    {
        public Task<DesktopOwnerObservation> OwnerAsync(string id, NativeReadScope scope, JsonElement metadata, CancellationToken ct) =>
            Task.FromResult(new DesktopOwnerObservation(id, peer.OwnerName, new JsonObject { ["resumeState"] = "resumed" }, "default", peer.OwnerActiveTurn,
                peer.Desktop.CaptureState().Generation + peer.OwnerGenerationOffset, () => peer.OwnerCurrent));
        public Task<DesktopPendingObservation> FreshPendingAsync(string id, CancellationToken ct) =>
            Task.FromResult(new DesktopPendingObservation(peer.PendingOwnerName, 1, (JsonArray)peer.OwnerRequests.DeepClone(),
                peer.DesktopPhase, peer.OwnerTurnActive, () => peer.PendingCurrent));
    }

    private sealed class ExternalActivity(Peer peer) : IDesktopThreadActivityTool
    {
        public Task<string?> PhaseAsync(string threadId, string turnId, CancellationToken ct)
        {
            var phase = Observe(threadId, turnId);
            return Task.FromResult(phase == "notLoaded" ? null : phase);
        }

        public Task<string?> ArchivePhaseAsync(string threadId, string turnId, CancellationToken ct)
        {
            var phase = Observe(threadId, turnId);
            peer.AfterArchiveActivityRead?.Invoke();
            return Task.FromResult(phase);
        }

        private string? Observe(string threadId, string turnId)
        {
            peer.ActivityReads.Add((threadId, turnId));
            return threadId == Id && turnId == peer.ExternalTurn ? peer.ExternalPhase : null;
        }
    }

    private sealed class ArchiveTools(Peer peer) : IDesktopArchiveTools
    {
        public async Task ArchiveAsync(string threadId, string turnId, string operationId, Func<Task> admit, CancellationToken ct)
        {
            Assert.Equal(Id, threadId); Assert.Equal("completed-turn", turnId); Assert.True(Guid.TryParse(operationId, out _));
            peer.BeforeDesktopAdmission?.Invoke();
            await admit(); peer.DesktopArchives++;
            if (peer.DesktopOutcome == "unsupported") throw DesktopCompatibilityFault.ArchiveHandler();
            if (peer.DesktopOutcome == "refused") throw new ApiFault(409, "archive_unavailable", "Synthetic known refusal.");
            if (peer.PersistDesktopArchive) peer.Archived = true;
            if (peer.HoldDesktopAcknowledgement)
            {
                peer.DesktopArchiveAdmitted.Writer.TryWrite(true);
                await peer.DesktopAcknowledgement.Task.WaitAsync(ct);
            }
            if (peer.DesktopOutcome == "unknown") throw new ApiFault(504, "command_outcome_unknown", "Synthetic lost acknowledgement.");
        }
    }

    [Fact(Timeout = 10000)]
    public async Task IdleExternalDesktopArchivesOnlyAfterFreshExactActivityAndNativeReadback()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var peer = new Peer(externalDesktop: true, legacyBus: false);
        var authority = await peer.Authority(ct);
        await peer.Archive.EnsureArchiveReadyAsync(Id, authority, ct);
        Assert.Equal([(Id, "completed-turn")], peer.ActivityReads);
        Assert.Equal(0, peer.DesktopArchives);
        peer.BeforeDesktopAdmission = () =>
        {
            Assert.Equal(2, peer.ActivityReads.Count);
            Assert.Equal(0, peer.DesktopArchives);
        };
        peer.HoldArchiveVerification = true;
        var archive = peer.Archive.ArchiveThreadAsync(Id, authority, ct);
        var verification = peer.HeldVerification.Reader.ReadAsync(ct).AsTask();
        if (await Task.WhenAny(verification, archive) == archive) await archive;
        Assert.False(archive.IsCompleted);
        Assert.Equal(1, peer.DesktopArchives);
        Assert.Equal(3, peer.ActivityReads.Count);
        Assert.All(peer.ActivityReads, read => Assert.Equal((Id, "completed-turn"), read));
        peer.CompleteVerification(await verification);
        await archive;
        Assert.True(await peer.Archive.IsArchivedAsync(Id, authority.Epoch, ct));
        AssertNoNativeArchiveOrTakeover(peer);
    }

    [Theory(Timeout = 10000)]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ExactUnloadedDesktopUsesOneNativeArchiveAndRequiresCatalogEffect(bool persists)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var peer = new Peer(externalDesktop: true, legacyBus: false)
        {
            ExternalPhase = "notLoaded",
            PersistArchive = persists,
        };
        var authority = await peer.Authority(ct);
        await peer.Archive.EnsureArchiveReadyAsync(Id, authority, ct);
        Assert.Equal([(Id, "completed-turn")], peer.ActivityReads);
        AssertNoNativeArchiveOrTakeover(peer);

        if (persists)
            await peer.Archive.ArchiveThreadAsync(Id, authority, ct);
        else
        {
            var fault = await Assert.ThrowsAsync<ApiFault>(() => peer.Archive.ArchiveThreadAsync(Id, authority, ct));
            Assert.Equal("command_outcome_unknown", fault.Code);
        }

        Assert.Equal([(Id, "completed-turn"), (Id, "completed-turn"), (Id, "completed-turn")], peer.ActivityReads);
        Assert.Equal([Id], peer.ArchivedIds);
        Assert.Equal(0, peer.DesktopArchives);
        Assert.Empty(peer.DesktopFactory.Connections);
        AssertNoNativeTakeover(peer);
        var catalogChecks = peer.Native.Requests
            .SkipWhile(request => request.GetProperty("method").GetString() != "thread/archive")
            .Skip(1)
            .Where(request => request.GetProperty("method").GetString() == "thread/list")
            .Select(request => request.GetProperty("params").GetProperty("archived").GetBoolean())
            .ToArray();
        Assert.Equal([true, false], catalogChecks);
        // Check the same local history before and after the operation, including older logins.
        Assert.All(peer.Native.Requests.Where(r => r.GetProperty("method").GetString() == "thread/list"), r =>
        {
            var input = r.GetProperty("params");
            Assert.False(input.GetProperty("currentAccountOnly").GetBoolean());
            Assert.True(input.GetProperty("useStateDbOnly").GetBoolean());
            Assert.Equal(Id, Assert.Single(input.GetProperty("includedThreadIds").EnumerateArray()).GetString());
            Assert.Equal(peer.Cwd, input.GetProperty("cwd").GetString());
        });
        Assert.Equal(persists, await peer.Archive.IsArchivedAsync(Id, authority.Epoch, ct));
    }

    [Theory(Timeout = 10000)]
    [InlineData("desktop-idle", "source_changed", "completed-turn")]
    [InlineData("new-terminal-turn", "source_changed", "replacement-turn")]
    [InlineData("desktop-busy", "archive_busy", "completed-turn")]
    [InlineData("missing-desktop-turn", "archive_state_unavailable", "completed-turn")]
    public async Task UnloadedDesktopProofMustStillMatchAtNativeDispatch(string change, string code, string latestTurn)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var peer = new Peer(externalDesktop: true, legacyBus: false) { ExternalPhase = "notLoaded" };
        var authority = await peer.Authority(ct);
        peer.AfterArchiveActivityRead = () =>
        {
            peer.AfterArchiveActivityRead = null;
            switch (change)
            {
                case "desktop-idle": peer.ExternalPhase = "idle"; break;
                case "new-terminal-turn":
                    peer.ExternalTurn = latestTurn;
                    peer.Turns = JsonSerializer.SerializeToElement(new { data = new[] { new { id = latestTurn, status = "completed" } }, nextCursor = (string?)null });
                    break;
                case "desktop-busy": peer.ExternalPhase = "running"; break;
                case "missing-desktop-turn": peer.ExternalTurn = "unrelated-turn"; break;
            }
        };

        var fault = await Assert.ThrowsAsync<ApiFault>(() => peer.Archive.ArchiveThreadAsync(Id, authority, ct));
        Assert.Equal(code, fault.Code);
        Assert.Equal([(Id, "completed-turn"), (Id, latestTurn)], peer.ActivityReads);
        Assert.Equal(0, peer.DesktopArchives);
        Assert.False(await peer.Archive.IsArchivedAsync(Id, authority.Epoch, ct));
        AssertNoNativeArchiveOrTakeover(peer);
    }

    [Fact(Timeout = 10000)]
    public async Task ForeignWriterRefusesNativeArchiveOfUnloadedDesktopAndPreservesOriginal()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var peer = new Peer(externalDesktop: true, legacyBus: false)
        {
            ExternalPhase = "notLoaded",
            RefuseArchive = true,
        };
        var authority = await peer.Authority(ct);

        var fault = await Assert.ThrowsAsync<ApiFault>(() => peer.Archive.ArchiveThreadAsync(Id, authority, ct));
        Assert.Equal(409, fault.Status);
        Assert.Equal("archive_unavailable", fault.Code);
        Assert.True(fault.Retryable);
        Assert.Equal([(Id, "completed-turn"), (Id, "completed-turn")], peer.ActivityReads);
        Assert.Equal([Id], peer.ArchivedIds);
        Assert.Equal(0, peer.DesktopArchives);
        Assert.False(await peer.Archive.IsArchivedAsync(Id, authority.Epoch, ct));
        AssertNoNativeTakeover(peer);
    }

    [Theory(Timeout = 10000)]
    [InlineData(true, 409, "archive_release_pending")]
    [InlineData(false, 503, "archive_state_unavailable")]
    public async Task IdleNativeWithoutLegacyBusRequiresTrackedBridgeWriterForRelease(bool tracked, int status, string code)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var peer = new Peer(handoff: true, externalDesktop: true, legacyBus: false)
        {
            Runtime = "idle",
            ExternalPhase = "notLoaded",
        };
        var authority = await peer.Authority(ct);
        if (tracked)
        {
            var scope = peer.Native.Context.Capture(authority.Epoch);
            using var hold = await peer.Sessions.HoldAsync(Id, scope, ct);
            await peer.Sessions.PrepareAsync(Id, scope, authority, ct);
        }

        var fault = await Assert.ThrowsAsync<ApiFault>(() => peer.Archive.ArchiveThreadAsync(Id, authority, ct));
        Assert.Equal(status, fault.Status);
        Assert.Equal(code, fault.Code);
        Assert.True(fault.Retryable);
        Assert.Equal(tracked ? 1 : 0, peer.Resumes);
        Assert.Empty(peer.ActivityReads);
        Assert.Equal(0, peer.DesktopArchives);
        Assert.DoesNotContain(peer.Native.Requests, request => request.GetProperty("method").GetString() is
            "thread/archive" or "thread/unsubscribe" or "turn/start" or "turn/interrupt");
    }

    [Theory(Timeout = 10000)]
    [InlineData("idle", 1, 0)]
    [InlineData("notLoaded", 0, 1)]
    public async Task QualifiedSharedDesktopUsesAnExactOwnerRouteWithoutLegacyDiscovery(string runtime, int desktopWrites, int nativeWrites)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var peer = new Peer(externalDesktop: true, legacyBus: false, sharedDesktop: true) { Runtime = runtime, ExternalPhase = runtime };
        var authority = await peer.Authority(ct);

        await peer.Archive.EnsureArchiveReadyAsync(Id, authority, ct);
        await peer.Archive.ArchiveThreadAsync(Id, authority, ct);

        Assert.Equal([(Id, "completed-turn"), (Id, "completed-turn"), (Id, "completed-turn")], peer.ActivityReads);
        Assert.Equal(0, peer.LegacyProbes);
        Assert.Equal(desktopWrites, peer.DesktopArchives);
        Assert.Equal(nativeWrites, peer.Archives);
        Assert.True(await peer.Archive.IsArchivedAsync(Id, authority.Epoch, ct));
        AssertNoNativeTakeover(peer);
    }

    [Theory(Timeout = 10000)]
    [InlineData("qualification", "source_changed")]
    [InlineData("activity", "archive_busy")]
    [InlineData("activity-during-read", "archive_busy")]
    [InlineData("conflicting-phase", "archive_state_unavailable")]
    public async Task QualifiedSharedDesktopRechecksAuthorityBeforeOwnerWrite(string change, string code)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var peer = new Peer(externalDesktop: true, legacyBus: false, sharedDesktop: true) { Runtime = "idle", ExternalPhase = "idle" };
        var authority = await peer.Authority(ct);
        peer.BeforeDesktopAdmission = () =>
        {
            switch (change)
            {
                case "qualification": peer.SharedDesktopQualified = false; break;
                case "activity": peer.Runtime = "active"; break;
                case "activity-during-read": peer.AfterArchiveActivityRead = () => peer.Runtime = "active"; break;
                case "conflicting-phase": peer.ExternalPhase = "notLoaded"; break;
            }
        };

        var fault = await Assert.ThrowsAsync<ApiFault>(() => peer.Archive.ArchiveThreadAsync(Id, authority, ct));

        Assert.Equal(code, fault.Code);
        Assert.Equal(0, peer.LegacyProbes + peer.DesktopArchives);
        AssertNoNativeArchiveOrTakeover(peer);
    }

    [Fact(Timeout = 10000)]
    public async Task ExternalDesktopAcknowledgementWithoutNativeArchiveEffectRemainsUnknown()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var peer = new Peer(externalDesktop: true, legacyBus: false);
        peer.PersistDesktopArchive = false;
        var authority = await peer.Authority(ct);
        var failure = await Assert.ThrowsAsync<ApiFault>(() => peer.Archive.ArchiveThreadAsync(Id, authority, ct));
        Assert.Equal("command_outcome_unknown", failure.Code);
        Assert.False(await peer.Archive.IsArchivedAsync(Id, authority.Epoch, ct));
        Assert.Equal(1, peer.DesktopArchives);
        AssertNoNativeArchiveOrTakeover(peer);
    }

    [Theory(Timeout = 10000)]
    [InlineData("running", "archive_busy")]
    [InlineData("waiting", "archive_busy")]
    [InlineData("unknown", "archive_state_unavailable")]
    [InlineData("mismatched-turn", "archive_state_unavailable")]
    [InlineData("missing-turn", "archive_state_unavailable")]
    [InlineData("nonterminal-turn", "archive_busy")]
    [InlineData("native-active", "archive_busy")]
    [InlineData("native-loaded", "archive_state_unavailable")]
    [InlineData("native-queue", "archive_busy")]
    [InlineData("native-incomplete-queue", "archive_state_unavailable")]
    [InlineData("legacy-queue", "archive_busy")]
    [InlineData("active-goal", "archive_busy")]
    public async Task UnverifiedOrBusyExternalDesktopNeverDispatches(string condition, string code)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var peer = new Peer(externalDesktop: true, legacyBus: false);
        switch (condition)
        {
            case "running": case "waiting": peer.ExternalPhase = condition; break;
            case "unknown": peer.ExternalPhase = null; break;
            case "mismatched-turn": peer.ExternalTurn = "other-turn"; break;
            case "missing-turn": peer.Turns = JsonSerializer.SerializeToElement(new { data = Array.Empty<object>(), nextCursor = (string?)null }); break;
            case "nonterminal-turn": peer.Turns = JsonSerializer.SerializeToElement(new { data = new[] { new { id = peer.ExternalTurn, status = "inProgress" } }, nextCursor = (string?)null }); break;
            case "native-active": peer.Runtime = "active"; break;
            case "native-loaded": peer.Runtime = "idle"; break;
            case "native-queue": peer.NativeQueue = JsonSerializer.SerializeToElement(new { data = new[] { new { id = "queued", clientUserMessageId = "operation", input = Array.Empty<object>() } }, nextCursor = (string?)null }); break;
            case "native-incomplete-queue": peer.NativeQueue = JsonSerializer.SerializeToElement(new { data = Array.Empty<object>(), nextCursor = "more" }); break;
            case "legacy-queue": peer.Queue.Value = JsonSerializer.SerializeToElement(new[] { new { id = "queued", text = "Synthetic", context = new { } } }); break;
            case "active-goal": peer.Goal = JsonSerializer.SerializeToElement(new { goal = new { threadId = Id, status = "active", objective = "Synthetic", tokensUsed = 0, timeUsedSeconds = 0 } }); break;
        }
        var authority = await peer.Authority(ct);
        var refusal = await Assert.ThrowsAsync<ApiFault>(() => peer.Archive.ArchiveThreadAsync(Id, authority, ct));
        Assert.Equal(code, refusal.Code);
        Assert.Equal(0, peer.DesktopArchives);
        AssertNoNativeArchiveOrTakeover(peer);
    }

    [Theory(Timeout = 10000)]
    [InlineData("activity", "archive_busy")]
    [InlineData("authority", "device_revoked")]
    [InlineData("replacement-turn", "source_changed")]
    [InlineData("queue", "archive_busy")]
    public async Task ExternalDesktopChangesDuringAdmissionPreventTheToolWrite(string change, string code)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var peer = new Peer(externalDesktop: true, legacyBus: false);
        var authority = await peer.Authority(ct);
        peer.BeforeDesktopAdmission = () =>
        {
            switch (change)
            {
                case "activity": peer.ExternalPhase = "running"; break;
                case "authority": peer.Authorized = false; break;
                case "replacement-turn":
                    peer.ExternalTurn = "new-completed-turn";
                    peer.Turns = JsonSerializer.SerializeToElement(new { data = new[] { new { id = peer.ExternalTurn, status = "completed" } }, nextCursor = (string?)null });
                    break;
                case "queue": peer.NativeQueue = JsonSerializer.SerializeToElement(new { data = new[] { new { id = "queued", clientUserMessageId = "operation", input = Array.Empty<object>() } }, nextCursor = (string?)null }); break;
            }
        };
        var refusal = await Assert.ThrowsAsync<ApiFault>(() => peer.Archive.ArchiveThreadAsync(Id, authority, ct));
        Assert.Equal(code, refusal.Code);
        Assert.Equal(0, peer.DesktopArchives);
        AssertNoNativeArchiveOrTakeover(peer);
    }

    [Fact(Timeout = 10000)]
    public async Task ExternalArchiveReadinessDoesNotAuthorizeMembershipAnnouncementWithoutTheLegacyBus()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var peer = new Peer(externalDesktop: true, legacyBus: false);
        var authority = await peer.Authority(ct);
        await peer.Archive.EnsureArchiveReadyAsync(Id, authority, ct);
        var availability = new DesktopThreadAvailability(peer.Native.Context, peer.Sessions, peer.Archive, peer.Desktop);
        var scope = peer.Native.Context.Capture(authority.Epoch);
        var admitted = false;
        var refusal = await Assert.ThrowsAsync<DesktopAvailabilityNotDispatched>(() => availability.AnnounceAsync(scope, Id, () =>
        {
            admitted = true;
            return Task.CompletedTask;
        }, ct));
        Assert.Equal("desktop_unavailable", Assert.IsType<ApiFault>(refusal.InnerException).Code);
        Assert.False(admitted);
        Assert.Single(peer.ActivityReads);
        Assert.Empty(peer.DesktopFactory.Connections);
        Assert.Equal(0, peer.DesktopArchives);
        AssertNoNativeArchiveOrTakeover(peer);
    }

    [Fact(Timeout = 10000)]
    public async Task MissingExternalActivityToolDoesNotAuthorizeNativeArchive()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var peer = new Peer(legacyBus: false);
        var authority = await peer.Authority(ct);
        var refusal = await Assert.ThrowsAsync<ApiFault>(() => peer.Archive.ArchiveThreadAsync(Id, authority, ct));
        Assert.Equal("desktop_unavailable", refusal.Code);
        Assert.Equal(0, peer.DesktopArchives);
        AssertNoNativeArchiveOrTakeover(peer);
    }

    [Fact(Timeout = 10000)]
    public async Task UnrecognizedLegacyOwnerResponseDoesNotAuthorizeAnExternalArchive()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var peer = new Peer(externalDesktop: true);
        peer.DesktopReply = "unknown";
        var authority = await peer.Authority(ct);
        var refusal = await Assert.ThrowsAsync<ApiFault>(() => peer.Archive.ArchiveThreadAsync(Id, authority, ct));
        Assert.Equal("archive_state_unavailable", refusal.Code);
        Assert.Empty(peer.ActivityReads);
        Assert.Equal(0, peer.DesktopArchives);
        AssertNoNativeArchiveOrTakeover(peer);
    }

    private static void AssertNoNativeArchiveOrTakeover(Peer peer)
    {
        Assert.DoesNotContain(peer.Native.Requests, request => request.GetProperty("method").GetString() == "thread/archive");
        AssertNoNativeTakeover(peer);
    }

    private static void AssertNoNativeTakeover(Peer peer) =>
        Assert.DoesNotContain(peer.Native.Requests, request => request.GetProperty("method").GetString() is
            "thread/resume" or "thread/unsubscribe" or "turn/start" or "turn/interrupt");

    [Fact(Timeout = 10000)]
    public async Task ArchiveSelectsTheExactNativeProviderForReadinessAndConfirmation()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var peer = new Peer(desktopArchive: true) { RequireExplicitProvider = true };
        var authority = await peer.Authority(ct);

        await peer.Archive.EnsureArchiveReadyAsync(Id, authority, ct);
        await peer.Archive.ArchiveThreadAsync(Id, authority, ct);

        Assert.True(await peer.Archive.IsArchivedAsync(Id, authority.Epoch, ct));
        var catalogReads = peer.Native.Requests.Where(request => request.GetProperty("method").GetString() == "thread/list").ToArray();
        Assert.NotEmpty(catalogReads);
        Assert.All(catalogReads, request => Assert.Equal(peer.ModelProvider,
            Assert.Single(request.GetProperty("params").GetProperty("modelProviders").EnumerateArray()).GetString()));
    }

    [Fact(Timeout = 10000)]
    public async Task SettledDesktopOwnerArchivesThroughTheAuditedAppToolAndNativeCatalog()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var peer = new Peer(desktopArchive: true); var authority = await peer.Authority(ct);
        await peer.Archive.EnsureArchiveReadyAsync(Id, authority, ct);
        Assert.Equal(0, peer.DesktopArchives);
        await peer.Archive.ArchiveThreadAsync(Id, authority, ct);
        Assert.Equal(1, peer.DesktopArchives); Assert.Equal(0, peer.Archives);
        Assert.True(await peer.Archive.IsArchivedAsync(Id, authority.Epoch, ct));
        Assert.DoesNotContain(peer.Native.Requests, request => request.GetProperty("method").GetString() is "thread/resume" or "thread/unsubscribe" or "turn/start" or "turn/interrupt");
    }

    [Theory(Timeout = 10000)]
    [InlineData("active-turn", "archive_busy")]
    [InlineData("runtime-active", "archive_busy")]
    [InlineData("pending-turn", "archive_busy")]
    [InlineData("running", "archive_busy")]
    [InlineData("waiting", "archive_busy")]
    [InlineData("request", "archive_busy")]
    [InlineData("unknown-phase", "archive_state_unavailable")]
    [InlineData("stale-owner", "source_changed")]
    [InlineData("stale-pending", "source_changed")]
    [InlineData("wrong-owner", "source_changed")]
    [InlineData("wrong-pending-owner", "source_changed")]
    [InlineData("wrong-generation", "source_changed")]
    [InlineData("native-queue", "archive_busy")]
    [InlineData("desktop-queue", "archive_busy")]
    [InlineData("goal", "archive_busy")]
    public async Task DesktopArchiveRequiresExactCurrentIdleOwnerAndCompleteEmptyWork(string scenario, string code)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var peer = new Peer(desktopArchive: true);
        switch (scenario)
        {
            case "active-turn": peer.OwnerActiveTurn = "live-turn"; break;
            case "runtime-active": peer.Runtime = "active"; break;
            case "pending-turn": peer.OwnerTurnActive = true; break;
            case "running": peer.DesktopPhase = "running"; break;
            case "waiting": peer.DesktopPhase = "waiting"; break;
            case "request": peer.OwnerRequests.Add(new JsonObject { ["id"] = "input" }); break;
            case "unknown-phase": peer.DesktopPhase = "unknown"; break;
            case "stale-owner": peer.OwnerCurrent = false; break;
            case "stale-pending": peer.PendingCurrent = false; break;
            case "wrong-owner": peer.OwnerName = "other-owner"; break;
            case "wrong-pending-owner": peer.PendingOwnerName = "other-owner"; break;
            case "wrong-generation": peer.OwnerGenerationOffset = 1; break;
            case "native-queue": peer.NativeQueue = JsonSerializer.SerializeToElement(new { data = new[] { new { id = "queued", clientUserMessageId = "operation", input = Array.Empty<object>() } }, nextCursor = (string?)null }); break;
            case "desktop-queue": peer.Queue.Value = JsonSerializer.SerializeToElement(new[] { new { id = "queued", text = "Synthetic", context = new { } } }); break;
            case "goal": peer.Goal = JsonSerializer.SerializeToElement(new { goal = new { threadId = Id, objective = "Synthetic goal", status = "active", tokensUsed = 0, timeUsedSeconds = 0 } }); break;
        }
        var authority = await peer.Authority(ct);
        var failure = await Assert.ThrowsAsync<ApiFault>(() => peer.Archive.EnsureArchiveReadyAsync(Id, authority, ct));
        Assert.Equal(code, failure.Code); Assert.Equal(0, peer.DesktopArchives); Assert.Equal(0, peer.Archives);
    }

    [Theory(Timeout = 10000)]
    [InlineData("owner", "source_changed")]
    [InlineData("source", "device_revoked")]
    [InlineData("turn", "archive_busy")]
    [InlineData("turn-id", "source_changed")]
    [InlineData("goal", "archive_busy")]
    public async Task DesktopArchiveRechecksAdmissionImmediatelyBeforeItsToolFrame(string change, string code)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var peer = new Peer(desktopArchive: true); var authority = await peer.Authority(ct);
        await peer.Archive.EnsureArchiveReadyAsync(Id, authority, ct);
        peer.BeforeDesktopAdmission = () =>
        {
            if (change == "owner") peer.OwnerCurrent = false;
            if (change == "source") peer.Authorized = false;
            if (change == "turn") peer.OwnerTurnActive = true;
            if (change == "turn-id") peer.Turns = JsonSerializer.SerializeToElement(new { data = new[] { new { id = "new-completed-turn", status = "completed" } }, nextCursor = (string?)null });
            if (change == "goal") peer.Goal = JsonSerializer.SerializeToElement(new { goal = new { threadId = Id, objective = "Synthetic goal", status = "active", tokensUsed = 0, timeUsedSeconds = 0 } });
        };
        var failure = await Assert.ThrowsAsync<ApiFault>(() => peer.Archive.ArchiveThreadAsync(Id, authority, ct));
        Assert.Equal(code, failure.Code); Assert.Equal(0, peer.DesktopArchives); Assert.Equal(0, peer.Archives);
    }

    [Theory(Timeout = 10000)]
    [InlineData("unknown", "command_outcome_unknown", null)]
    [InlineData("refused", "archive_unavailable", null)]
    [InlineData("unsupported", "desktop_incompatible", "adapt_pc_server")]
    [InlineData("no-effect", "command_outcome_unknown", null)]
    public async Task DesktopArchivePreservesKnownRefusalsAndUnknownOutcomes(string outcome, string code, string? action)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var peer = new Peer(desktopArchive: true); var authority = await peer.Authority(ct);
        peer.DesktopOutcome = outcome; peer.PersistDesktopArchive = outcome is not ("no-effect" or "refused" or "unsupported");
        var failure = await Assert.ThrowsAnyAsync<ApiFault>(() => peer.Archive.ArchiveThreadAsync(Id, authority, ct));
        Assert.Equal(code, failure.Code); Assert.Equal(action, failure.RequiredAction);
        Assert.Equal(1, peer.DesktopArchives); Assert.Equal(0, peer.Archives);
        Assert.Equal(outcome == "unknown", await peer.Archive.IsArchivedAsync(Id, authority.Epoch, ct));
        Assert.Equal(1, peer.DesktopArchives);
    }

    [Theory(Timeout = 10000)]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DesktopArchiveExcludesOwnerCommandsThroughAcknowledgementAndCatalogReadback(bool verifying)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var peer = new Peer(handoff: true, desktopArchive: true); var authority = await peer.Authority(ct);
        peer.HoldDesktopAcknowledgement = !verifying; peer.HoldArchiveVerification = verifying;
        var archiving = peer.Archive.ArchiveThreadAsync(Id, authority, ct);
        JsonElement? held = null;
        if (verifying) held = await peer.HeldVerification.Reader.ReadAsync(ct);
        else await peer.DesktopArchiveAdmitted.Reader.ReadAsync(ct);
        try
        {
            var scope = peer.Native.Context.Capture(authority.Epoch);
            var owner = await new ArchiveOwner(peer).OwnerAsync(Id, scope, default, ct);
            var commands = new DesktopOwnerCommands(peer.Desktop, id => peer.Sessions.HoldOwnerMutation(id));
            var failure = await Assert.ThrowsAnyAsync<ApiFault>(() => commands.StartTurnAsync(owner, new(), ct));
            Assert.Equal("archive_in_progress", failure.Code);
            Assert.DoesNotContain(peer.DesktopFactory.Connections.SelectMany(connection => connection.Methods), method => method == "thread-follower-start-turn");
            using var other = peer.Sessions.HoldOwnerMutation("other-chat", scope);
        }
        finally
        {
            if (held is { } request) peer.CompleteVerification(request);
            peer.DesktopAcknowledgement.TrySetResult();
        }
        await archiving;
        Assert.Equal(1, peer.DesktopArchives);
        Assert.DoesNotContain(peer.Native.Requests, request => request.GetProperty("method").GetString() is "thread/resume" or "thread/unsubscribe");
    }

    [Theory(Timeout = 10000)]
    [InlineData("start")]
    [InlineData("retry")]
    [InlineData("stop")]
    [InlineData("consent")]
    [InlineData("settings")]
    [InlineData("queue")]
    [InlineData("claim")]
    public async Task ArchiveAdmissionRefusesEveryOwnerMutationBeforeItsFirstFrame(string operation)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var peer = new Peer(desktopArchive: true); var authority = await peer.Authority(ct);
        var scope = peer.Native.Context.Capture(authority.Epoch);
        using var archiving = peer.Sessions.HoldArchive(Id, scope);
        var owner = await new ArchiveOwner(peer).OwnerAsync(Id, scope, default, ct);
        var inputs = await new ArchiveOwner(peer).FreshPendingAsync(Id, ct);
        var commands = new DesktopOwnerCommands(peer.Desktop, id => peer.Sessions.HoldOwnerMutation(id));
        Task Mutate() => operation switch
        {
            "start" => commands.StartTurnAsync(owner, new(), ct),
            "retry" => commands.StartTurnAsync(owner, new(), ct, retryBeforeDispatch: true),
            "stop" => commands.InterruptTurnAsync(owner, new(), ct),
            "consent" => commands.ReplyMcpElicitationAsync(owner, inputs, JsonValue.Create(42)!, new(), ct),
            "settings" => commands.UpdateComposerSettingsAsync(owner, new(), "model", null, ct),
            "queue" => commands.SetQueuedAsync(owner, [], [], ct),
            "claim" => commands.ClaimQueuedAsync(owner, "queued", ct),
            _ => throw new InvalidOperationException("Unsupported synthetic operation.")
        };
        var failure = await Assert.ThrowsAnyAsync<ApiFault>(Mutate);
        Assert.Equal("archive_in_progress", failure.Code);
        Assert.DoesNotContain(peer.DesktopFactory.Connections.SelectMany(connection => connection.Methods), method => method.StartsWith("thread-follower-", StringComparison.Ordinal));
    }

    [Fact(Timeout = 10000)]
    public async Task OwnerRoutingUsesArchiveExclusionWithoutTakingTheForeignWriter()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var desktop = await DesktopPeerFixture.CreateAsync();
        await using var native = new NativeSourcePeer(_ => new DesktopThreadObservations(desktop.Subscriptions));
        await using var sessions = new NativeSessionConnection(native.Context, native.Rpc, native.Observations, native.Clock);
        var epoch = await native.Context.IdentityAsync(ct); var scope = native.Context.Capture(epoch);
        var reads = new NativeDesktopReadOwner(native.Context, native.Observations, desktop.Subscriptions);
        var owner = new NativeMessageOwner(reads, desktop.Commands);
        var metadata = await NativeThreadReads.Metadata(native.Context, scope, "fixture", ct);
        using (var archiving = sessions.HoldArchive("fixture", scope))
        {
            var failure = await Assert.ThrowsAsync<ApiFault>(() => NativeOwnerRouting.HoldFallbackAsync(native.Context,
                native.Observations, owner, sessions, "fixture", scope, metadata, allowSharedDesktopQueue: false, ct));
            Assert.Equal("archive_in_progress", failure.Code);
        }
        var admitted = await NativeOwnerRouting.HoldFallbackAsync(native.Context, native.Observations, owner, sessions, "fixture", scope, metadata, allowSharedDesktopQueue: false, ct);
        using (admitted.Hold)
        {
            Assert.NotNull(admitted.Owner); Assert.NotNull(admitted.Hold);
            Assert.Equal("archive_busy", Assert.Throws<ApiFault>(() => sessions.HoldArchive("fixture", scope)).Code);
        }
        using var available = sessions.HoldArchive("fixture", scope);
        Assert.DoesNotContain(native.Requests, request => request.GetProperty("method").GetString() is "thread/resume" or "thread/unsubscribe");
    }

    [Fact(Timeout = 10000)]
    public async Task NativeArchiveRequiresActualRpcAndAffirmativeArchivedCatalogReadback()
    {
        var ct = TestContext.Current.CancellationToken; await using var peer = new Peer(); var authority = await peer.Authority(ct);
        await peer.Archive.EnsureArchiveReadyAsync(Id, authority, ct); Assert.Equal(0, peer.Archives);
        await peer.Archive.ArchiveThreadAsync(Id, authority, ct);
        Assert.Equal(1, peer.Archives); Assert.Equal([Id], peer.ArchivedIds); Assert.True(await peer.Archive.IsArchivedAsync(Id, authority.Epoch, ct));
        Assert.DoesNotContain(peer.Native.Requests, request => request.GetProperty("method").GetString() is "thread/resume" or "turn/start" or "turn/interrupt");
    }

    [Theory(Timeout = 10000)]
    [InlineData("desktop", "archive_unavailable")]
    [InlineData("discovery", "archive_state_unavailable")]
    [InlineData("active", "archive_busy")]
    [InlineData("flags", "archive_busy")]
    [InlineData("turn", "archive_busy")]
    [InlineData("queue", "archive_busy")]
    [InlineData("queue-incomplete", "archive_state_unavailable")]
    [InlineData("desktop-queue", "archive_busy")]
    [InlineData("goal", "archive_busy")]
    [InlineData("unknown-goal", "archive_state_unavailable")]
    [InlineData("loaded", "archive_release_pending")]
    public async Task UnsafeOrUnverifiedArchiveNeverDispatchesOrTakesOverAWriter(string condition, string code)
    {
        var ct = TestContext.Current.CancellationToken; await using var peer = new Peer(); var authority = await peer.Authority(ct);
        switch (condition)
        {
            case "desktop": peer.DesktopReply = "owner"; break;
            case "discovery": peer.DesktopReply = "unknown"; break;
            case "active": peer.Runtime = "active"; break;
            case "flags": peer.Flags = ["waitingOnUserInput"]; break;
            case "turn": peer.Turns = JsonSerializer.SerializeToElement(new { data = new[] { new { id = "turn", status = "inProgress" } }, nextCursor = (string?)null }); break;
            case "queue": peer.NativeQueue = JsonSerializer.SerializeToElement(new { data = new[] { new { id = "queued", clientUserMessageId = "operation", input = Array.Empty<object>() } }, nextCursor = (string?)null }); break;
            case "queue-incomplete": peer.NativeQueue = JsonSerializer.SerializeToElement(new { data = Array.Empty<object>(), nextCursor = "more" }); break;
            case "desktop-queue": peer.Queue.Value = JsonSerializer.SerializeToElement(new[] { new { id = "queued", text = "Synthetic", context = new { } } }); break;
            case "goal": peer.Goal = JsonSerializer.SerializeToElement(new { goal = new { threadId = Id, status = "active", objective = "Synthetic", tokensUsed = 0, timeUsedSeconds = 0 } }); break;
            case "unknown-goal": peer.Goal = JsonSerializer.SerializeToElement(new { }); break;
            case "loaded": peer.Runtime = "idle"; break;
        }
        var error = await Assert.ThrowsAsync<ApiFault>(() => peer.Archive.EnsureArchiveReadyAsync(Id, authority, ct));
        Assert.Equal(code, error.Code); Assert.True(error.Retryable); Assert.Equal(0, peer.Archives);
        Assert.DoesNotContain(peer.Native.Requests, request => request.GetProperty("method").GetString() is "thread/unsubscribe" or "thread/resume" or "turn/start" or "turn/interrupt");
    }

    [Fact(Timeout = 10000)]
    public async Task ArchiveMembershipDoesNotScanUnrelatedHistory()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var peer = new Peer { CatalogFault = "large" };
        var authority = await peer.Authority(ct);
        Assert.False(await peer.Archive.IsArchivedAsync(Id, authority.Epoch, ct));
        Assert.Equal(2, peer.Native.Requests.Count(r => r.GetProperty("method").GetString() == "thread/list"));
    }

    [Theory(Timeout = 10000)]
    [InlineData("partial")]
    [InlineData("extra")]
    [InlineData("missing")]
    [InlineData("contradictory")]
    [InlineData("incomplete")]
    public async Task MissingOrPartialCatalogNeverBecomesAnArchiveConfirmation(string condition)
    {
        var ct = TestContext.Current.CancellationToken; await using var peer = new Peer(); var authority = await peer.Authority(ct);
        peer.MissingCatalog = condition == "missing"; peer.Contradictory = condition == "contradictory"; peer.CatalogIncomplete = condition == "incomplete";
        peer.CatalogFault = condition;
        Assert.Null(await peer.Archive.IsArchivedAsync(Id, authority.Epoch, ct));
        Assert.Equal("archive_state_unavailable", (await Assert.ThrowsAsync<ApiFault>(() => peer.Archive.EnsureArchiveReadyAsync(Id, authority, ct))).Code);
        Assert.Equal(0, peer.Archives);
    }

    [Fact(Timeout = 10000)]
    public async Task RecheckingBeforeWirePreventsAnArchiveAfterAReadyCheckWasSuperseded()
    {
        var ct = TestContext.Current.CancellationToken; await using var peer = new Peer(); var authority = await peer.Authority(ct);
        await peer.Archive.EnsureArchiveReadyAsync(Id, authority, ct); peer.DesktopReply = "owner";
        Assert.Equal("archive_unavailable", (await Assert.ThrowsAsync<ApiFault>(() => peer.Archive.ArchiveThreadAsync(Id, authority, ct))).Code);
        Assert.Equal(0, peer.Archives);
    }

    [Theory(Timeout = 10000)]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MissingArchiveAcknowledgementOrEffectRemainsUnknownAndCanOnlyBeReadBack(bool loseAck)
    {
        var ct = TestContext.Current.CancellationToken; await using var peer = new Peer(); var authority = await peer.Authority(ct);
        peer.LoseArchiveAck = loseAck; peer.PersistArchive = loseAck;
        var error = await Assert.ThrowsAsync<ApiFault>(() => peer.Archive.ArchiveThreadAsync(Id, authority, ct));
        Assert.Equal("command_outcome_unknown", error.Code); Assert.Equal(1, peer.Archives);
        if (loseAck)
        {
            peer.Native.Clock.Now += TimeSpan.FromSeconds(31);
            Assert.Equal(authority.Epoch, await peer.Native.Context.IdentityAsync(ct));
        }
        Assert.Equal(loseAck, await peer.Archive.IsArchivedAsync(Id, authority.Epoch, ct)); Assert.Equal(1, peer.Archives);
    }

    [Fact(Timeout = 10000)]
    public async Task AlreadyArchivedStateAndRevokedAuthorityNeverCauseAnotherArchiveWrite()
    {
        var ct = TestContext.Current.CancellationToken; await using var peer = new Peer(); var authority = await peer.Authority(ct);
        peer.Archived = true; await peer.Archive.ArchiveThreadAsync(Id, authority, ct); Assert.Equal(0, peer.Archives);
        peer.Archived = false; peer.Authorized = false;
        Assert.Equal(401, (await Assert.ThrowsAsync<ApiFault>(() => peer.Archive.ArchiveThreadAsync(Id, authority, ct))).Status); Assert.Equal(0, peer.Archives);
    }

    [Fact(Timeout = 10000)]
    public async Task ExactNativeArchiveRefusalDoesNotBecomeUnknownDelivery()
    {
        var ct = TestContext.Current.CancellationToken; await using var peer = new Peer(); var authority = await peer.Authority(ct);
        peer.RefuseArchive = true;
        Assert.Equal("archive_unavailable", (await Assert.ThrowsAsync<ApiFault>(() => peer.Archive.ArchiveThreadAsync(Id, authority, ct))).Code);
        Assert.Equal(1, peer.Archives); Assert.False(await peer.Archive.IsArchivedAsync(Id, authority.Epoch, ct));
    }

    [Theory(Timeout = 10000)]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AnAdmittedNativeSendPreventsArchiveOnTheSameConnection(bool handoff)
    {
        var ct = TestContext.Current.CancellationToken; await using var peer = new Peer(handoff); var authority = await peer.Authority(ct);
        var scope = peer.Native.Context.Capture(authority.Epoch);
        // This is the sender's actual shared hold, before its resume/turn bytes.
        using var send = await peer.Sessions.HoldAsync(Id, scope, ct);
        var error = await Assert.ThrowsAsync<ApiFault>(() => peer.Archive.ArchiveThreadAsync(Id, authority, ct));
        Assert.Equal("archive_busy", error.Code); Assert.True(error.Retryable); Assert.Equal(0, peer.Archives);
        Assert.DoesNotContain(peer.Native.Requests, request => request.GetProperty("method").GetString() == "thread/archive");
    }

    [Theory(Timeout = 10000)]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task ArchiveExcludesNewNativeTurnsThroughAcknowledgementAndVerification(bool handoff, bool verifying)
    {
        var ct = TestContext.Current.CancellationToken; await using var peer = new Peer(handoff); var authority = await peer.Authority(ct);
        var scope = peer.Native.Context.Capture(authority.Epoch);
        peer.HoldArchiveAcknowledgement = !verifying; peer.HoldArchiveVerification = verifying;
        var archive = peer.Archive.ArchiveThreadAsync(Id, authority, ct);
        var pending = await (verifying ? peer.HeldVerification.Reader : peer.HeldArchive.Reader).ReadAsync(ct);
        try
        {
            var error = await Assert.ThrowsAsync<ApiFault>(() => peer.StartNative(authority, ct));
            Assert.Equal("archive_in_progress", error.Code); Assert.True(error.Retryable);
            Assert.Equal(0, peer.Resumes); Assert.Equal(0, peer.Starts);
            using var independent = await peer.Sessions.HoldAsync("another-chat", scope, ct); Assert.NotNull(independent);
        }
        finally
        {
            if (verifying) peer.CompleteVerification(pending); else peer.Native.Stream.Reply(pending, new { });
            await archive;
        }
        using var released = await peer.Sessions.HoldAsync(Id, scope, ct); Assert.NotNull(released);
        Assert.Equal(1, peer.Archives);
    }
}
