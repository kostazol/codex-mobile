using System.Text;
using System.Text.Json;
using CodexMobile.Contracts;
using CodexMobile.Core;
using CodexMobile.Core.Codex;
using CodexMobile.Core.Persistence;
using CodexMobile.Core.Status;
using CodexMobile.Core.Catalog;
using CodexMobile.Infrastructure.Codex.Catalog;
using CodexMobile.Core.Subagents;
using CodexMobile.Infrastructure.Codex.Subagents;
using CodexMobile.Core.History;
using CodexMobile.Core.Observation;
using CodexMobile.Core.Commands;
using CodexMobile.Core.Queues;
using CodexMobile.Infrastructure.Codex.Observation;
using CodexMobile.Infrastructure.Codex.History;
using CodexMobile.Infrastructure.Codex.Composer;
using CodexMobile.Core.Composer;
using CodexMobile.Infrastructure.Codex.Queues;
using CodexMobile.Infrastructure.Codex.Chats;

namespace CodexMobile.Infrastructure.Codex;

/// <summary>Feature composition over the portable source context; unrelated features remain in their owning modules.</summary>
public sealed partial class NativeCodexSource(NativeSourceContext context, IThreadObservations observations, TimeProvider clock, NativeCatalog? catalog = null, NativeSubagents? subagents = null, NativeActivityDetails? details = null, NativeHistoricalMedia? media = null, bool uploads = false, NativeTimeline? timeline = null, NativeHistory? history = null, NativeActivity? activity = null, NativeQuestions? questions = null, NativeTurnRetry? retry = null, NativeQuestionAnswers? answers = null, NativeMessages? messages = null, NativeQueues? queues = null, NativeGoals? goals = null, NativeChatLifecycle? chats = null, NativeDictation? dictation = null, Func<CodexMobile.Core.Push.IPushSubscriptions>? pushSubscriptions = null, Action? startProjectMemberships = null, NativeChatArchive? archive = null, NativeEditMessage? edit = null, NativeComposerPredictions? composerPredictions = null) : ICodexSource, IScheduledTaskHost, ISourceSnapshotProvider, ISessionStatusSource, IProjectCatalogSource, IThreadCatalogSource, ISubagentSource, IActivityDetailSource, IHistoricalAttachmentSource, ITimelineSource, IHistorySource, IThreadWorkingDirectorySource, IActivitySource, IQuestionSource, ITurnRetrySource, IUsageLimitContinuationSource, ICapacityRetrySource, IQuestionAnswerSource, IComposerOptionsSource, IComposerSpeedSource, IComposerPredictionSource, IConnectSessionSource, ILegacyQueueRecoveryPolicy, IEditMessageSource
{
    private readonly object disposalGate = new();
    private NativeSourceContext HookContext => context;
    public NativeLoadSnapshot NativeLoad => context.Load;
    private Task? disposal;
    public NativeStoredContext? StoredContext { private get; init; }
    public CodexLbUsage? CodexLbUsage { private get; init; }
    public IScheduledTasks? Scheduler { get; init; }
    public bool LocalCodexLb { private get; init; }
    private bool UsesLocalCodexLb => LocalCodexLb || context.VerifiedLocalCodexLb;
    private bool SupportsUsageLimitContinuation => retry is not null && (!UsesLocalCodexLb || CodexLbUsage is not null);
    public bool SupportsCapacityRetry => retry is not null && catalog is not null;
    bool ILegacyQueueRecoveryPolicy.AllowUnscopedRecovery => !UsesLocalCodexLb;
    // The host starts recovery only after acquiring its private-state lease.
    public void StartProjectMemberships()
    {
        startProjectMemberships?.Invoke();
        catalog?.StartCatalog();
    }
    // This is a partial migration candidate, never a claim that unavailable
    // legacy features have been ported. The cutover manifest remains pending.
    public Capabilities Capabilities => new() { SessionStatus = true, UsageLimitContinuation = SupportsUsageLimitContinuation, UsageLimitAutoSettings = retry is not null, Projects = catalog is not null, ScheduledTasks = Scheduler is not null, RenameThreads = chats is not null, CreateThreads = chats is not null, ArchiveThreads = archive is not null, MessageBranching = chats is not null, Subagents = subagents is not null, ActivityDetails = details is not null, Attachments = uploads, HistoricalAttachments = media is not null, Timeline = timeline is not null && history is not null, Activity = activity is not null, Questions = questions is not null, Composer = messages is not null, ComposerPredictions = composerPredictions is not null, SessionConnect = messages is not null, Commands = messages is not null && queues is not null, MessageQueue = queues is not null, Plugins = messages is not null, Dictation = !UsesLocalCodexLb && dictation is not null, LiveEvents = catalog is not null || history is not null || activity is not null };
    public SourceHealth Health => context.Health;
    public async Task<string> IdentityAsync(CancellationToken cancellationToken)
    {
        var epoch = await context.IdentityAsync(cancellationToken).ConfigureAwait(false);
        catalog?.WarmCatalog(epoch);
        return epoch;
    }
    public SourceSnapshot CaptureSnapshot(string expectedEpoch)
    { var scope = context.Capture(expectedEpoch); return new(scope.Epoch, scope.Version, () => context.Check(scope)); }
    private static int Bytes(JsonElement value) => Encoding.UTF8.GetByteCount(LegacyJson.Stringify(value));
    public async Task<SessionStatusPage> SessionStatusAsync(string threadId, string expectedEpoch, CancellationToken cancellationToken)
    {
        var scope = context.Capture(expectedEpoch);
        var metadata = await context.ReadAsync(scope, "thread/read", new { threadId, includeTurns = false }, cancellationToken).ConfigureAwait(false);
        var thread = UsageProjection.Field(metadata, "thread");
        if (UsageProjection.Text(UsageProjection.Field(thread, "id")) != threadId || Bytes(thread) > 1048576)
            throw new ApiFault(502, "subagent_source_invalid", "Codex supplied unavailable or oversized thread metadata.");
        var summary = observations.Observed().FirstOrDefault(value => value.Id == threadId) ?? new(threadId, UsageProjection.Text(UsageProjection.Field(thread, "name")) is { Length: > 0 } name ? name[..Math.Min(160, name.Length)] : "Chat", 0, "unknown", false, null);
        context.Check(scope);
        // Both measurements are independent. A quota outage must not erase a
        // valid context sample, nor imply a full remaining balance.
        var usageTask = ReadUsageAsync(summary, thread, scope, cancellationToken);
        var rateTask = ReadLimitsAsync(scope, cancellationToken);
        await Task.WhenAll(usageTask, rateTask).ConfigureAwait(false);
        await context.RequireAsync(scope, cancellationToken).ConfigureAwait(false);
        var rate = await rateTask.ConfigureAwait(false);
        return new(1, threadId, UsageProjection.Context(await usageTask.ConfigureAwait(false)), rate.Limits, rate.LimitsUnavailableReason, rate.Truncated, clock.GetUtcNow().ToUnixTimeMilliseconds());
    }
    private async Task<ContextMeasurement?> ReadUsageAsync(ThreadSummary summary, JsonElement thread, NativeReadScope scope, CancellationToken cancellationToken)
    {
        ContextMeasurement? live = null;
        try { live = await observations.ContextAsync(summary, scope.Version, cancellationToken).ConfigureAwait(false); }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (ApiFault error) when (error.Code == "source_changed") { throw; }
        catch { /* A retired or unavailable peer can leave a saved sample. */ }
        if (live is { Window: > 0, TotalTokens: not null } || StoredContext is null) return live;
        try { return await StoredContext.ReadAsync(summary.Id, thread, cancellationToken).ConfigureAwait(false) ?? live; }
        catch (Exception error) when (error is IOException or ArgumentException or UnauthorizedAccessException or NotSupportedException or JsonException) { return live; }
    }
    private async Task<LimitMeasurements> ReadLimitsAsync(NativeReadScope scope, CancellationToken cancellationToken)
    {
        if (LocalCodexLb || scope.VerifiedLocalCodexLb)
            return CodexLbUsage is { } usage && scope.CodexLbBaseUri is { } route
                ? await usage.ReadAsync(route, ct => context.RequireAsync(scope, ct), cancellationToken).ConfigureAwait(false)
                : new([], "Usage limits are unavailable for the active Codex LB provider.", false);
        var rate = await ReadOpenAiLimitsAsync(scope, cancellationToken).ConfigureAwait(false);
        return rate.ValueKind == JsonValueKind.Undefined ? MissingLimits() : UsageProjection.Limits(rate);
    }
    private async Task<JsonElement> ReadOpenAiLimitsAsync(NativeReadScope scope, CancellationToken cancellationToken, string? threadId = null)
    {
        try
        {
            object parameters = threadId is null ? new { excludeResetCreditDetails = true } : new { excludeResetCreditDetails = true, threadId };
            var rate = await context.ReadAsync(scope, "account/rateLimits/read", parameters, cancellationToken).ConfigureAwait(false);
            var accountId = UsageProjection.Field(rate, "accountId");
            if (rate.ValueKind is not (JsonValueKind.Object or JsonValueKind.Array) || Bytes(rate) > 131072 || UsageProjection.Truthy(accountId) && !string.IsNullOrEmpty(scope.AccountId) && UsageProjection.Text(accountId) != scope.AccountId) return default;
            return rate;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (ApiFault error) when (error.Code == "source_changed") { throw; }
        catch { return default; }
    }
    private static LimitMeasurements MissingLimits() => new([], "Usage limits could not be read from the current Codex account. Retry.", false);

    public Task<UsageLimitContinuationReadiness> CheckUsageLimitContinuationAsync(string threadId, string turnId, string epoch, CancellationToken ct) =>
        UsageLimitRetry().CheckUsageLimitContinuationAsync(threadId, turnId, epoch, ReadUsageLimitReadinessAsync, ct);

    public Task<UsageLimitCandidates> DiscoverUsageLimitFailuresAsync(string epoch, string? cursor, CancellationToken ct) =>
        UsageLimitRetry().DiscoverUsageLimitFailuresAsync(epoch, cursor, ct);
    public Task<CapacityRetryCandidates> DiscoverCapacityFailuresAsync(string epoch, string? cursor, CancellationToken ct) =>
        retry?.DiscoverCapacityFailuresAsync(epoch, cursor, ct) ?? Task.FromResult(new CapacityRetryCandidates([], null));
    public Task<CapacityRetryObservation> ObserveCapacityRetryAsync(string threadId, string failedTurnId, string epoch, CancellationToken ct) =>
        retry?.ObserveCapacityRetryAsync(threadId, failedTurnId, epoch, ct) ??
        Task.FromException<CapacityRetryObservation>(new ApiFault(501, "not_supported", "Capacity retry is unavailable for this source."));

    public async Task<Func<Action, Task>> PrepareUsageLimitContinuationAsync(string threadId, string turnId, string epoch, CancellationToken ct,
        string? quotaAuthority = null)
    {
        var dispatch = await UsageLimitRetry().PrepareUsageLimitContinuationAsync(threadId, turnId, epoch, async (scope, loaded, token) =>
        {
            var readiness = await ReadUsageLimitReadinessAsync(scope, loaded, token).ConfigureAwait(false);
            if (readiness.QuotaAuthority != quotaAuthority) throw QuotaAuthorityChanged();
            return readiness;
        }, ct).ConfigureAwait(false);
        return check => dispatch(() =>
        {
            check();
            if (quotaAuthority is not null && CodexLbUsage?.MatchesContinuationAuthority(quotaAuthority) != true)
                throw PreDispatchRetry.From(QuotaAuthorityChanged());
        });
    }

    private static ApiFault QuotaAuthorityChanged() =>
        new(409, "usage_limit_authority_changed", "The Codex LB key changed since this continuation was scheduled.");

    private NativeTurnRetry UsageLimitRetry() => SupportsUsageLimitContinuation
        ? retry! : throw NativeTurnRetry.UsageLimitUnsupported();

    private async Task<UsageLimitContinuationReadiness> ReadUsageLimitReadinessAsync(NativeReadScope scope, string? threadId, CancellationToken ct)
    {
        if (scope.VerifiedLocalCodexLb)
        {
            if (CodexLbUsage is not { } usage || scope.CodexLbBaseUri is not { } route)
                throw NativeTurnRetry.UsageLimitUnsupported();
            var readiness = await usage.ReadContinuationAsync(route, token => context.RequireAsync(scope, token),
                clock.GetUtcNow().ToUnixTimeMilliseconds(), ct).ConfigureAwait(false);
            await context.RequireAsync(scope, ct).ConfigureAwait(false);
            return readiness;
        }
        if (UsesLocalCodexLb || string.IsNullOrEmpty(scope.AccountId)) throw NativeTurnRetry.UsageLimitUnsupported();
        var quota = await ReadOpenAiLimitsAsync(scope, ct, threadId).ConfigureAwait(false);
        await context.RequireAsync(scope, ct).ConfigureAwait(false);
        return UsageProjection.ContinuationReadiness(quota, scope.AccountId, clock.GetUtcNow().ToUnixTimeMilliseconds());
    }
    public Task<ProjectPage> ProjectsAsync(string expectedEpoch, string? cursor, string query, CancellationToken cancellationToken) => catalog?.ProjectsAsync(expectedEpoch, cursor, query, cancellationToken)
        ?? Task.FromException<ProjectPage>(new ApiFault(501, "not_supported", "Projects are not supported by this backend."));
    public void ObserveCatalog(string expectedEpoch) => catalog?.ObserveCatalog(expectedEpoch);
    public Task<ThreadPage> LookupAsync(string expectedEpoch, string[] ids, CancellationToken ct) =>
        catalog?.LookupAsync(expectedEpoch, ids, ct) ?? Task.FromException<ThreadPage>(new ApiFault(501, "not_supported", "Chat lookup is unavailable."));
    public Task<ThreadPage> ObserveHeadAsync(string epoch, CancellationToken ct) =>
        catalog?.ObserveHeadAsync(epoch, ct) ?? ThreadsAsync(epoch, null, new ThreadFilter(), ct);
    public Task<ThreadPage> ThreadsAsync(string expectedEpoch, string? cursor, ThreadFilter filter, CancellationToken cancellationToken) => catalog?.ThreadsAsync(expectedEpoch, cursor, filter, cancellationToken)
        ?? Task.FromException<ThreadPage>(new ApiFault(503, "migration_incomplete", "The chat catalog has not been composed for this migration candidate."));
    public Task<ThreadPage> SearchThreadsAsync(string expectedEpoch, string deviceId, string? cursor, ThreadFilter filter, string query, CancellationToken cancellationToken) =>
        catalog?.SearchThreadsAsync(expectedEpoch, deviceId, cursor, filter, query, cancellationToken)
        ?? Task.FromException<ThreadPage>(new ApiFault(501, "not_supported", "Update the PC backend to search the complete chat catalog."));
    public Task<SubagentPage> SubagentsAsync(string id, string epoch, string? cursor, CancellationToken ct) => subagents?.SubagentsAsync(id, epoch, cursor, ct)
        ?? Task.FromException<SubagentPage>(new ApiFault(501, "not_supported", "Update the PC backend to view subagents."));
    public Task<ActivityDetail> ActivityDetailAsync(string id, string turnId, string itemId, string epoch, CancellationToken ct) => details?.ActivityDetailAsync(id, turnId, itemId, epoch, ct)
        ?? Task.FromException<ActivityDetail>(new ApiFault(501, "not_supported", "Update the PC backend to view activity details."));
    public ValueTask DisposeAsync() { lock (disposalGate) return new(disposal ??= DisposeCoreAsync()); }
    public Task<TimelinePage> EventsAsync(string id, string turnId, string epoch, string? cursor, CancellationToken ct) =>
        EventsAsync(id, turnId, epoch, cursor, null, ct);

    public Task<TimelinePage> EventsAsync(string id, string turnId, string epoch, string? cursor, string? completedRevision, CancellationToken ct) =>
        timeline?.EventsAsync(id, turnId, epoch, cursor, completedRevision, ct)
        ?? Task.FromException<TimelinePage>(new ApiFault(501, "not_supported", "Update the PC backend to view ordered turn events."));
    public Task<HistoryPage> ObserveTailAsync(string id, string epoch, CancellationToken ct) =>
        history?.ObserveTailAsync(id, epoch, ct) ?? HistoryAsync(id, epoch, null, false, ct);
    public Task<HistoryPage> LookupHistoryAsync(string id, string epoch, string? cursor, CancellationToken ct) =>
        history?.LookupHistoryAsync(id, epoch, cursor, ct) ?? HistoryAsync(id, epoch, cursor, true, ct);
    public Task<HistoryPage> HistoryAsync(string id, string epoch, string? cursor, bool summaryOnly, CancellationToken ct) => history?.HistoryAsync(id, epoch, cursor, summaryOnly, ct)
        ?? Task.FromException<HistoryPage>(new ApiFault(503, "migration_incomplete", "The history reader has not been composed for this migration candidate."));
    public async Task<ThreadWorkingDirectoryPage> WorkingDirectoryAsync(string id, string epoch, CancellationToken ct)
    {
        HistoryQuery.Validate(id, null);
        var scope = context.Capture(epoch);
        var metadata = await NativeThreadReads.Metadata(context, scope, id, ct).ConfigureAwait(false);
        var cwd = NativeReadJson.Text(NativeReadJson.Field(metadata, "cwd"));
        await context.RequireAsync(scope, ct).ConfigureAwait(false);
        return new(1, id, cwd is { Length: <= 32767 } && !string.IsNullOrWhiteSpace(cwd) && !cwd.Any(char.IsControl) ? cwd : null);
    }
    public Task<ActivitySnapshot> ActivityAsync(string id, string epoch, CancellationToken ct) => activity?.ActivityAsync(id, epoch, ct) ?? Task.FromException<ActivitySnapshot>(new ApiFault(501, "not_supported", "Activity summaries are not supported by this backend."));
    public Task<QuestionPage> QuestionsAsync(string id, string epoch, CancellationToken ct) => questions?.QuestionsAsync(id, epoch, ct) ?? Task.FromException<QuestionPage>(new ApiFault(501, "not_supported", "Update the PC backend to view questions."));
    public Task ObserveQuestionsAsync(string id, string turnId, CommandContext authority, CancellationToken ct) =>
        questions?.ObserveQuestionsAsync(id, turnId, authority, ct) ?? Task.FromException(new ApiFault(501, "not_supported", "Native question observation is unavailable."));
    public Task<Func<Action, Task>> PrepareTurnRetryAsync(string id, string turnId, string epoch, CancellationToken ct) => retry?.PrepareTurnRetryAsync(id, turnId, epoch, ct) ?? Task.FromException<Func<Action, Task>>(new ApiFault(501, "not_supported", "Retry is unavailable for this session."));
    public Task<Func<Action, Task>> PrepareTurnContinuationAsync(string id, string turnId, string epoch, CancellationToken ct) => retry?.PrepareTurnContinuationAsync(id, turnId, epoch, ct) ?? Task.FromException<Func<Action, Task>>(new ApiFault(501, "not_supported", "Continuing an interrupted turn is unavailable for this session."));
    public Task<Func<Action, Task>> PrepareManualUsageLimitContinuationAsync(string id, string turnId, string epoch, CancellationToken ct) =>
        retry?.PrepareManualUsageLimitContinuationAsync(id, turnId, epoch, ct) ??
        Task.FromException<Func<Action, Task>>(new ApiFault(501, "not_supported", "Continuing a quota-failed turn is unavailable for this session."));
    public Task<EditMessagePreview> PreviewEditMessageAsync(string id, string turnId, string messageId, string epoch, CancellationToken ct) =>
        edit?.PreviewEditMessageAsync(id, turnId, messageId, epoch, ct) ??
        Task.FromException<EditMessagePreview>(new ApiFault(501, "not_supported", "Editing is unavailable for this session."));
    public Task<Func<Action, Task>> PrepareEditMessageAsync(string id, EditMessageRequest request, string epoch, CancellationToken ct) =>
        edit?.PrepareEditMessageAsync(id, request, epoch, ct) ??
        Task.FromException<Func<Action, Task>>(new ApiFault(501, "not_supported", "Editing is unavailable for this session."));
    public Task AnswerAsync(string id, AnswerRequest request, CommandContext authority, CancellationToken ct) => answers?.AnswerAsync(id, request, authority, ct) ?? Task.FromException(new ApiFault(501, "not_supported", "Update the PC backend to answer questions."));
    public Task<ComposerOptions> NewComposerAsync(string epoch, CancellationToken ct) =>
        messages?.NewComposerAsync(epoch, ct) ?? Task.FromException<ComposerOptions>(new ApiFault(501, "not_supported", "Update the PC backend to use the new chat composer."));

    public Task<ComposerOptions> ComposerAsync(string id, string epoch, CancellationToken ct) => messages?.ComposerAsync(id, epoch, ct) ?? Task.FromException<ComposerOptions>(new ApiFault(501, "not_supported", "Update the PC backend to use the composer."));
    public Task<ComposerPrediction> PredictAsync(string id, string turnId, bool manual, CommandContext authority, CancellationToken ct) =>
        composerPredictions?.PredictAsync(id, turnId, manual, authority, ct) ?? Task.FromResult(new ComposerPrediction(turnId, null));
    public Task ChangeSpeedAsync(string id, ComposerSpeedChange request, CommandContext authority, CancellationToken ct) => messages?.ChangeSpeedAsync(id, request, authority, ct) ?? Task.FromException(new ApiFault(501, "not_supported", "Update the PC backend to change speed."));
    public Task ConnectSessionAsync(string id, CommandContext authority, CancellationToken ct) => messages?.ConnectSessionAsync(id, authority, ct) ?? Task.FromException(new ApiFault(501, "not_supported", "Session connection is unavailable."));
    public Task ConnectDesktopHandoffAsync(string id, CommandContext authority, CancellationToken ct) =>
        messages?.ConnectDesktopHandoffAsync(id, authority, ct) ?? Task.FromException(new ApiFault(501, "not_supported", "Desktop session handoff is unavailable."));
    public Task<AttachmentContent> ReadAttachmentAsync(string id, string turnId, string itemId, string attachmentId, string epoch, Func<Task> verify, CancellationToken ct) => media?.ReadAttachmentAsync(id, turnId, itemId, attachmentId, epoch, verify, ct)
        ?? Task.FromException<AttachmentContent>(new ApiFault(501, "not_supported", "Update the PC backend to open message attachments."));
    public Task UseDownloadAsync(string id, string turnId, string itemId, string attachmentId, string epoch, Func<Task> verify, Func<CancellationToken, Task> verifyTransfer,
        Func<AttachmentDownload, CancellationToken, Task> use, CancellationToken ct)
        => media?.UseDownloadAsync(id, turnId, itemId, attachmentId, epoch, verify, verifyTransfer, use, ct)
        ?? Task.FromException(new ApiFault(501, "not_supported", "Update the PC backend to download message attachments."));
    private async Task DisposeCoreAsync()
    {
        var closing = context.DisposeAsync().AsTask();
        CodexLbUsage?.Dispose();
        await Task.WhenAll(closing, composerPredictions?.DisposeAsync().AsTask() ?? Task.CompletedTask, catalog?.DisposeAsync().AsTask() ?? Task.CompletedTask, subagents?.DisposeAsync().AsTask() ?? Task.CompletedTask, details?.DisposeAsync().AsTask() ?? Task.CompletedTask, media?.DisposeAsync().AsTask() ?? Task.CompletedTask, timeline?.DisposeAsync().AsTask() ?? Task.CompletedTask, history?.DisposeAsync().AsTask() ?? Task.CompletedTask, activity?.DisposeAsync().AsTask() ?? Task.CompletedTask, questions?.DisposeAsync().AsTask() ?? Task.CompletedTask, retry?.DisposeAsync().AsTask() ?? Task.CompletedTask, answers?.DisposeAsync().AsTask() ?? Task.CompletedTask, messages?.DisposeAsync().AsTask() ?? Task.CompletedTask, queues?.DisposeAsync().AsTask() ?? Task.CompletedTask, goals?.DisposeAsync().AsTask() ?? Task.CompletedTask, chats?.DisposeAsync().AsTask() ?? Task.CompletedTask, archive?.DisposeAsync().AsTask() ?? Task.CompletedTask, edit?.DisposeAsync().AsTask() ?? Task.CompletedTask).ConfigureAwait(false);
    }
}
