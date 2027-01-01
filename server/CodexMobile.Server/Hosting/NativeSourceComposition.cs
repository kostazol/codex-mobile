using CodexMobile.Contracts;
using CodexMobile.Core;
using CodexMobile.Core.Codex;
using CodexMobile.Core.Status;
using CodexMobile.Core.Catalog;
using CodexMobile.Infrastructure.Codex;
using CodexMobile.Infrastructure.Codex.Composer;
using CodexMobile.Infrastructure.Codex.Catalog;
using CodexMobile.Core.Subagents;
using CodexMobile.Infrastructure.Codex.Subagents;
using CodexMobile.Core.History;
using CodexMobile.Infrastructure.Codex.History;
using CodexMobile.Core.Attachments;
using CodexMobile.Core.Authorization;
using CodexMobile.Core.Observation;
using CodexMobile.Infrastructure.Codex.Observation;
using CodexMobile.Core.Composer;
using CodexMobile.Core.Commands;
using CodexMobile.Infrastructure.Codex.Queues;
using CodexMobile.Infrastructure.Codex.Chats;
using CodexMobile.Core.Persistence;

namespace CodexMobile.Server.Hosting;

public static class NativeSourceComposition
{
    private const string CodexLbUsageClient = "codex-lb-usage";

    private sealed class ActiveProxyFactory(ManagedCodexExecutable selection, string home, bool startDaemon) : IRpcTransportFactory
    {
        public Task<IRpcTransport> ConnectAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var executable = selection.Resolve();
            var proxy = new ProxyTransportFactory(executable, home);
            return startDaemon
                ? new PreparedProxyTransportFactory(proxy, new ManagedDaemonStartup(executable, home).EnsureAsync).ConnectAsync(cancellationToken)
                : proxy.ConnectAsync(cancellationToken);
        }
    }

    public static void AddCodexSource(this IServiceCollection services)
    {
        services.AddHttpClient<NativeDictation>(client => client.Timeout = Timeout.InfiniteTimeSpan)
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false, ConnectTimeout = TimeSpan.FromSeconds(10) });
        services.AddHttpClient(CodexLbUsageClient)
            .RemoveAllLoggers()
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false, UseProxy = false });
        services.AddSingleton<ICodexSource>(provider =>
        {
            var settings = provider.GetRequiredService<IConfiguration>().GetSection("Bff:Native").Get<NativeSourceSettings>() ?? new();
            settings.Validate(); if (!settings.Enabled) return new DisconnectedSource();
            var clock = provider.GetRequiredService<TimeProvider>();
            var executable = new ManagedCodexExecutable(settings.CodexExecutable, settings.CodexHome);
            var localCodexLb = settings.AccountMode == NativeSourceSettings.LocalCodexLbMode;
            LocalAccountAuthority? managedAccount = null;
            IAsyncDisposable[] accountResources = [];
            if (!localCodexLb)
            {
                var account = new LocalAccountSource(Path.Combine(settings.CodexHome, "auth.json"), settings.CodexExecutable,
                    executable.Resolve, selected => new ManagedAuthReader(new NativeRpc(
                        new StdioTransportFactory(selected, settings.CodexHome), clock, NativeRpcMode.ManagedAccountReader)));
                var refreshes = new NativeRefreshCache(clock);
                managedAccount = new LocalAccountAuthority(account, refreshes);
                accountResources = [account, refreshes];
            }
            var localAuthority = settings.SharedManagedProfile ? new LocalCodexLbAuthority(settings.CodexHome,
                () => provider.GetRequiredService<DeviceAuthorization>().Identity, followAccountMode: !localCodexLb) : null;
            var proxy = new ActiveProxyFactory(executable, settings.CodexHome, settings.StartDaemon);
            var sharedMode = settings.ObservationMode == "shared";
            var liveEvents = provider.GetService<CodexMobile.Core.Observation.LiveEventHub>();
            var rpc = new NativeRpc(proxy, clock, NativeRpcMode.Shared, managedAccount,
                preserveUnhandledServerRequests: sharedMode, localCodexLb: localAuthority);
            if (liveEvents is not null)
            {
                rpc.Notification += notice => liveEvents.Publish(ExtractNotificationThreadId(notice));
            }
            DesktopSubscriptions? desktop = null; DesktopIpcClient? ipc = null;
            IThreadObservations observations = settings.ObservationMode == "desktop"
                ? new DesktopThreadObservations(desktop = new DesktopSubscriptions(ipc = new DesktopIpcClient(new DesktopIpcTransportFactory(settings.CodexHome), clock), clock))
                : new SessionThreadObservations(rpc);
            if (liveEvents is not null && desktop is not null)
            {
                desktop.Changed += change => liveEvents.Publish(change.Thread.Id);
            }
            var context = new NativeSourceContext(rpc, observations, accountResources);
            var projectState = new ProjectStateReader(settings.CodexHome);
            var appTools = new DesktopProjectTools(new DesktopProjectToolsTransport(settings.CodexHome));
            var projectTools = sharedMode
                ? new DesktopProjectTools(new DesktopProjectToolsTransport(settings.CodexHome, requireSharedDesktopOwner: true))
                : appTools;
            var owners = desktop is null ? null : new NativeDesktopReadOwner(context, observations, desktop, appTools);
            var wake = desktop is null ? null : provider.GetService<CodexMobile.Core.Hosting.IDesktopApplicationHost>() as IDesktopQueueWake;
            var background = provider.GetService<CodexMobile.Core.Storage.BackgroundFailures>();
            var scheduler = (sharedMode || desktop is not null) && OperatingSystem.IsWindows()
                ? new NativeScheduledTasks(context, new DesktopAutomationStore(settings.CodexHome),
                    new ManualAutomationRuns(provider.GetRequiredService<IPrivateDocuments>()), projectTools, clock, projectState)
                : null;
            var uploads = provider.GetService<AttachmentStore>(); var auth = provider.GetService<DeviceAuthorization>(); var server = provider.GetService<ServerSettings>();
            var projectCache = server is null || auth is null ? null : new ProjectCacheSettings(
                new(server.StateDirectory), () => auth.Identity, settings.ObservationMode,
                () => liveEvents?.Publish(null), () => background?.Record("cache")) { EnableCatalog = true };
            var catalog = new NativeCatalog(context, observations, clock, projectState, owners,
                desktop is not null || sharedMode ? projectTools : null, projectCache) { Scheduler = scheduler };
            var roots = server is not null ? new MediaRoots(Path.Combine(server.StateDirectory, "uploads"), settings.CodexHome) : null;
            var attachments = roots is not null && uploads is not null && auth is not null ? new NativeHistoryAttachments(context, roots, uploads, auth, clock) : null;
            var media = roots is not null && uploads is not null && auth is not null ? new NativeHistoricalMedia(context, roots, uploads, auth, attachments) : null;
            var children = new NativeSubagents(context, observations, clock);
            var storedContext = new NativeStoredContext(settings.CodexHome);
            var sharedInput = sharedMode ? new SharedNativeQuestions(context, rpc, storedContext) : null;
            var activity = new NativeActivity(context, observations, clock, owners, children, sharedContinuation: sharedMode, sharedMessageEditing: sharedMode);
            var questions = new NativeQuestions(context, observations, clock, owners, sharedInput);
            void Invalidate(string id, string epoch)
            {
                activity.Invalidate(id); questions.Invalidate(id);
                try { catalog.ThreadChanged(epoch, id); } catch (ApiFault error) when (error.Code == "source_changed") { }
                liveEvents?.Publish(id);
            }
            var choices = new NativeComposerCatalog(context, clock);
            var sessions = new NativeSessionConnection(context, rpc, observations, desktop is null ? null : clock, sharedDesktop: sharedMode);
            var ownerCommands = desktop is null ? null : new DesktopOwnerCommands(ipc!, id => sessions.HoldOwnerMutation(id));
            var commands = desktop is null ? null : new NativeDesktopCommandOwner(owners!, desktop, ownerCommands!);
            var desktopQueue = DesktopPendingQueue.ForProfile(settings.CodexHome);
            var retry = commands is null && !sharedMode ? null : new NativeTurnRetry(context, commands, Invalidate, sharedMode ? sessions : null, desktopQueue);
            var edit = sharedMode ? new NativeEditMessage(context, sessions, Invalidate) : null;
            var messageOwner = desktop is null ? null : new NativeMessageOwner(owners!, ownerCommands!);
            var metadataGeneration = new NativeTitleGeneration(context, rpc, observations);
            var titles = new NativeThreadTitles(context, metadataGeneration, Invalidate);
            var messages = new NativeMessages(context, observations, choices, sessions, messageOwner, Invalidate, clock, titles, wake, desktopQueue,
                preferLoadedSession: sharedMode, predictionContext: sharedMode ? storedContext : null,
                desktopSpeed: sharedMode && OperatingSystem.IsWindows() ? projectTools : null,
                savedSpeed: sharedMode ? new DesktopSavedSpeed(settings.CodexHome) : null);
            var archiveIpc = ipc ?? new DesktopIpcClient(new DesktopIpcTransportFactory(settings.CodexHome), clock);
            var archive = new NativeChatArchive(context, sessions, archiveIpc, desktopQueue,
                ownsDesktop: ipc is null, observations: observations, forgetMembership: catalog.ForgetArchived,
                desktopOwners: commands, desktopArchive: projectTools, desktopActivity: desktop is not null || sharedMode ? projectTools : null,
                useSharedDesktop: sharedMode ? () => true : null);
            var memberships = new DesktopProjectMemberships(context, projectState, provider.GetRequiredService<IPrivateDocuments>(),
                projectTools, clock,
                () => provider.GetRequiredService<CodexMobile.Core.Storage.BackgroundFailures>().Record("cache"), runWorker: false,
                availability: sharedMode ? null : new DesktopThreadAvailability(context, sessions, archive, archiveIpc));
            NativeQueues? queue = null;
            if (attachments is not null)
            {
                var attachmentFiles = provider.GetRequiredService<IAttachmentFiles>();
                queue = new NativeQueues(context, observations, choices, sessions, messages, attachments, messageOwner,
                    desktop is null ? null : desktopQueue,
                    new NativeQueueImages(attachmentFiles), new AttachmentContext(UploadsDirectory: roots?.UploadsDirectory, CodexHome: roots?.CodexHome, DesktopTempDirectory: roots?.DesktopTempDirectory), Invalidate, clock, wake,
                    background is null ? null : () => background.Record("queue"), inputPreparer: new NativeQueueInputPreparer(executable.Resolve, attachmentFiles));
            }
            var answers = new NativeQuestionAnswers(context, questions, commands, messages, Invalidate, sharedInput);
            var result = new NativeCodexSource(context, observations, clock, catalog, children, new NativeActivityDetails(context, clock), media,
                uploads: uploads is not null, timeline: new NativeTimeline(context, observations, clock, attachments),
                history: new NativeHistory(context, clock, attachments, editMessages: edit is not null, storedContext: storedContext), activity: activity, questions: questions,
                retry: retry, answers: answers, messages: messages, queues: queue, goals: new NativeGoals(context, sessions, messageOwner, Invalidate),
                chats: new NativeChatLifecycle(context, observations, catalog, sessions, clock, memberships), dictation: localCodexLb ? null : provider.GetRequiredService<NativeDictation>(),
                pushSubscriptions: () => new NativePushSubscriptions(new NativePushReader(context, owners).Capture,
                    sharedMode ? null : new DesktopPushSubscriptions(context, () => new DesktopIpcClient(new DesktopIpcTransportFactory(settings.CodexHome), clock), clock),
                    clock, () => provider.GetRequiredService<CodexMobile.Core.Storage.BackgroundFailures>().Record("push")), startProjectMemberships: memberships.Start,
                archive: archive, edit: edit, composerPredictions: sharedMode ? new(context, clock, metadataGeneration, archive, storedContext: storedContext) : null)
                {
                    Scheduler = scheduler, HookDesktopOwners = owners, StoredContext = storedContext, LocalCodexLb = localCodexLb,
                    CodexLbUsage = localAuthority is null ? null : new(provider.GetRequiredService<IHttpClientFactory>().CreateClient(CodexLbUsageClient),
                        () => CodexLbKey.Read(settings.CodexHome))
                };
            return result;
        });
        services.AddSingleton<ISessionStatusSource>(provider => provider.GetRequiredService<ICodexSource>() as ISessionStatusSource ?? new UnsupportedStatusSource());
        services.AddSingleton<SessionStatusQuery>();
        services.AddSingleton<IProjectCatalogSource>(provider => provider.GetRequiredService<ICodexSource>() as IProjectCatalogSource ?? new UnsupportedCatalogSource());
        services.AddSingleton<IThreadCatalogSource>(provider => provider.GetRequiredService<ICodexSource>() as IThreadCatalogSource ?? new UnsupportedCatalogSource());
        services.AddSingleton<CatalogQueries>();
        services.AddSingleton<ScheduledTaskCommands>();
        services.AddSingleton<ISubagentSource>(provider => provider.GetRequiredService<ICodexSource>() as ISubagentSource ?? new UnsupportedSubagents());
        services.AddSingleton<SubagentQuery>();
        services.AddSingleton<IActivityDetailSource>(provider => provider.GetRequiredService<ICodexSource>() as IActivityDetailSource ?? new UnsupportedDetails());
        services.AddSingleton<ActivityDetailQuery>();
        services.AddSingleton<IHistoricalAttachmentSource>(provider => provider.GetRequiredService<ICodexSource>() as IHistoricalAttachmentSource ?? new UnsupportedMedia());
        services.AddSingleton<HistoricalAttachmentQuery>();
        services.AddSingleton<ITimelineSource>(provider => provider.GetRequiredService<ICodexSource>() as ITimelineSource ?? new UnsupportedTimeline());
        services.AddSingleton<IHistorySource>(provider => provider.GetRequiredService<ICodexSource>() as IHistorySource ?? new UnsupportedHistory());
        services.AddSingleton<LazyHistoryIndex>();
        services.AddSingleton<IActivitySource>(provider => provider.GetRequiredService<ICodexSource>() as IActivitySource ?? new UnsupportedObservations());
        services.AddSingleton<IQuestionSource>(provider => provider.GetRequiredService<ICodexSource>() as IQuestionSource ?? new UnsupportedObservations());
        services.AddSingleton<ActivityQuery>(); services.AddSingleton<QuestionQuery>();
        services.AddSingleton<IComposerOptionsSource>(provider => provider.GetRequiredService<ICodexSource>() as IComposerOptionsSource ?? new UnsupportedComposer());
        services.AddSingleton<IComposerSpeedSource>(provider => provider.GetRequiredService<ICodexSource>() as IComposerSpeedSource ?? new UnsupportedComposer());
        services.AddSingleton<IConnectSessionSource>(provider => provider.GetRequiredService<ICodexSource>() as IConnectSessionSource ?? new UnsupportedComposer());
        services.AddSingleton<ComposerQuery>(); services.AddSingleton<ComposerSpeedCommand>(); services.AddSingleton<SessionConnect>();
    }
    public static void AddNativeProjectWorker(this IServiceCollection services) => services.AddHostedService<NativeProjectWorker>();
    private sealed class NativeProjectWorker(ICodexSource source) : IHostedService
    {
        public Task StartAsync(CancellationToken ct)
        { ct.ThrowIfCancellationRequested(); if (source is NativeCodexSource native) native.StartProjectMemberships(); return Task.CompletedTask; }
        // NativeChatLifecycle owns cancellation/drain, before the state lease is released.
        public Task StopAsync(CancellationToken ct) => Task.CompletedTask;
    }
    private static string? ExtractNotificationThreadId(RpcNotification notice)
    {
        if (notice.Parameters is not { ValueKind: System.Text.Json.JsonValueKind.Object } obj) return null;
        if (obj.TryGetProperty("threadId", out var direct) && direct.ValueKind == System.Text.Json.JsonValueKind.String)
            return direct.GetString();
        if (obj.TryGetProperty("thread", out var thread) && thread.ValueKind == System.Text.Json.JsonValueKind.Object &&
            thread.TryGetProperty("id", out var nested) && nested.ValueKind == System.Text.Json.JsonValueKind.String)
            return nested.GetString();
        return null;
    }

    private sealed class UnsupportedStatusSource : ISessionStatusSource
    {
        public Task<SessionStatusPage> SessionStatusAsync(string threadId, string expectedEpoch, CancellationToken cancellationToken) =>
            Task.FromException<SessionStatusPage>(new ApiFault(501, "not_supported", "Update the PC backend to view context and usage limits."));
    }
    private sealed class UnsupportedCatalogSource : IProjectCatalogSource, IThreadCatalogSource
    {
        public Task<ProjectPage> ProjectsAsync(string epoch, string? cursor, string query, CancellationToken ct) => Task.FromException<ProjectPage>(new ApiFault(501, "not_supported", "Projects are not supported by this backend."));
        public Task<ThreadPage> ThreadsAsync(string epoch, string? cursor, ThreadFilter filter, CancellationToken ct) => Task.FromException<ThreadPage>(new ApiFault(503, "migration_incomplete", "The chat catalog has not been composed for this migration candidate."));
    }
    private sealed class UnsupportedSubagents : ISubagentSource
    {
        public Task<SubagentPage> SubagentsAsync(string id, string epoch, string? cursor, CancellationToken ct) => Task.FromException<SubagentPage>(new ApiFault(501, "not_supported", "Update the PC backend to view subagents."));
    }
    private sealed class UnsupportedDetails : IActivityDetailSource
    {
        public Task<ActivityDetail> ActivityDetailAsync(string id, string turnId, string itemId, string epoch, CancellationToken ct) => Task.FromException<ActivityDetail>(new ApiFault(501, "not_supported", "Update the PC backend to view activity details."));
    }
    private sealed class UnsupportedMedia : IHistoricalAttachmentSource
    {
        public Task<AttachmentContent> ReadAttachmentAsync(string id, string turn, string item, string attachment, string epoch, Func<Task> verify, CancellationToken ct) => Task.FromException<AttachmentContent>(new ApiFault(501, "not_supported", "Update the PC backend to open message attachments."));
    }
    private sealed class UnsupportedTimeline : ITimelineSource
    {
        public Task<TimelinePage> EventsAsync(string id, string turnId, string epoch, string? cursor, CancellationToken ct) => Task.FromException<TimelinePage>(new ApiFault(501, "not_supported", "Update the PC backend to view ordered turn events."));
    }
    private sealed class UnsupportedHistory : IHistorySource
    {
        public Task<HistoryPage> HistoryAsync(string id, string epoch, string? cursor, bool summaryOnly, CancellationToken ct) => Task.FromException<HistoryPage>(new ApiFault(503, "migration_incomplete", "The history reader has not been composed for this migration candidate."));
    }
    private sealed class UnsupportedObservations : IActivitySource, IQuestionSource
    {
        public Task<ActivitySnapshot> ActivityAsync(string id, string epoch, CancellationToken ct) => Task.FromException<ActivitySnapshot>(new ApiFault(501, "not_supported", "Activity summaries are not supported by this backend."));
        public Task<QuestionPage> QuestionsAsync(string id, string epoch, CancellationToken ct) => Task.FromException<QuestionPage>(new ApiFault(501, "not_supported", "Update the PC backend to view questions."));
    }
    private sealed class UnsupportedComposer : IComposerOptionsSource, IComposerSpeedSource, IConnectSessionSource
    {
        public Task<ComposerOptions> ComposerAsync(string id, string epoch, CancellationToken ct) => Task.FromException<ComposerOptions>(new ApiFault(501, "not_supported", "Update the PC backend to use the composer."));
        public Task ChangeSpeedAsync(string id, ComposerSpeedChange request, CommandContext authority, CancellationToken ct) => Task.FromException(new ApiFault(501, "not_supported", "Update the PC backend to change speed."));
        public Task ConnectSessionAsync(string id, CommandContext authority, CancellationToken ct) => Task.FromException(new ApiFault(501, "not_supported", "Session connection is unavailable."));
    }
}
