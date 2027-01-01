package dev.codex.mobile

import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.CoroutineDispatcher
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.CompletableDeferred
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.CoroutineStart
import kotlinx.coroutines.Job
import kotlinx.coroutines.async
import kotlinx.coroutines.currentCoroutineContext
import kotlinx.coroutines.delay
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.flow.first
import kotlinx.coroutines.flow.update
import kotlinx.coroutines.launch
import kotlinx.coroutines.joinAll
import java.io.OutputStream
import kotlin.coroutines.ContinuationInterceptor

internal const val LOCAL_STATE_SAVE_ERROR = "Could not save local state."
private const val LOCAL_CLEAR_ERROR = "Could not clear local data. Retry signing out."

internal class ConversationNotificationActions(
    val historyViewed: (PushUiBinding, String, HistoryPage) -> Unit = { _, _, _ -> },
    val questionsObserved: (PushUiBinding, String, QuestionPage) -> Unit = { _, _, _ -> },
    val questionAnswered: (PushUiBinding, String, String, String, String) -> Unit = { _, _, _, _, _ -> },
    val messageAccepted: (PushUiBinding, String, String, List<String>) -> Unit = { _, _, _, _ -> },
)

class MobileController internal constructor(private val scope: CoroutineScope, private val computationDispatcher: CoroutineDispatcher,
    private val captureFactory: () -> PcmCapture, private val now: () -> Long, private val sessionOwner: MobileSessionOwner,
    startRecordingService: suspend (() -> Unit) -> AutoCloseable? = { null },
    dictationProviderStore: DictationProviderStore? = null,
    dictationProviderClient: DictationProviderClient? = null,
    private val newChatFiles: NewChatFiles? = null,
    private val draftAttachmentPreviews: DraftAttachmentPreviews = DraftAttachmentPreviews(),
    private val conversationNotifications: ConversationNotificationActions = ConversationNotificationActions()) {
    constructor(factory: (String) -> MobileApi, store: PrivateStore, scope: CoroutineScope,
        computationDispatcher: CoroutineDispatcher = scope.coroutineContext[ContinuationInterceptor] as? CoroutineDispatcher ?: Dispatchers.Default,
        captureFactory: () -> PcmCapture = { throw IllegalStateException("Audio capture is unavailable.") },
        now: () -> Long = System::currentTimeMillis) :
        this(scope, computationDispatcher, captureFactory, now, MobileSessionOwner(factory, store, now, computationDispatcher))

    private val mutable = MutableStateFlow(ScreenState())
    @Volatile private var downloadSelection = 0L
    val state = mutable.asStateFlow()
    internal val outgoingMessages = OutgoingMessages()
    internal val dictationUiActions: DictationUiActions = ControllerDictationUiActions(this)
    internal val messageMediaUiActions: MessageMediaUiActions = ControllerMessageMediaUiActions(this)
    internal val goalUiActions: GoalUiActions = ControllerGoalUiActions(this)
    internal val queueUiActions: QueueUiActions = ControllerQueueUiActions(this)
    internal val composerUiActions: ComposerUiActions = ControllerComposerUiActions(this)
    internal val questionsUiActions: QuestionsUiActions = ControllerQuestionsUiActions(this)
    internal val sessionStatusUiActions: SessionStatusUiActions = ControllerSessionStatusUiActions(this)
    internal val subagentsUiActions: SubagentsUiActions = ControllerSubagentsUiActions(this)
    internal val chatCreationUiActions: ChatCreationUiActions = ControllerChatCreationUiActions(this)
    internal val chatRenameUiActions: ChatRenameUiActions = ControllerChatRenameUiActions(this)
    internal val branchUiActions: BranchUiActions = ControllerBranchUiActions(this)
    internal val activityUiActions: ActivityUiActions = ControllerActivityUiActions(this)
    internal val historyMessageUiActions: HistoryMessageUiActions = ControllerHistoryMessageUiActions(this)
    internal val historyTimelineUiActions: HistoryTimelineUiActions = ControllerHistoryTimelineUiActions(this)
    internal val historyPagingUiActions: HistoryPagingUiActions = ControllerHistoryPagingUiActions(this)
    private val persistence = sessionOwner.persistence
    private var saved: SavedState
        get() = persistence.value
        set(value) { persistence.value = value }
    internal fun notificationProfiles(): List<PushUiBinding> = saved.pushUiBindings()

    private fun notificationTarget(): Pair<PushUiBinding, String>? {
        val epoch = saved.session?.accountEpoch ?: return null
        val binding = saved.pushUiBinding()?.takeIf { it.available } ?: return null
        return binding to epoch
    }

    /** A merged browsing window can include older cached turns. Use the actual latest verified source page. */
    private fun freshNotificationHistory(reading: ScreenState): HistoryPage? {
        if (!visible || reading.isSubagent || reading.retainedHistory || reading.freshness != "Up to date") return null
        val shown = reading.history?.takeIf { it.threadId == reading.selectedId } ?: return null
        val snapshot = saved.snapshots[shown.threadId]?.takeIf { it.projectionVersion == HISTORY_PROJECTION_VERSION } ?: return null
        return snapshot.page.takeIf { it.revision == shown.revision && it.observedAt == shown.observedAt }
    }

    /** Called only when the latest result has a visible row in the foreground conversation. */
    internal fun historyViewed(owner: HistoryThreadOwner, shown: HistoryPage, renderedTurnId: String) {
        val reading = state.value
        if (reading.historyThreadOwner() != owner || reading.history != shown) return
        if (reading.historyNewerAvailable || reading.timelines[renderedTurnId]?.newerAvailable == true) return
        val page = freshNotificationHistory(reading) ?: return
        if (page.turns.lastOrNull()?.let { it.id == renderedTurnId && it.status == "completed" } != true) return
        notificationTarget()?.let { (binding, epoch) -> conversationNotifications.historyViewed(binding, epoch, page) }
    }

    private val sessions = sessionOwner.sessions
    private var selectionGeneration = 0
    private var accountGeneration = 0
    private var serverSelectionGeneration = 0
    internal val newChatCoordinator = NewChatDraftCoordinator(sessions, persistence, scope, now, newChatFiles,
        ::scheduleSave, ::openCreatedServerChat, outgoingMessages::acceptFirst)
    internal val newChatDrafts get() = newChatCoordinator.state
    private val newChatPreferences = NewChatPreferences(sessions, persistence, now, ::scheduleSave)
    private val dictationRoutes = DictationRouteCoordinator(sessions, scope, mutable, { saved },
        { serverSelectionGeneration }, dictationProviderStore, dictationProviderClient)
    private val serverBrowser = ServerBrowser(sessions, persistence, mutable, { serverSelectionGeneration },
        ::canChangeServer, ::scheduleSave)
    private val desktopApplication = DesktopApplicationCoordinator(sessions, scope, ::clearPrivate)
    internal val desktopApplicationState = desktopApplication.state
    internal val desktopApplicationActions: DesktopApplicationUiActions = desktopApplication
    private val timeline = TimelineCoordinator(sessions, persistence, scope, now,
        context = {
            val reading = state.value
            TimelineContext(reading.selectedId, reading.history, reading.activity, reading.historyPosition, saved.session?.capabilities,
                visible, reading.activityCurrent, reading.selectedActivitySync()?.confirmedAt)
        },
        persistLatest = ::persistReadSnapshot, revoked = ::clearPrivate,
        changed = { next -> mutable.value = mutable.value.copy(timelines = next.timelines, historyGroups = next.historyGroups) },
        computationDispatcher = computationDispatcher)
    private val media = MessageMediaCoordinator(sessions, scope,
        context = { MessageMediaContext(state.value.selectedId, visible, saved.session?.capabilities?.historicalAttachments == true) },
        attachment = { target -> messageAttachment(state.value, target) }, revoked = ::clearPrivate,
        changed = { next -> mutable.value = mutable.value.copy(messageMedia = next.entries, mediaPreview = next.preview, mediaActive = next.active) })
    private val observations = ActivityCoordinator(sessions, persistence, scope, now,
        context = { ActivityReadContext(state.value.selectedId, visible, saved.session?.capabilities) },
        hasDetailSource = { target ->
            val reading = state.value
            val source = reading.history?.turns?.find { it.id == target.turnId }?.activity.orEmpty() + reading.activity?.takeIf { it.threadId == target.threadId && it.turnId == target.turnId }?.items.orEmpty() + turnEvents(reading, target.turnId).mapNotNull { it.activity }
            source.any { it.id == target.itemId && it.kind == "tool" }
        },
        observed = { next ->
            val previousPhase = state.value.selectedChat?.phase
            val summary = state.value.selectedChat?.copy(phase = next.phase)
            saved = saved.copy(selectedChatSummary = summary ?: saved.selectedChatSummary)
            mutable.value = mutable.value.copy(selectedChatSummary = summary ?: state.value.selectedChatSummary)
            if (previousPhase != null && previousPhase != next.phase) loadComposer()
        }, persistLatest = ::persistReadSnapshot, revoked = ::clearPrivate, changed = ::applyActivityObservation)
    private val navigationWindows = RetainedHistoryWindows()
    private val agents = SubagentsCoordinator(sessions, scope, now,
        context = { SubagentsReadContext(state.value.selectedId, visible, saved.session?.capabilities) },
        navigationContext = {
            val reading = state.value
            AgentNavigationContext(reading.selectedId, reading.selectedChat, saved.selectedSubagent, saved.parentChats, reading.history, reading.timelines, reading.historyGroups,
                reading.activity?.takeIf { it.threadId == reading.selectedId }?.participants.orEmpty().map { it.agent },
                (reading.timelines.values + reading.historyGroups.values).flatMap { it.page?.events.orEmpty() }.mapNotNull { it.participant?.agent })
        }, eventChild = { turn, event -> turnEvents(state.value, turn).find { it.id == event }?.participant?.agent }, windows = navigationWindows,
        navigate = { route -> changeSelection(route.chat.id, route.chat, route.subagent, route.parents, route.history) }, revoked = ::clearPrivate,
        changed = { next -> mutable.value = mutable.value.copy(subagents = next.page, subagentsVisible = next.visible, subagentsBusy = next.busy, subagentsCurrent = next.current, subagentsError = next.error) })
    private val commands: CommandCoordinator = CommandCoordinator(sessions, persistence, scope, now,
        context = {
            val reading = state.value
            // A displayed Desktop observation may already be stale when the write reaches the PC.
            val choice = saved.draftModelChoice(reading.selectedId)
            CommandContext(reading.selectedId, visible, reading.isSubagent, saved.session?.capabilities, reading.composer, reading.settingsBusy || reading.continuingInterruptedTurn || reading.messageEdit?.saving == true, reading.queueEdit != null,
                reading.draft, ComposerSelection(choice?.model, choice?.effort, reading.selectedMode, reading.selectedPluginIds, reading.selectedPermission), visibleAttachments(reading.selectedId),
                completedTurns = freshNotificationHistory(reading)?.turns.orEmpty().filter { it.status == "completed" }.map { it.id },
                expectsOrdinaryQueue = reading.expectsOrdinaryQueue())
        }, persistLatest = ::persist, scheduleSave = ::scheduleSave,
        refreshDraft = { id -> if (state.value.selectedId == id) mutable.value = mutable.value.copy(draft = saved.drafts[id].orEmpty(), attachments = visibleAttachments(id)) },
        refresh = { foreground() }, revoked = ::clearPrivate,
        storageFailed = { mutable.value = mutable.value.copy(historyError = LOCAL_STATE_SAVE_ERROR) }, reportError = ::composerError,
        changed = { next ->
            val reading = state.value
            reading.outgoingOwner()?.let { outgoingMessages.observe(it, reading, next) }
            mutable.value = mutable.value.copy(sending = next.running, pendingSend = next.pendingSend, pendingStop = next.pendingStop,
                commandUncertain = next.uncertain, commandCompatibilityIssue = next.compatibilityIssue, pendingCommand = next.pending)
        },
        acceptedMessage = { id, request, action ->
            state.value.outgoingOwner(id)?.let { outgoingMessages.accept(it, request, action) }
        },
        acceptedSend = { id, completed ->
            notificationTarget()?.let { (binding, epoch) -> conversationNotifications.messageAccepted(binding, epoch, id, completed) }
            newChatPreferences.rememberMobileSendDestination(knownChat(id))
        }, sentAttachments = { id, attachments ->
            val owner = saved.previewOwner()
            scope.launch { attachments.forEach { draftAttachmentPreviews.discard(owner, id, it) } }
        })
    private val queueState = QueueCoordinator(sessions, persistence, scope, now,
        context = {
            val reading = state.value
            QueueContext(reading.selectedId, visible, reading.isSubagent, saved.session?.capabilities, commands.isPending(reading.selectedId),
                reading.sending || reading.continuingInterruptedTurn || reading.messageEdit?.saving == true, reading.pendingSend, reading.pendingStop, reading.recordedDictation, reading.composer?.queueOnly == true)
        }, persistLatest = ::persist, scheduleSave = ::scheduleSave,
        snapshotChanged = {
            val reading = state.value
            reading.recordedDictation?.target?.takeIf { it.queueItemId != null }?.let {
                if (reading.queueEditError != null || !recordedTargetExists(it)) cancelRecordedDictation()
            }
        },
        cancelQueuedRecording = { if (state.value.recordedDictation?.target?.queueItemId != null) cancelRecordedDictation() }, revoked = ::clearPrivate,
        storageFailed = { mutable.value = mutable.value.copy(historyError = LOCAL_STATE_SAVE_ERROR) },
        changed = { next -> mutable.value = mutable.value.copy(queue = next.page, queueBusy = next.busy, queueCurrent = next.current, queueError = next.error, queueCompatibilityIssue = next.compatibilityIssue,
            backgroundReadErrors = state.value.backgroundReadErrorsWith(ConversationReadArea.Queue, next.error.takeIf { next.backgroundRetry }),
            queueMutationCompatibilityIssue = next.mutationCompatibilityIssue,
            queueMutating = next.mutating, pendingQueueMutation = next.pending, queueMutationUncertain = next.uncertain, queueMutationError = next.mutationError, queueEdit = next.edit) })
    private val uploads: AttachmentCoordinator = AttachmentCoordinator(sessions, persistence, scope, now,
        context = {
            val reading = state.value
            AttachmentContext(reading.selectedId, reading.isSubagent, reading.queueEdit != null, commands.isPending(reading.selectedId), reading.composer, saved.session?.capabilities,
                saved.previewOwner())
        }, scheduleSave = ::scheduleSave, reportError = ::composerError, revoked = ::clearPrivate,
        changed = { next -> if (state.value.selectedId == next.threadId) {
            mutable.value = mutable.value.copy(attachments = next.attachments)
            if (next.attachments.isEmpty()) followChatSettings()
        } },
        metadataCommitted = ::privateStateSaved, previews = draftAttachmentPreviews)
    private val voice: DictationCoordinator = DictationCoordinator(sessions, scope, captureFactory,
        context = {
            val reading = state.value
            DictationContext(reading.selectedId, visible, saved.session != null, reading.isSubagent, saved.session?.capabilities, commands.isPending(reading.selectedId),
                reading.draft, reading.goalEditor?.text, reading.queueEdit, reading.queueEditError, reading.questions, reading.questionsCurrent, reading.questionDrafts,
                reading.skippedQuestionIds, reading.selectedId?.let(persistence::pendingAnswer) != null)
        }, insert = { target, text -> if (target.queueItemId != null) queueEditText(text) else if (target.questionId == null) draft(text) else questionDraft(target.questionId, text) },
        send = ::send, mainError = ::composerError, revoked = ::clearPrivate,
        changed = { next -> mutable.value = mutable.value.copy(recordedDictation = next.recorded, dictating = next.mainActive, dictationPreview = next.mainPreview,
            questionDictatingId = next.questionId, questionDictationPreview = next.questionPreview, questionDictationError = next.questionError) },
        startRecordingService = startRecordingService, resolveTranscription = dictationRoutes::resolveDictation,
        prepareCapture = dictationRoutes::prepareDictationCapture)
    private val newChatVoice: DictationCoordinator = DictationCoordinator(sessions, scope, captureFactory,
        context = {
            val view = newChatDrafts.value
            val draft = view.active
            DictationContext(draft?.id, visible, draft != null, false, null,
                view.busy || draft?.creation != null || draft?.message != null, view.editorText, null, null, null,
                null, false, emptyMap(), emptySet(), false)
        },
        insert = { target, value -> if (newChatDrafts.value.activeId == target.threadId) newChatCoordinator.updateText(value) },
        send = newChatCoordinator::submit, mainError = newChatCoordinator::showError,
        revoked = { newChatCoordinator.showError(it); cancelNewChatDictation() },
        changed = { newChatCoordinator.recorded(it.recorded) }, startRecordingService = startRecordingService,
        resolveTranscription = {
            val target = checkNotNull(newChatDrafts.value.active).destination
            val source = sessions.captureServer(target.origin)
            DictationTranscriber { id, wav ->
                if (saved.newChatProfile(target.origin)?.let(target::matches) != true) throw ApiFailure(401, "The selected pairing changed.")
                val provider = dictationRoutes.providerDictation()
                try { source.authorized { transcribe(it, id, wav) } }
                catch (error: ApiFailure) {
                    if (provider == null || error.status !in setOf(404, 501) && error.code != "codex_account_missing") throw error
                    provider.transcribe(id, wav)
                }
            }
        })
    private val rootHistory = HistoryCoordinator(sessions, persistence, timeline, scope,
        context = {
            val reading = state.value
            val active = reading.activity?.takeIf { reading.activityCurrent && it.threadId == reading.selectedId && it.phase in setOf("running", "waiting") }?.turnId
            HistoryReadContext(reading.selectedId, reading.history, reading.isSubagent, active, reading.historyPosition)
        },
        persistLatest = ::persistReadSnapshot, updates = object : HistoryReadUpdates {
            override fun loading(older: Boolean) {
                mutable.value = if (older) mutable.value.copy(olderBusy = true, olderError = null) else mutable.value.copy(historyBusy = true)
            }
            override fun loaded(page: HistoryPage, older: Boolean) {
                mutable.value = if (older) mutable.value.copy(history = page, olderBusy = false)
                else mutable.value.copy(history = page, retainedHistory = false, historyNewerAvailable = false, historyBusy = false, historyError = null,
                    backgroundReadErrors = state.value.backgroundReadErrorsWith(ConversationReadArea.History, null),
                    olderError = state.value.olderError.takeIf { page.nextCursor != null }, freshness = "Up to date")
                if (!older) {
                    followChatSettings()
                    commands.reconcileMessageReceipt(page.threadId)
                }
            }
            override fun newerMetadataAvailable() {
                val current = state.value
                mutable.value = current.copy(historyBusy = false, historyNewerAvailable = true, historyError = null,
                    backgroundReadErrors = current.backgroundReadErrorsWith(ConversationReadArea.History, null))
            }
            override fun promptLocated(page: HistoryPage, target: LatestPromptTarget, newerAvailable: Boolean) {
                val reading = state.value
                val position = persistence.rememberReadingPosition(page.threadId, 0, 0, false, target.key, null)
                    ?: reading.historyPosition
                mutable.value = reading.copy(history = page, retainedHistory = false, historyNewerAvailable = newerAvailable, historyBusy = false, olderBusy = false,
                    historyError = null, olderError = null, historyPosition = position, freshness = "Up to date",
                    backgroundReadErrors = reading.backgroundReadErrorsWith(ConversationReadArea.History, null))
                followChatSettings()
                scheduleSave()
            }
            override suspend fun failed(error: Exception, older: Boolean) {
                if (!older) failure(error, true, background = true)
                else if (error is ApiFailure && error.status == 401) clearPrivate(error.message)
                else mutable.value = mutable.value.copy(olderBusy = false, olderError = error.message ?: "Earlier messages could not be loaded.")
            }
            override suspend fun missing(threadId: String) {
                cancelRecordedDictation()
                observations.stop(); observations.restore(null)
                saved = saved.copy(selectedId = null, selectedChatSummary = null)
                mutable.value = mutable.value.copy(selectedId = null, selectedChatSummary = null, messageEdit = null, history = null, retainedHistory = false, historyNewerAvailable = false, historyBusy = false, activity = null, activityBusy = false, activityCurrent = false, listError = "This chat is no longer available.")
                showComposerDraft(null)
            }
            override fun stopped() { mutable.value = mutable.value.copy(historyBusy = false, olderBusy = false) }
        }, computationDispatcher = computationDispatcher)
    private val predictions by lazy {
        ComposerPredictionCoordinator(
            sessions = sessions,
            scope = scope,
            state = state,
            now = now,
            isVisible = { visible },
            canChangeServer = ::canChangeServer,
            selectionGeneration = { selectionGeneration },
            accountGeneration = { accountGeneration },
            isCommandPending = commands::isPending,
            updateState = { change -> mutable.update(change) },
            onUnauthorized = { account, message -> if (account == accountGeneration) clearPrivate(message) },
            onAcceptDraft = ::draft,
            onSubmitPrediction = commands::submitPrediction,
        )
    }
    private val openedCompletionPushes = linkedSetOf<Triple<UiConnection, String?, String>>()
    private var changingServer = false
    private var readRecoveryJob: Job? = null
    private val branches = BranchCoordinator(sessions, persistence, mutable, scope, now, { accountGeneration },
        ::persist, ::scheduleSave, ::openBranch, ::loadComposer)
    private val turnRetries = TurnRetryCoordinator(sessions, mutable, scope, { selectionGeneration }, { accountGeneration },
        { visible }, ::canChangeServer) { observations.refresh() }
    private val usageLimitContinuation = UsageLimitContinuationCoordinator(sessions, mutable, scope,
        { accountGeneration to selectionGeneration }, { visible && !changingServer && canChangeServer() }) { observations.refresh() }
    private val messageEdits by lazy {
        MessageEditCoordinator(
            sessions = sessions,
            scope = scope,
            state = state,
            isVisible = { visible },
            canChangeServer = ::canChangeServer,
            selectionGeneration = { selectionGeneration },
            accountGeneration = { accountGeneration },
            readSavedEdits = { saved.messageEdits },
            writeSavedEdits = { edits -> saved = saved.copy(messageEdits = edits) },
            updateState = { change -> mutable.update(change) },
            persist = ::persist,
            scheduleSave = ::scheduleSave,
            onUnauthorized = { message -> clearPrivate(message) },
            invalidateEditedHistory = ::invalidateEditedHistory,
            turnEvents = ::turnEvents,
        )
    }
    private val chatCatalog = ChatCatalogCoordinator(sessions, persistence, mutable, scope, now,
        currentSelection = { selectionGeneration }, currentAccount = { accountGeneration }, isVisible = { visible },
        quickServerActivity = serverBrowser.activity, browseConnection = serverBrowser::browseConnection,
        loadComposer = ::loadComposer, scheduleSave = ::scheduleSave, persistReadSnapshot = ::persistReadSnapshot,
        reportFailure = { error, background -> failure(error, history = false, background = background) })
    private var saveJob: Job? = null
    private val composerSettings = ComposerSettingsCoordinator(sessions, persistence, mutable, scope, now,
        selected = { selectionGeneration }, account = { accountGeneration }, isVisible = { visible },
        isCommandPending = commands::isPending, visibleAttachments = ::visibleAttachments,
        invalidateOwnerReads = ::invalidateOwnerReads, refreshQueueOwner = queueState::refreshOwnership,
        persist = ::persist, scheduleSave = ::scheduleSave, clearPrivate = ::clearPrivate)
    private val status = SessionStatusCoordinator(scope, sessions, mutable, { visible }, { accountGeneration to selectionGeneration })
    private val liveReads = LiveReadCoordinator(sessions, { saved.session?.capabilities?.liveEvents == true },
        { state.value }, { selectionGeneration }, { visible }, ::refreshLiveObservers)
    private fun refreshLiveObservers() {
        observations.onLiveUpdate()
        questions.onLiveUpdate()
    }
    private val readScheduler: ReadObservationScheduler = ReadObservationScheduler(scope,
        availability = { ObservationAvailability(state.value.ready, !changingServer && saved.session != null) },
        reads = object : ApplicationReads {
            override fun prepare() {
                rootHistory.cancelLatest(); media.activate(); stopTimelines()
                observations.stop(); questions.stopObservation(); queueState.stopObservation()
                mutable.value = mutable.value.copy(activityCurrent = false, activityBusy = false, queueCurrent = false, queueBusy = false)
            }
            override suspend fun validateIdentity() { sessions.observeIdentity(authorized { this.identity(it) }) }
            override fun begin() {
                loadComposer(); refreshProjects(); startActivityPolling(); questions.startPolling(); startQueuePolling(); startTimelinePolling()
            }
            override suspend fun refreshSecondaryReads() = composerSettings.refreshSecondaryReads()
            override fun projectChats(reset: Boolean) { projectState.loadProjectChats(reset) }
            override suspend fun catalog(reset: Boolean) { chatCatalog.refreshList(reset) }
            override suspend fun history(reset: Boolean) { refreshHistory(reset) }
            override suspend fun observeLiveEvents(onConnected: () -> Unit, onChanged: () -> Unit) =
                liveReads.observe(onConnected, onChanged)
            override suspend fun waitForNextCycle() = liveReads.waitForNextCycle()
            override suspend fun failed(error: Exception) { failure(error, state.value.selectedId != null, background = true) }
        })
    private val visible: Boolean get() = readScheduler.visible
    private val goals = GoalCoordinator(sessions, persistence, scope,
        context = { GoalContext(state.value.selectedId, selectionGeneration, visible, state.value.isSubagent,
            state.value.queueEdit != null, commands.isPending(state.value.selectedId)) },
        canSubmit = { state.value.goalComposerCanSubmit },
        persistLatest = ::persist, scheduleSave = ::scheduleSave,
        resetDictation = {
            cancelRecordedDictation()
            voice.resetMainLegacy()
            mutable.value = mutable.value.copy(dictating = false, dictationPreview = "")
        },
        activityChanged = ::refreshActivity,
        changed = { next -> mutable.value = mutable.value.copy(goalPage = next.goalPage, goalBusy = next.goalBusy,
            goalError = next.goalError, goalErrorCode = next.goalErrorCode, goalPending = next.goalPending, goalVisible = next.goalVisible,
            goalEditor = next.goalEditor, goalReplacementVisible = next.goalReplacementVisible) })
    private val questions: QuestionCoordinator = QuestionCoordinator(sessions, persistence, scope, now,
        context = {
            val reading = state.value
            QuestionContext(reading.selectedId, selectionGeneration, visible, reading.isSubagent,
                saved.session?.capabilities?.questions == true, reading.questionDictatingId, reading.recordedDictation?.target?.questionId)
        },
        persistLatest = ::persist, scheduleSave = ::scheduleSave, revoked = ::clearPrivate,
        storageFailed = { mutable.value = mutable.value.copy(historyError = LOCAL_STATE_SAVE_ERROR) },
        refreshHistory = { refreshHistory(reset = false) },
        questionsChanged = {
            state.value.recordedDictation?.target?.takeIf { it.questionId != null }?.let { if (!recordedTargetExists(it)) cancelRecordedDictation() }
            voice.validateQuestion()
        },
        cancelQuestionDictation = ::cancelQuestionDictation, cancelRecordedDictation = ::cancelRecordedDictation,
        changed = { next -> mutable.value = mutable.value.copy(questions = next.questions, questionsBusy = next.questionsBusy,
            questionsCurrent = next.questionsCurrent, questionsError = next.questionsError, questionDrafts = next.questionDrafts,
            backgroundReadErrors = state.value.backgroundReadErrorsWith(ConversationReadArea.Questions, next.questionsError.takeIf { next.backgroundRetry }),
            answering = next.answering, pendingAnswer = next.pendingAnswer, pendingAnswerQuestionId = next.pendingAnswerQuestionId,
            answerUncertain = next.answerUncertain, answerError = next.answerError, skippedQuestionIds = next.skippedQuestionIds,
            requestedQuestionId = next.requestedQuestionId, questionAnswerReceipts = next.questionAnswerReceipts) },
        questionsObserved = { page ->
            notificationTarget()?.let { (binding, epoch) -> conversationNotifications.questionsObserved(binding, epoch, page) }
        },
        answerAccepted = { id, question, turn ->
            notificationTarget()?.let { (binding, epoch) -> conversationNotifications.questionAnswered(binding, epoch, id, question, turn) }
        })
    private val projectState: ProjectCoordinator = ProjectCoordinator(sessions, persistence, scope, now,
        context = {
            val session = saved.session
            ProjectContext(selectionGeneration, visible, session != null,
                session?.capabilities?.projects == true)
        },
        persistLatest = ::persist, scheduleSave = ::scheduleSave, revoked = ::clearPrivate,
        rememberChat = chatCatalog::rememberSelectedChat, catalogChanged = { mutable.value = mutable.value.copy(catalog = it) },
        openChat = { select(it) }, createdChat = { mutable.value = mutable.value.copy(createdChatId = it) },
        changed = { next -> mutable.value = mutable.value.copy(projects = next.projects, projectsBusy = next.projectsBusy,
            projectsError = next.projectsError, projectQuery = next.projectQuery, selectedProjectId = next.selectedProjectId,
            projectChats = next.projectChats, projectChatsBusy = next.projectChatsBusy, projectChatsError = next.projectChatsError,
            projectChatsCurrent = next.projectChatsCurrent, chatCreation = next.chatCreation) })
    private val chatNames = ChatRenameCoordinator(sessions, persistence, scope, ::persist,
        renamed = { id, name ->
            projectState.chatRenamed(id, name)
            mutable.value = mutable.value.copy(selectedChatSummary = mutable.value.selectedChatSummary?.renamed(id, name),
                catalog = mutable.value.catalog?.renamed(id, name), projectChats = mutable.value.projectChats?.renamed(id, name),
                parentChat = mutable.value.parentChat?.renamed(id, name))
        }, changed = { mutable.value = mutable.value.copy(chatRename = it) })
    init {
        val view = java.lang.ref.WeakReference(mutable)
        sessions.changed = { session -> view.get()?.let { flow -> flow.value = flow.value.copy(session = session) } }
        scope.launch { sessionOwner.logoutCleanup.collect { showLogoutCleanup() } }
        restorePrivateState()
    }

    fun retryPrivateStateRestore() {
        if (state.value.privateStateRestoreFailure != PrivateStateRestoreFailure.Temporary) return
        mutable.value = ScreenState()
        restorePrivateState()
    }

    private fun restorePrivateState() { scope.launch {
        dictationRoutes.restoreDictationProvider()
        try {
            sessionOwner.restore()
            restoreServerScreen()
        } catch (error: CancellationException) { throw error }
        catch (error: Exception) {
            val failure = (error as? PrivateStateReadException)?.failure ?: PrivateStateRestoreFailure.Temporary
            mutable.value = ScreenState(ready = true, privateStateRestoreFailure = failure)
        }
        if (visible) foreground()
    } }

    private fun restoreServerScreen(pairError: String? = null, switchError: String? = null) {
        newChatCoordinator.restore()
        val selected = saved.selectedId
        if (selected != null && saved.messageEdits[selected]?.recovery != null) forgetEditedHistory(selected)
        val history = saved.snapshots[selected]?.page
        mutable.value = ScreenState(ready = true, session = saved.session, serverUrl = saved.serverUrl, catalog = saved.catalog,
            savedServers = saved.serverOrigins(), serverNames = saved.serverNames(), serverAddresses = saved.serverAddresses(),
            serverSelectionGeneration = serverSelectionGeneration,
            pinnedProjects = saved.pinnedProjects,
            dictationProvider = dictationRoutes.provider,
            pairError = pairError, serverSwitchError = switchError,
            branch = saved.pendingBranch?.let { BranchState(it, uncertain = true) },
            selectedId = selected, history = history, retainedHistory = history != null,
            draft = saved.drafts[selected].orEmpty(), keepAwake = saved.keepAwake, theme = saved.theme,
            activity = saved.activities[selected]?.page, selectedChatSummary = saved.selectedChatSummary, timelines = restoredTimelines(selected),
            parentChat = saved.parentChats.lastOrNull()?.chat, isSubagent = saved.selectedSubagent != null,
            historyPosition = restoredPosition(selected, history))
        showLogoutCleanup()
        projectState.restore()
        timeline.restore(state.value.timelines, state.value.historyGroups)
        observations.restore(state.value.activity)
        showComposerDraft(selected)
        restoreMessageEdit(selected)
    }
    private suspend fun persist() {
        val epoch = accountGeneration
        persistence.persist()
        if (epoch == accountGeneration) privateStateSaved()
    }
    private fun privateStateSaved() {
        var current = state.value
        if (current.historyError == LOCAL_STATE_SAVE_ERROR || current.listError == LOCAL_STATE_SAVE_ERROR)
            current = current.copy(historyError = current.historyError.takeUnless { it == LOCAL_STATE_SAVE_ERROR }, listError = current.listError.takeUnless { it == LOCAL_STATE_SAVE_ERROR })
        mutable.value = current
    }
    private fun showLogoutCleanup() {
        val cleanup = sessionOwner.logoutCleanup.value
        val pending = cleanup.localPending && !cleanup.localBusy
        mutable.update { current -> current.copy(
            privateClearBusy = cleanup.busy, privateClearPending = pending,
            remoteLogoutPending = cleanup.remotePending && !cleanup.busy,
            pairError = if (pending) LOCAL_CLEAR_ERROR else current.pairError.takeUnless { it == LOCAL_CLEAR_ERROR }
        ) }
    }
    /** A failed reading-cache save is local recovery, not a failed source read.
     * Command receipts, credentials and attachment metadata still use strict commits. */
    private suspend fun persistReadSnapshot() {
        val epoch = accountGeneration
        try { persist() }
        catch (error: CancellationException) { throw error }
        catch (_: Exception) {
            if (epoch == accountGeneration) mutable.value = mutable.value.copy(historyError = LOCAL_STATE_SAVE_ERROR,
                listError = if (state.value.selectedId == null) LOCAL_STATE_SAVE_ERROR else state.value.listError)
        }
    }
    private fun scheduleSave() {
        if (!state.value.privateStateRestored) return
        saveJob?.cancel()
        val epoch = accountGeneration
        saveJob = scope.launch {
            delay(120)
            try { persist() }
            catch (error: CancellationException) { throw error }
            catch (_: Exception) { if (epoch == accountGeneration) mutable.value = mutable.value.copy(historyError = LOCAL_STATE_SAVE_ERROR) }
        }
    }
    fun pair(server: String, secret: String) {
        if (!canChangeServer()) return
        val origin = try { validateServerUrl(server, BuildConfig.ALLOW_LOOPBACK_HTTP) } catch (_: IllegalArgumentException) {
            mutable.update { it.copy(pairError = INVALID_COMPUTER_ADDRESS, pairServerAlreadyActive = false, serverSwitchError = null) }
            return
        }
        val existing = computerAtAddress(origin)
        if (existing != null) {
            if (existing == saved.serverUrl) mutable.update { it.copy(pairError = null, pairServerAlreadyActive = true, serverSwitchError = null) }
            else switchServer(existing)
            return
        }
        sessions.pair(origin, secret, scope,
            pairing = { active, error ->
                if (!active && changingServer) {
                    changingServer = false
                    restoreServerScreen(pairError = error)
                    if (visible) foreground()
                } else mutable.update { it.copy(pairing = active, pairError = error, pairServerAlreadyActive = false, serverSwitchError = null) }
            },
            beforeCommit = ::retireServerRuntime,
            paired = {
                // A new pairing supersedes an unfinished revocation at its own origin.
                sessionOwner.pendingRemoteLogouts -= origin
                serverChanged()
            })
    }

    fun cancelPair() {
        if (state.value.pairing || state.value.serverSwitchBusy) return
        sessions.cancelPair()
        mutable.update { it.copy(pairError = null, pairServerAlreadyActive = false, serverSwitchError = null) }
    }

    private fun computerAtAddress(address: String, except: String? = null): String? =
        saved.serverAddresses().entries.firstOrNull { (profile, savedAddress) ->
            profile != except && listOf(profile, savedAddress).any {
                runCatching { validateServerUrl(it, BuildConfig.ALLOW_LOOPBACK_HTTP) }.getOrNull() == address
            }
        }?.key

    internal fun changeServerAddress(origin: String, rawAddress: String, secret: String) {
        if (!canChangeServer()) return
        val addresses = saved.serverAddresses()
        val current = addresses[origin] ?: return
        val address = runCatching { validateServerUrl(rawAddress, BuildConfig.ALLOW_LOOPBACK_HTTP) }.getOrNull()
        val error = when {
            address == null -> INVALID_COMPUTER_ADDRESS
            address == current -> FAILURE_ADDRESS_UNCHANGED
            computerAtAddress(address, except = origin) != null -> FAILURE_ADDRESS_IN_USE
            else -> null
        }
        if (error != null) {
            mutable.update { it.copy(pairError = error) }
            return
        }
        mutable.update { it.copy(pairing = true, pairError = null, pairServerAlreadyActive = false, serverSwitchError = null) }
        scope.launch {
            try {
                sessions.changeAddress(origin, requireNotNull(address), secret, ::retireServerRuntime) { active ->
                    if (active) serverChanged()
                    else {
                        mutable.update { it.copy(pairing = false, serverAddresses = saved.serverAddresses(),
                            dictationServerStatuses = it.dictationServerStatuses - origin) }
                        sessionOwner.activeConnectionChanged(saved)
                    }
                }
            } catch (failure: CancellationException) {
                throw failure
            } catch (failure: Exception) {
                val message = pairingFailureMessage(failure)
                if (changingServer) {
                    changingServer = false
                    restoreServerScreen(pairError = message)
                    if (visible) foreground()
                } else mutable.update { it.copy(pairing = false, pairError = message) }
            } finally {
                mutable.update { if (it.pairing) it.copy(pairing = false) else it }
            }
        }
    }

    fun switchServer(origin: String) = switchServer(origin, null)

    internal fun openPushTarget(serverId: String?, deviceId: String?, threadId: String?, profileId: String?,
        completion: PushPredictionTap? = null): Boolean {
        if (!canChangeServer()) return false
        when (val target = state.value.pushNavigation(serverId, deviceId, threadId, profileId, saved.pushUiBindings())) {
            PushNavigation.Defer -> return false
            PushNavigation.Ignore -> Unit
            is PushNavigation.Open -> {
                newChatCoordinator.boundDraft(saved.serverUrl, target.threadId)?.let { return reopenNewChatDraft(it, recoverReceipt = true) }
                if (!dismissVisibleNewChat()) return false
                val alreadySelected = state.value.selectedId == target.threadId
                select(target.threadId)
                if (alreadySelected && visible && completion != null) foreground(preserveHistory = true)
                queuePushPrediction(completion)
                chatOpened()
            }
            is PushNavigation.Switch -> {
                newChatCoordinator.boundDraft(target.origin, target.threadId)?.let { return reopenNewChatDraft(it, recoverReceipt = true) }
                if (!dismissVisibleNewChat()) return false
                switchServer(target.origin, target.threadId, completion = completion)
            }
        }
        return true
    }

    private fun openCreatedServerChat(origin: String, chat: Chat) {
        val alreadyOpen = origin == saved.serverUrl && state.value.selectedId == chat.id
        openServerChat(origin, chat)
        if (alreadyOpen && visible && canChangeServer()) loadComposer()
    }

    internal fun openServerChat(origin: String, chat: Chat) {
        if (!canChangeServer()) return
        newChatCoordinator.boundDraft(origin, chat.id)?.let { reopenNewChatDraft(it); return }
        if (!dismissVisibleNewChat()) return
        if (origin != saved.serverUrl) {
            switchServer(origin, chat.id, chat)
        } else {
            if (state.value.selectedId != chat.id) {
                navigationWindows.clear()
                changeSelection(chat.id, chat, null, emptyList())
            } else {
                chatCatalog.cancelLookup()
                chatCatalog.updateSelectedMetadata(chat)
            }
            chatOpened()
        }
    }

    private fun queuePushPrediction(tap: PushPredictionTap?) {
        val current = state.value
        if (tap != null && current.pendingPushPrediction?.eventId == tap.eventId) return
        val time = now()
        val session = current.session
        val pending = tap?.takeIf {
            session != null && session.capabilities.composerPredictions && current.draft.isEmpty() &&
                (it.accountEpoch == null || it.accountEpoch == session.accountEpoch) &&
                (it.expiresAt == null || it.expiresAt > time) &&
                openedCompletionPushes.add(Triple(current.uiConnection(), session.deviceId, it.eventId))
        }?.let {
            if (openedCompletionPushes.size > 64) openedCompletionPushes.remove(openedCompletionPushes.first())
            PendingPushPrediction(it.eventId, minOf(it.expiresAt ?: Long.MAX_VALUE, time + 60_000))
        }
        mutable.update { it.copy(pendingPushPrediction = pending) }
    }

    private val chatNavigation = MutableStateFlow(0)
    internal val chatOpenRevision = chatNavigation.asStateFlow()
    private fun chatOpened() { chatNavigation.update { it + 1 } }

    internal suspend fun openHistoryThread(owner: HistoryThreadOwner, targetId: String): Boolean {
        if (!isDesktopThreadId(targetId) || owner.threadId == null || owner.deviceId == null) return false
        val account = accountGeneration
        val selection = selectionGeneration
        fun stillSelected(): Boolean {
            val current = state.value
            return visible && canChangeServer() && current.recordedDictation == null && current.historyThreadOwner() == owner &&
                account == accountGeneration && selection == selectionGeneration
        }
        if (!stillSelected()) return false
        if (targetId == owner.threadId) return true

        // A catalog row may be stale, and a created chat may be absent from the current catalog window.
        val verifiedHistory = try {
            authorized { history(it, targetId).body }?.takeIf { it.threadId == targetId } ?: return false
        } catch (error: CancellationException) {
            throw error
        } catch (_: Exception) {
            return false
        }
        if (!stillSelected()) return false
        navigationWindows.clear()
        changeSelection(targetId, knownChat(targetId), null, emptyList(), restoredHistory = verifiedHistory)
        return true
    }

    private fun switchServer(origin: String, threadId: String?, chat: Chat? = null, completion: PushPredictionTap? = null) {
        if (!canChangeServer() || origin == saved.serverUrl || persistence.savedConnection(origin) == null) return
        mutable.update { it.copy(serverSwitchBusy = true, serverSwitchError = null, pairError = null, pairServerAlreadyActive = false) }
        scope.launch {
            try {
                sessions.switchServer(origin, ::retireServerRuntime) { serverChanged(threadId, chat, completion) }
            } catch (error: CancellationException) { throw error }
            catch (_: Exception) {
                if (changingServer) {
                    changingServer = false
                    restoreServerScreen(switchError = "Could not select the saved server.")
                    if (visible) foreground()
                } else mutable.update { it.copy(serverSwitchBusy = false, serverSwitchError = "Could not select the saved server.") }
            }
        }
    }

    internal suspend fun renameServer(origin: String, name: String): Boolean {
        if (!canChangeServer()) return false
        return try {
            persistence.renameServer(origin, name)
            mutable.update { it.copy(serverNames = saved.serverNames()) }
            true
        } catch (error: CancellationException) {
            throw error
        } catch (_: Exception) {
            false
        }
    }

    internal suspend fun observeQuickServerActivity(connections: List<FeedConnection>,
        updated: (FeedConnection, FeedRead) -> Unit) = serverBrowser.observeQuickServerActivity(connections, updated)

    internal fun confirmNewChatCatalogRows(rows: Set<Pair<String, String>>) {
        rows.groupBy({ it.first }, { it.second }).forEach { (origin, ids) ->
            browseConnection(origin)?.let { newChatCoordinator.catalogObserved(it, ids.toSet()) }
        }
    }

    internal suspend fun observeComputerReachability(origins: List<String>, updated: (String, ComputerReachability) -> Unit) =
        serverBrowser.observeComputerReachability(origins, updated)

    internal fun refreshDictationServers() = dictationRoutes.refreshDictationServers()
    internal suspend fun saveDictationProvider(endpoint: String, model: String, newApiKey: String?) =
        dictationRoutes.saveDictationProvider(endpoint, model, newApiKey)
    internal suspend fun clearDictationProvider() = dictationRoutes.clearDictationProvider()

    internal suspend fun quickServerChats(origin: String, project: String?, cursor: String?) =
        serverBrowser.quickServerChats(origin, project, cursor)
    internal suspend fun quickServerSearch(origin: String, project: String?, query: String, cursor: String?) =
        serverBrowser.quickServerSearch(origin, project, query, cursor)
    internal suspend fun quickServerLookup(connection: FeedConnection, ids: List<String>) =
        serverBrowser.quickServerLookup(connection, ids)
    internal suspend fun scheduledTasks(origin: String) = serverBrowser.scheduledTasks(origin)
    internal suspend fun scheduledTask(origin: String, id: String, cursor: String? = null) =
        serverBrowser.scheduledTask(origin, id, cursor)
    internal suspend fun changeScheduledTask(origin: String, request: ScheduledTaskRequest) =
        serverBrowser.changeScheduledTask(origin, request)
    internal suspend fun usageLimitAutoSettings(connection: FeedConnection, enabled: Boolean? = null) =
        serverBrowser.usageLimitAutoSettings(connection, enabled)
    internal suspend fun quickServerProjects(origin: String, cursor: String?, query: String? = null) =
        serverBrowser.quickServerProjects(origin, cursor, query)
    internal fun browseConnection(origin: String) = serverBrowser.browseConnection(origin)
    internal fun browsePins(connection: FeedConnection) = serverBrowser.browsePins(connection)
    internal fun setBrowsePin(connection: FeedConnection, project: Project, pinned: Boolean) =
        serverBrowser.setBrowsePin(connection, project, pinned)
    internal fun refreshPinNames(connection: FeedConnection, projects: List<Project>) =
        serverBrowser.refreshPinNames(connection, projects)

    private fun canChangeServer(): Boolean {
        val cleanup = sessionOwner.logoutCleanup.value
        return state.value.privateStateRestored && !state.value.pairing && !state.value.serverSwitchBusy &&
            !cleanup.localPending && !cleanup.busy && sessionOwner.logoutJob?.isActive != true
    }

    private fun retireServerRuntime() {
        changingServer = true
        clearFeatureRuntime()
    }

    private fun serverChanged(threadId: String? = null, chat: Chat? = null, completion: PushPredictionTap? = null) {
        changingServer = false
        serverSelectionGeneration++
        restoreServerScreen()
        sessionOwner.activeConnectionChanged(saved)
        if (threadId != null && state.value.selectedId != threadId) {
            changeSelection(threadId, chat ?: knownChat(threadId), null, emptyList(), validateIdentity = true)
        } else {
            if (chat != null && chat.id == threadId) chatCatalog.updateSelectedMetadata(chat)
            if (visible) foreground()
        }
        if (threadId != null) {
            queuePushPrediction(completion)
            chatOpened()
        }
    }
    private suspend fun <T> authorized(block: suspend MobileApi.(String) -> T): T = sessions.authorized(block)
    private suspend fun failure(error: Exception, history: Boolean, background: Boolean = false) {
        if (error is CancellationException) throw error
        if (error is ApiFailure && error.status == 401) { clearPrivate(error.message); return }
        val current = state.value
        val message = error.message ?: if (history) "History could not be refreshed." else "Chats could not be refreshed."
        val area = if (history) ConversationReadArea.History else ConversationReadArea.Catalog
        val backgroundErrors = current.backgroundReadErrorsWith(area, message.takeIf { background && error.isTransientReadFailure() })
        mutable.value = if (history) current.copy(historyBusy = false, olderBusy = false, historyError = message,
            backgroundReadErrors = backgroundErrors,
            freshness = if (current.isSubagent && error is ApiFailure && error.status == 404) "Unavailable · saved view" else "Offline · saved view")
        else current.copy(listBusy = false, catalogCurrent = false, listError = message, backgroundReadErrors = backgroundErrors)
    }
    private fun clearFeatureRuntime(currentJob: Job? = null) {
        predictions.clear()
        mutable.update { it.copy(pendingPushPrediction = null) }
        desktopApplication.clear(currentJob)
        dictationRoutes.clear()
        readScheduler.stop(currentJob)
        if (readRecoveryJob != currentJob) readRecoveryJob?.cancel()
        downloadSelection++
        clearMessageMedia(currentJob)
        voice.clear(currentJob)
        rootHistory.stop(currentJob); timeline.clear(currentJob); observations.clear(currentJob); agents.clear(currentJob); commands.clear(currentJob); queueState.clear(currentJob); accountGeneration++; selectionGeneration++; status.clear(currentJob); navigationWindows.clear()
        usageLimitContinuation.clear(currentJob)
        branches.clear(currentJob)
        chatCatalog.stop(currentJob)
        if (saveJob != currentJob) saveJob?.cancel()
        composerSettings.clear(currentJob)
        messageEdits.clear(currentJob)
        projectState.clear(currentJob)
        chatNames.clear(currentJob)
        questions.clear(currentJob)
        goals.clear(currentJob)
        uploads.clear(currentJob)
        voice.resetLegacy()
    }
    private suspend fun clearPrivate(message: String? = null) {
        val removed = saved
        outgoingMessages.clearOrigin(removed.serverUrl)
        val abandoned = removed.newChatDrafts.values.filter { it.destination.origin == removed.serverUrl }
        if (newChatDrafts.value.active?.destination?.origin == removed.serverUrl) cancelNewChatDictation()
        sessions.invalidate()
        clearFeatureRuntime(kotlinx.coroutines.currentCoroutineContext()[Job])
        serverSelectionGeneration++
        saved = SavedState(keepAwake = removed.keepAwake, theme = removed.theme, inactiveServers = removed.inactiveServers,
            newChatDrafts = removed.newChatDrafts - abandoned.map { it.id },
            newChatShortcuts = removed.newChatShortcuts.filterValues { it.destination.origin != removed.serverUrl },
            lastMobileDestinations = removed.lastMobileDestinations - removed.serverUrl)
        newChatCoordinator.pairingRemoved(removed.serverUrl)
        if (removed.session != null) sessionOwner.pairingRemoved(removed)
        val epoch = accountGeneration
        sessionOwner.logoutCleanup.update { it.copy(localPending = true, localBusy = true) }
        mutable.value = ScreenState(ready = true, keepAwake = saved.keepAwake, theme = saved.theme, pairError = message,
            dictationProvider = dictationRoutes.provider,
            savedServers = saved.serverOrigins(), serverNames = saved.serverNames(), serverAddresses = saved.serverAddresses(),
            serverSelectionGeneration = serverSelectionGeneration)
        showLogoutCleanup()
        try {
            draftAttachmentPreviews.discardOwner(removed.previewOwner())
            persist()
            newChatFiles?.remove(abandoned.flatMap { it.files })
            if (epoch == accountGeneration) {
                sessionOwner.logoutCleanup.update { it.copy(localPending = false) }
                sessionOwner.activeConnectionChanged(saved)
            }
        }
        catch (cancelled: CancellationException) { throw cancelled }
        catch (_: Exception) { /* The shared local retry remains pending. */ }
        finally {
            if (epoch == accountGeneration) {
                sessionOwner.logoutCleanup.update { it.copy(localBusy = false) }
                showLogoutCleanup()
            }
        }
    }
    fun logout() = startLogout(clearCurrent = true)
    fun retryRemoteLogout() = startLogout(clearCurrent = false)

    private fun startLogout(clearCurrent: Boolean) {
        if (state.value.pairing || state.value.serverSwitchBusy || sessionOwner.logoutJob?.isActive == true ||
            (!clearCurrent && sessionOwner.pendingRemoteLogouts.isEmpty())) return
        if (clearCurrent) readScheduler.stop()
        val job = scope.launch(start = CoroutineStart.LAZY) {
            sessionOwner.logoutCleanup.update { it.copy(logoutBusy = true) }
            try {
                if (clearCurrent) {
                    if (saved.session != null) sessionOwner.pendingRemoteLogouts += saved.serverUrl to sessions.detachForLogout()
                    clearPrivate()
                }
                for ((origin, revoke) in sessionOwner.pendingRemoteLogouts) {
                    try { revoke(); sessionOwner.pendingRemoteLogouts -= origin }
                    catch (cancelled: CancellationException) { throw cancelled }
                    catch (_: Exception) { /* Local cleanup and remote revocation have independent retry states. */ }
                }
            } finally {
                sessionOwner.logoutCleanup.update { it.copy(logoutBusy = false) }
                if (sessionOwner.logoutJob == kotlinx.coroutines.currentCoroutineContext()[Job]) sessionOwner.logoutJob = null
                showLogoutCleanup()
            }
        }
        sessionOwner.logoutJob = job
        job.start()
    }
    fun foreground(validateIdentity: Boolean = true, preserveHistory: Boolean = false, firstRead: CompletableDeferred<Unit>? = null) {
        if (firstRead == null) { readRecoveryJob?.cancel(); mutable.value = mutable.value.copy(readRecoveryPending = false) }
        readScheduler.foreground(validateIdentity, preserveHistory, firstRead)
    }
    fun background() {
        readScheduler.background()
        mutable.update { it.copy(pendingPushPrediction = null) }
        commands.stopReceiptRead()
        voice.background()
        newChatVoice.background()
        readRecoveryJob?.cancel()
        mutable.value = mutable.value.copy(readRecoveryPending = false)
        goals.background()
        clearMessageMedia()
        stopTimelines()
        closeSubagents()
        observations.clearDetails()
        observations.stop()
        questions.stopObservation()
        queueState.stopObservation()
        rootHistory.stop()
        chatCatalog.stop()
        composerSettings.stopRead()
        projectState.stopObservation()
        selectionGeneration++
        status.clear()
        usageLimitContinuation.clear()
        mutable.value = mutable.value.copy(historyBusy = false, listBusy = false, catalogCurrent = false, olderBusy = false,
            composerBusy = false, activityBusy = false, activityCurrent = false, queueBusy = false, queueCurrent = false,
            freshness = "Saved snapshot")
        scheduleSave()
    }
    fun retry() { foreground() }
    /** One read-only recovery pass. A committed message receipt can settle its exact pending send. */
    fun retryConversationProblems() {
        if (!visible || saved.session == null || readRecoveryJob?.isActive == true) return
        val failures = conversationReadFailures(state.value)
        val earlierOnly = state.value.onlyEarlierReadsFailed(failures)
        val selection = selectionGeneration; val epoch = accountGeneration; val id = state.value.selectedId ?: return
        val firstRead = CompletableDeferred<Unit>()
        if (!earlierOnly) foreground(preserveHistory = true, firstRead = firstRead)
        mutable.value = mutable.value.copy(readRecoveryPending = failures.isNotEmpty())
        readRecoveryJob = scope.launch {
            try {
                failures.forEach { failure -> when (failure.area) {
                    ConversationReadArea.Older -> older()
                    ConversationReadArea.Timeline -> failure.turnId?.let { turn -> if (state.value.timelines[turn]?.failedOlder == true) earlierEvents(turn) else refreshTimeline(turn) }
                    ConversationReadArea.Group -> failure.group?.let { group -> loadHistoryGroup(failure.turnId!!, group, older = state.value.historyGroups[group.id]?.failedOlder == true, retry = true) }
                    ConversationReadArea.Media -> failure.media?.let { retryMessageMedia(it.turnId, it.messageId, it.attachmentId) }
                    ConversationReadArea.Detail -> retryActivityDetail()
                    else -> Unit // The restarted observation loops own the ordinary reads.
                } }
                val timelineReads = async { timeline.awaitCurrentReads() }
                val historyReads = async { rootHistory.awaitCurrentReads() }
                if (earlierOnly) {
                    joinAll(timelineReads, historyReads)
                    return@launch
                }
                val mediaReads = async { media.awaitCurrentReads() }
                val requested = listOf(timelineReads, historyReads, mediaReads)
                firstRead.await()
                val observationReads = async { observations.awaitReads() }
                val queueReads = async { queueState.awaitRead() }
                val questionReads = async { questions.awaitRead() }
                (requested + observationReads + queueReads + questionReads + listOfNotNull(composerSettings.currentRead)).distinct().joinAll()
                val mediaTargets = failures.mapNotNull { it.media }
                if (mediaTargets.isNotEmpty()) state.first { current -> current.selectedId != id || mediaTargets.none { current.messageMedia[it]?.busy == true } }
            } finally {
                if (selection == selectionGeneration && epoch == accountGeneration && state.value.selectedId == id) mutable.value = mutable.value.copy(readRecoveryPending = false)
            }
        }
    }
    fun refreshProjects() = projectState.refreshProjects()
    fun moreProjects() = projectState.moreProjects()
    fun searchProjects(value: String) = projectState.searchProjects(value)
    fun selectProject(id: String?) = projectState.selectProject(id)
    fun openChatRename() {
        if (state.value.session?.capabilities?.renameThreads != true) return
        state.value.selectedChat?.let(chatNames::open)
    }
    fun editChatName(name: String) = chatNames.edit(name)
    fun saveChatName() = chatNames.save()
    fun dismissChatRename() = chatNames.dismiss()
    fun editUnconfirmedChatName() = chatNames.editUnconfirmed()
    fun createChatInCurrentProject() {
        startNewChatDraft(saved.serverUrl, sourceChat = state.value.selectedChat)
    }
    internal fun startNewChatDraft(origin: String? = null, projectFilter: String? = null,
        sourceChat: Chat? = null, projectName: String? = null) {
        if (!canChangeServer()) return
        val destination = newChatPreferences.destination(origin, projectFilter, sourceChat, projectName,
            state.value.selectedChat) ?: return
        cancelRecordedDictation()
        newChatCoordinator.start(destination)
    }

    internal fun newChatDefault(origin: String) = newChatPreferences.newChatDefault(origin)
    internal suspend fun newChatDefaultOptions(origin: String) = newChatPreferences.newChatDefaultOptions(origin)
    internal fun setNewChatDefault(options: NewChatDefaultOptions, choice: NewChatModelChoice?) =
        newChatPreferences.setNewChatDefault(options, choice)

    internal fun resumeNewChatDraft(id: String) {
        if (!canChangeServer()) return
        newChatDrafts.value.shortcuts[id]?.let { shortcut ->
            if (saved.newChatProfile(shortcut.destination.origin)?.let(shortcut.destination::matches) == true)
                openServerChat(shortcut.destination.origin, shortcut.chat)
            return
        }
        newChatDrafts.value.drafts[id]?.let { reopenNewChatDraft(it) }
    }
    private fun reopenNewChatDraft(draft: NewChatDraft, recoverReceipt: Boolean = false): Boolean {
        if (saved.newChatProfile(draft.destination.origin)?.let(draft.destination::matches) != true) return false
        if (newChatDrafts.value.activeId != draft.id && !dismissVisibleNewChat()) return false
        cancelRecordedDictation()
        if (!newChatCoordinator.resume(draft.id)) return false
        // A notification may arrive before the first-message acknowledgement.
        // Checking a reserved receipt cannot submit the first message again.
        if (recoverReceipt && draft.message != null && !newChatDrafts.value.submitting) newChatCoordinator.submit()
        return true
    }
    private fun dismissVisibleNewChat(): Boolean = newChatDrafts.value.activeId == null || closeNewChatDraft()
    internal fun closeNewChatDraft(): Boolean {
        if (newChatDrafts.value.editorBusy) return false
        cancelNewChatDictation()
        return newChatCoordinator.close()
    }
    internal fun startNewChatDictation() = newChatVoice.startMain()
    internal fun cancelNewChatDictation() { newChatVoice.cancel() }
    internal fun finishNewChatDictation() = newChatVoice.finish()
    internal fun sendNewChatDictation() = newChatVoice.finish(sendAfter = true)
    internal fun retryNewChatDictation() = newChatVoice.retry()
    private fun restoreMessageEdit(id: String?) = messageEdits.restore(id)
    internal fun openMessageEdit(owner: HistoryThreadOwner, turnId: String, message: Message) = messageEdits.open(owner, turnId, message)
    internal fun resumeMessageEdit(contextId: String) = messageEdits.resume(contextId)
    internal fun closeMessageEdit(contextId: String) = messageEdits.close(contextId)
    internal fun discardMessageEdit(contextId: String) = messageEdits.discard(contextId)
    internal fun messageEditText(contextId: String, text: String) = messageEdits.editText(contextId, text)
    internal fun checkMessageEdit(contextId: String) = messageEdits.check(contextId)
    internal fun canSaveMessageEdit(contextId: String): Boolean = messageEdits.canSave(contextId)
    internal fun saveMessageEdit(contextId: String) = messageEdits.save(contextId)

    private fun forgetEditedHistory(id: String) {
        persistence.forgetHistory(id)
        saved = saved.copy(timelines = saved.timelines - id, historyPositions = saved.historyPositions - id)
        navigationWindows.forget(id)
    }

    private fun invalidateEditedHistory(id: String) {
        val selected = state.value.selectedId == id
        if (selected) {
            rootHistory.stop()
            timeline.restore(emptyMap(), emptyMap())
            observations.stop()
            observations.clearDetails()
            observations.restore(null)
            questions.select(id)
            clearMessageMedia()
        }
        forgetEditedHistory(id)
        if (selected) {
            val current = state.value
            mutable.value = current.copy(history = null, retainedHistory = false, historyError = null, olderError = null,
                historyPosition = HistoryPosition(), historyResetGeneration = current.historyResetGeneration + 1)
            if (visible) {
                rootHistory.requestLatest(reset = true)
                startTimelinePolling()
                startActivityPolling()
                observations.refresh()
                questions.startPolling()
            }
        }
        scheduleSave()
    }

    fun branchFromMessage(turnId: String, message: Message) = branches.branchFromMessage(turnId, message)
    fun retryBranch() = branches.retryBranch()
    fun dismissBranch(forget: Boolean = false) = branches.dismissBranch(forget)
    fun openCreatedBranch() = branches.openCreatedBranch()
    private fun openBranch(sourceId: String, chat: Chat) {
        val parent = state.value.selectedChat?.takeIf { it.id == sourceId }
        if (parent != null) {
            navigationWindows.rememberBranch(sourceId, state.value.history, state.value.timelines, state.value.historyGroups)
            val parents = (saved.parentChats + ParentChat(parent, branchChildId = chat.id)).takeLast(4)
            val retained = parents.map { it.chat.id }.toSet()
            navigationWindows.retainOnly(retained)
            changeSelection(chat.id, chat, null, parents)
        } else select(chat.id)
        mutable.value = mutable.value.copy(branch = null, createdChatId = chat.id)
    }
    fun retryChatCreation() = projectState.retryChatCreation()
    fun dismissChatCreation(forget: Boolean = false) = projectState.dismissChatCreation(forget)
    fun consumeCreatedChat() { mutable.value = mutable.value.copy(createdChatId = null) }
    fun openCreatedChat() = projectState.openCreatedChat()
    fun refreshProjectChats() = projectState.refreshProjectChats()
    fun moreProjectChats() = projectState.moreProjectChats()
    private fun startActivityPolling() = observations.startPolling()
    fun refreshActivity() = observations.refresh()

    private fun applyActivityObservation(next: ActivityObservation) {
        val previous = state.value
        mutable.value = previous.copy(activity = next.page, activityBusy = next.busy, activityCurrent = next.current, activitySync = next.sync,
            activityError = next.error, activityCompatibilityIssue = next.compatibilityIssue, activityDetailTarget = next.detailTarget,
            backgroundReadErrors = previous.backgroundReadErrorsWith(ConversationReadArea.Activity, next.error.takeIf { next.backgroundRetry }),
            activityDetail = next.detail, activityDetailBusy = next.detailBusy, activityDetailCurrent = next.detailCurrent, activityDetailError = next.detailError)
        followChatSettings()
        val observed = next.page?.takeIf { next.current && it.threadId == previous.selectedId && it.goalKnown } ?: return
        val prior = previous.activity?.takeIf { previous.activityCurrent && it.threadId == observed.threadId && it.goalKnown }
        val before = if (prior != null) prior.goal else previous.goalPage?.takeIf { it.threadId == observed.threadId }?.goal
        val after = observed.goal
        if ((prior == null && (before != null || after != null)) || before?.status != after?.status || before?.objective != after?.objective) {
            goals.invalidateObservedGoal()
        }
    }

    internal suspend fun readSelectedWorkingDirectory(expectedThreadId: String): String? {
        val account = accountGeneration
        val selection = selectionGeneration
        fun checkSelection() {
            if (account != accountGeneration || selection != selectionGeneration || state.value.selectedId != expectedThreadId) {
                throw CancellationException("Chat selection changed.")
            }
        }
        checkSelection()
        val path = try {
            authorized { token ->
                checkSelection()
                workingDirectory(token, expectedThreadId)
            }
        } catch (error: ApiFailure) {
            if (error.status == 401) clearPrivate(error.message)
            throw error
        }
        checkSelection()
        return path
    }

    fun retryTurn(turnId: String) = turnRetries.retryTurn(turnId)
    internal fun refreshUsageLimitContinuation(target: UsageLimitContinuationTarget) = usageLimitContinuation.refresh(target)
    internal fun changeUsageLimitContinuation(target: UsageLimitContinuationTarget, enabled: Boolean) =
        usageLimitContinuation.change(target, enabled)
    internal fun continueInterruptedTurn(owner: HistoryThreadOwner, turnId: String) =
        turnRetries.continueInterruptedTurn(owner, turnId)
    fun openGoal() = goals.openGoal()
    fun closeGoal() = goals.closeGoal()
    fun beginGoalComposer(edit: Boolean = false) {
        val current = state.value
        if (current.goalUi().canBeginGoalComposer) goals.beginGoalComposer(edit, current.draft)
    }
    fun cancelGoalComposer() = goals.cancelGoalComposer()
    fun reviewGoalComposer() = goals.reviewGoalComposer()
    fun dismissGoalReplacement() = goals.dismissGoalReplacement()
    fun submitGoalComposer(replaceConfirmed: Boolean = false) = goals.submitGoalComposer(replaceConfirmed)
    fun refreshGoal() = goals.refreshGoal()
    fun mutateGoal(action: String, objective: String? = null, expectedRevision: String? = null) =
        goals.mutateGoal(action, objective, expectedRevision)
    fun retryGoal() = goals.retryGoal()
    fun reviewedGoal() = goals.reviewedGoal()
    private fun restoredTimelines(id: String?) = timeline.restoredTimelines(id, saved.snapshots[id]?.page)
    private fun stopTimelines() = timeline.stop()
    private fun startTimelinePolling() = timeline.startPolling()
    fun refreshTimeline(turnId: String) = loadTimeline(turnId, older = false, reset = false, explicit = true)
    fun requestMessageMedia(turnId: String, messageId: String, attachmentId: String) = media.request(turnId, messageId, attachmentId)
    internal fun messageMediaOwner() = state.value.messageMediaUiOwner().copy(downloadSelection = downloadSelection)
    private fun requireDownloadOwner(expected: MessageMediaUiOwner, target: MessageMediaTarget) {
        if (!messageMediaOwner().matchesDownload(expected, target)) {
            throw CancellationException("Attachment selection changed.")
        }
    }
    internal suspend fun readMessageDownloadMetadata(expected: MessageMediaUiOwner, target: MessageMediaTarget): AttachmentDownloadMetadata {
        requireDownloadOwner(expected, target)
        return media.downloadMetadata(target)
    }
    internal suspend fun enqueueMessageDownload(expected: MessageMediaUiOwner, target: MessageMediaTarget, sourceItemId: String,
        metadata: AttachmentDownloadMetadata?, enqueue: (SystemMessageDownloadRequest) -> Unit) {
        requireDownloadOwner(expected, target)
        val request = media.systemDownload(target, sourceItemId, metadata)
        requireDownloadOwner(expected, target)
        enqueue(request)
    }
    internal suspend fun saveMessageDownload(expected: MessageMediaUiOwner, target: MessageMediaTarget,
        metadata: AttachmentDownloadMetadata, openOutput: () -> OutputStream) {
        requireDownloadOwner(expected, target)
        media.saveDownload(target, metadata) {
            requireDownloadOwner(expected, target)
            openOutput()
        }
    }
    fun releaseMessageMedia(turnId: String, messageId: String, attachmentId: String) = media.release(turnId, messageId, attachmentId)
    fun retryMessageMedia(turnId: String, messageId: String, attachmentId: String) = media.retry(turnId, messageId, attachmentId)
    fun previewMessageAttachment(turnId: String, messageId: String, attachmentId: String) = media.preview(turnId, messageId, attachmentId)
    fun closeMessagePreview() = media.closePreview()
    private fun clearMessageMedia(except: Job? = null) = media.clear(except)
    fun reloadTimeline(turnId: String) = loadTimeline(turnId, older = false, reset = true, explicit = true)
    fun earlierEvents(turnId: String) = loadTimeline(turnId, older = true, reset = false, explicit = true)
    fun loadEarlierHistory(explicit: Boolean = true) {
        if (!visible || saved.session == null) return
        val reading = state.value
        val target = historySlice(reading).earlier ?: return
        if (earlierHistoryBusy(reading, target) || !explicit && earlierHistoryError(reading, target) != null) return
        if (target.refreshLatest) {
            rootHistory.requestLatest(reset = reading.displaysSavedUngroupedHistory())
        } else if (target.turnId == null) older()
        else loadTimeline(target.turnId, older = target.cursor != null,
            reset = target.cursor == null && reading.timelines[target.turnId]?.newerAvailable == true, explicit = explicit)
    }
    private fun loadTimeline(turnId: String, older: Boolean, reset: Boolean, explicit: Boolean) = timeline.loadTimeline(turnId, older, reset, explicit)
    fun loadHistoryGroup(turnId: String, group: HistoryGroup, older: Boolean = false, retry: Boolean = false) = timeline.loadHistoryGroup(turnId, group, older, retry)
    fun openActivityDetail(turnId: String, itemId: String) = observations.openDetail(turnId, itemId)
    fun retryActivityDetail() = observations.retryDetail()
    fun closeActivityDetail() = observations.closeDetail()
    fun networkAvailable() {
        // Replace the transport and revalidate identity. A network change is not a new selection.
        if (visible) foreground(preserveHistory = true)
    }
    fun select(id: String?) {
        if (id != null) newChatCoordinator.boundDraft(saved.serverUrl, id)?.let { reopenNewChatDraft(it); return }
        if (!dismissVisibleNewChat()) return
        if (id != null && id == state.value.selectedId) return
        navigationWindows.clear()
        changeSelection(id, knownChat(id), null, emptyList())
    }
    private fun knownChat(id: String?) =
        (state.value.catalog?.priority.orEmpty() + state.value.catalog?.recent.orEmpty() +
            state.value.projectChats?.priority.orEmpty() + state.value.projectChats?.recent.orEmpty()).find { it.id == id }
            ?: saved.selectedChatSummary?.takeIf { it.id == id }

    private fun changeSelection(id: String?, summary: Chat?, subagent: SubagentSummary?, parents: List<ParentChat>,
        restoredHistory: HistoryPage? = null, validateIdentity: Boolean = false) {
        chatCatalog.cancelLookup()
        downloadSelection++
        chatNames.selectionChanged()
        cancelRecordedDictation()
        stopTimelines()
        agents.clear()
        observations.clearDetails(); observations.stop(); clearMessageMedia()
        selectionGeneration++; status.clear(); queueState.stopObservation(); readScheduler.stop(); rootHistory.stop(); composerSettings.stopRead()
        usageLimitContinuation.clear()
        saved = saved.copy(selectedId = id, selectedChatSummary = summary, selectedSubagent = subagent, parentChats = parents)
        val history = restoredHistory ?: saved.snapshots[id]?.page
        val retainedTimelines = navigationWindows.takeTimelines(id) ?: restoredTimelines(id)
        mutable.value = mutable.value.copy(selectedId = id, history = history, retainedHistory = history != null, historyNewerAvailable = false, draft = saved.drafts[id].orEmpty(), historyError = null, olderError = null, freshness = "Saved snapshot", historyBusy = false, olderBusy = false,
            pendingPushPrediction = null,
            backgroundReadErrors = state.value.backgroundReadErrors.filterKeys { it == ConversationReadArea.Catalog },
            selectedChatSummary = summary, activity = saved.activities[id]?.page, activityBusy = false, activityCurrent = false, activityError = null,
            subagents = null, subagentsError = null, parentChat = parents.lastOrNull()?.chat, isSubagent = subagent != null, historyPosition = restoredPosition(id, history),
            timelines = retainedTimelines.filterKeys { !it.startsWith("group:") }.mapValues { (_, window) -> window.copy(current = false, busy = false, olderBusy = false) },
            historyGroups = retainedTimelines.filterKeys { it.startsWith("group:") }.mapKeys { it.key.removePrefix("group:") }.mapValues { (_, window) -> window.copy(current = false, busy = false, olderBusy = false) })
        timeline.restore(state.value.timelines, state.value.historyGroups)
        observations.restore(state.value.activity)
        showComposerDraft(id)
        restoreMessageEdit(id)
        scheduleSave()
        if (visible) foreground(validateIdentity = validateIdentity, preserveHistory = restoredHistory != null)
    }
    fun openSubagents() = agents.open()
    fun closeSubagents() = agents.close()
    fun refreshSubagents() = agents.refresh()
    fun moreSubagents() = agents.more()
    fun openChild(id: String) = agents.openChild(id)
    fun openTimelineChild(turnId: String, eventId: String) = agents.openTimelineChild(turnId, eventId)
    fun backToParent() = agents.backToParent()
    private fun restoredPosition(id: String?, history: HistoryPage?) = persistence.readingPosition(id, history)
    fun rememberHistoryPosition(id: String, index: Int, offset: Int, followLatest: Boolean, anchorKey: String? = null, expandedWork: List<String>? = null) {
        val position = persistence.rememberReadingPosition(id, index, offset, followLatest, anchorKey, expandedWork) ?: return
        if (state.value.selectedId == id) mutable.value = mutable.value.copy(historyPosition = position)
        scheduleSave()
    }
    internal suspend fun seekLatestPrompt(owner: HistoryThreadOwner): LatestPromptTarget? = seekHistoryTarget(owner, HistorySeek())
    internal suspend fun myMessages(owner: HistoryThreadOwner, cursor: MyMessagesCursor): MyMessagesPage {
        if (!visible || state.value.historyThreadOwner() != owner) throw CancellationException("History owner changed.")
        return rootHistory.myMessages(cursor)
    }
    internal suspend fun seekHistoryTarget(owner: HistoryThreadOwner, request: HistorySeek): LatestPromptTarget? {
        if (!visible || state.value.historyThreadOwner() != owner) throw CancellationException("History owner changed.")
        return rootHistory.seekHistoryTarget(request)
    }
    internal fun revealLatestHistory() { if (visible && state.value.historyNewerAvailable) rootHistory.requestLatest(reset = true) }
    private suspend fun refreshHistory(reset: Boolean) = rootHistory.refresh(reset)
    fun older() = rootHistory.earlier()
    fun moreChats() = chatCatalog.moreChats()
    internal suspend fun observeComposerPredictions(owner: HistoryThreadOwner) = predictions.observe(owner)
    internal fun requestComposerPrediction(target: ComposerPredictionTarget) = predictions.request(target)
    internal fun dismissComposerPrediction(target: ComposerPredictionTarget) = predictions.dismiss(target)
    internal fun dismissComposerPrediction(prediction: ComposerPredictionOffer) = predictions.dismiss(prediction)
    internal fun acceptComposerPrediction(prediction: ComposerPredictionOffer, text: String): Boolean = predictions.accept(prediction, text)
    internal fun sendComposerPrediction(prediction: ComposerPredictionOffer): Boolean = predictions.send(prediction)
    internal fun chooseComposerPredictionModel(prediction: ComposerPredictionOffer, id: String): Boolean =
        composerSettings.choosePredictionModel(prediction, id) { predictions.accept(prediction, prediction.text) }
    internal fun chooseComposerPredictionEffort(prediction: ComposerPredictionOffer, effort: String): Boolean =
        composerSettings.choosePredictionEffort(prediction, effort) { predictions.accept(prediction, prediction.text) }

    fun draft(value: String) {
        val current = state.value; val id = current.selectedId ?: return
        if (current.isSubagent || current.queueEdit != null || commands.isPending(id)) return
        if (current.goalEditor != null) { goals.editDraft(value); return }
        if (value.isNotEmpty()) current.composerPredictionTarget(manual = true)?.let(::dismissComposerPrediction)
        // Keep the entire edit on screen. Never persist or dispatch a shortened prefix.
        val fits = value.draftProblem() == null
        if (fits) saved = saved.copy(drafts = saved.drafts + (id to value))
        mutable.update { it.copy(draft = value, pendingPushPrediction = if (value.isEmpty()) it.pendingPushPrediction else null) }
        if (value.isEmpty()) followChatSettings()
        if (fits) scheduleSave()
    }
    fun keepAwake(enabled: Boolean) { saved = saved.copy(keepAwake = enabled); mutable.value = mutable.value.copy(keepAwake = enabled); scheduleSave() }
    fun theme(value: String) { if (value !in setOf("dark", "light", "system")) return; saved = saved.copy(theme = value); mutable.value = mutable.value.copy(theme = value); scheduleSave() }

    internal fun setProjectPinned(project: Project, pinned: Boolean, serverSelectionGeneration: Int) {
        val current = state.value
        if (!canChangeServer() || current.serverSelectionGeneration != serverSelectionGeneration ||
            current.session?.capabilities?.projects != true) return
        val pins = saved.pinnedProjects
        val updated = if (pinned) {
            if (!project.canPin() || pins.size >= MAX_PINNED_PROJECTS || pins.any { it.id == project.id }) return
            listOf(project) + pins
        } else pins.filterNot { it.id == project.id }
        if (updated == pins) return
        saved = saved.copy(pinnedProjects = updated)
        mutable.value = current.copy(pinnedProjects = updated)
        scheduleSave()
    }

    fun composerError(message: String?) = composerSettings.composerError(message)
    fun dictating(active: Boolean) = voice.dictating(active)
    fun dictationPreview(value: String) = voice.preview(value)
    fun startMainDictation() = voice.startMain()
    fun startQuestionDictation(questionId: String, turnId: String) = voice.startQuestion(questionId, turnId)
    private fun recordedTargetExists(target: DictationTarget) = voice.targetExists(target)
    fun sendRecordedDictation() = voice.finish(sendAfter = true)
    fun finishRecordedDictation() = voice.finish()
    fun cancelRecordedDictation() = voice.cancel()
    fun retryRecordedDictation() = voice.retry()
    fun recordedDictationError(message: String, questionId: String? = null, turnId: String? = null, queueItemId: String? = null, queueEditContextId: String? = null) = voice.recordingError(message, questionId, turnId, queueItemId, queueEditContextId)
    internal fun recordedDictationFailure(problem: DictationProblem, message: String, questionId: String?, turnId: String?, queueItemId: String?, queueEditContextId: String?) = voice.recordingError(message, questionId, turnId, queueItemId, queueEditContextId, problem)
    fun appendDictation(value: String) = voice.append(value)
    private fun visibleAttachments(id: String?) = uploads.visible(id)
    private fun showComposerDraft(id: String?) {
        goals.select(id)
        closeActivityDetail()
        voice.resetLegacy(clearError = true)
        questions.select(id)
        queueState.select()
        mutable.value = mutable.value.copy(questionDictatingId = null, questionDictationPreview = "", questionDictationError = null)
        composerSettings.showDraft(id, commands.recoveryMessage(id))
        commands.select(); uploads.select()
    }
    private fun followChatSettings() = composerSettings.followChat()
    private fun loadComposer() { composerSettings.load() }
    fun refreshComposer() = composerSettings.refreshComposer()
    internal fun questionConversationVisible(threadId: String, visible: Boolean) = questions.conversationVisible(threadId, visible)
    /** Explicit editing/settings interaction, separate from background observation. */
    fun connectComposer() = composerSettings.connectComposer()
    internal fun connectDesktopHandoff() = composerSettings.connectDesktopHandoff()
    private fun invalidateOwnerReads() {
        goals.invalidateOwnership()
        questions.stopObservation()
        questions.startPolling()
    }

    fun refreshQuestions() = questions.refreshQuestions()
    fun openHistoryQuestion(questionId: String, turnId: String) = questions.openHistoryQuestion(questionId, turnId)
    fun closeQuestion() = questions.closeQuestion()
    fun questionDraft(questionId: String, value: String) = questions.questionDraft(questionId, value)
    fun skipQuestion(questionId: String) = questions.skipQuestion(questionId)
    fun questionDictating(questionId: String, active: Boolean) = voice.questionDictating(questionId, active)
    fun questionDictationPreview(questionId: String, value: String) = voice.questionPreview(questionId, value)
    fun appendQuestionDictation(questionId: String, value: String) = voice.appendQuestion(questionId, value)
    fun questionDictationError(questionId: String, message: String?) = voice.questionError(questionId, message)
    fun cancelQuestionDictation(questionId: String) = voice.cancelQuestion(questionId)
    fun answerQuestion(questionId: String, answer: String) = questions.answerQuestion(questionId, answer)
    fun retryAnswer() = questions.retryAnswer()
    fun confirmAnswerReviewed() = questions.confirmAnswerReviewed()
    fun permission(value: String?) = composerSettings.permission(value)
    fun model(id: String) = composerSettings.model(id)
    fun effort(value: String) = composerSettings.effort(value)
    fun changeSpeed(tier: String?) = composerSettings.changeSpeed(tier)
    fun closeSessionStatus() = status.close()
    fun openSessionStatus() { status.open(); composerSettings.observeChatSettings() }
    fun refreshSessionStatus() { status.refresh(); composerSettings.observeIfDue() }
    fun mode(id: String) = composerSettings.mode(id)
    fun togglePlugin(id: String) = composerSettings.togglePlugin(id)
    fun attach(source: AttachmentSource) = uploads.attach(source)
    internal suspend fun previewDraftAttachment(threadId: String, attachmentId: String) = uploads.preview(threadId, attachmentId)
    fun retryAttachment(localId: String) = uploads.retry(localId)
    fun removeAttachment(attachmentId: String) = uploads.remove(attachmentId)
    fun send() { if (!state.value.pendingSend && state.value.goalEditor != null && state.value.queueEdit == null) submitGoalComposer() else commands.submit("send", "queue") }
    fun sendNow() {
        val current = state.value
        if (current.goalEditor != null && current.queueEdit == null) submitGoalComposer() else commands.submit("send", "now")
    }
    private fun startQueuePolling() = queueState.startPolling()
    fun refreshQueue() = queueState.refresh()
    fun beginQueueEdit(id: String) = queueState.beginEdit(id)
    fun queueEditText(value: String) = queueState.editText(value)
    fun cancelQueueEdit() = queueState.cancelEdit()
    fun saveQueueEdit() = queueState.saveEdit()
    fun editQueued(id: String, text: String) = queueState.mutate("edit", id, text = text)
    fun sendQueuedNow(id: String) = queueState.mutate("send_now", id)
    fun migrateQueued(id: String) = queueState.mutate("migrate", id)
    fun sendSavedQueuedNow(id: String) = queueState.mutate("send_saved_now", id)
    fun removeSavedQueued(id: String, reviewed: Boolean = false) = queueState.mutate("remove_saved", id, reviewed = reviewed)
    fun removeQueued(id: String) = queueState.mutate("remove", id)
    fun removeQueuedAfterReview(id: String) = queueState.mutate("remove", id, reviewed = true)
    fun moveQueued(id: String, index: Int) = queueState.mutate("move", id, index = index)
    fun retryQueueMutation() = queueState.retryMutation()
    fun confirmQueueMutationReviewed() = queueState.confirmMutationReviewed()
    fun stop() = commands.submit("stop")
    fun confirmDeliveryReviewed() = commands.confirmReviewed()
    internal fun retryCommand(threadId: String?, pending: PendingCommand?) = commands.retry(threadId, pending)
    internal fun confirmDeliveryReviewed(threadId: String?, pending: PendingCommand) = commands.confirmReviewed(threadId, pending)
}
