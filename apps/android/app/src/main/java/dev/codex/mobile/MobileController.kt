package dev.codex.mobile

import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.CoroutineDispatcher
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.CompletableDeferred
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.CoroutineStart
import kotlinx.coroutines.Job
import kotlinx.coroutines.NonCancellable
import kotlinx.coroutines.async
import kotlinx.coroutines.coroutineScope
import kotlinx.coroutines.currentCoroutineContext
import kotlinx.coroutines.delay
import kotlinx.coroutines.ensureActive
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.flow.first
import kotlinx.coroutines.flow.update
import kotlinx.coroutines.launch
import kotlinx.coroutines.joinAll
import kotlinx.coroutines.sync.Mutex
import kotlinx.coroutines.sync.Semaphore
import kotlinx.coroutines.sync.withLock
import kotlinx.coroutines.sync.withPermit
import kotlinx.coroutines.withContext
import java.io.OutputStream
import java.util.UUID
import kotlin.coroutines.ContinuationInterceptor

private const val SUBAGENT_READ_ONLY = "This agent conversation is read-only. Continue or direct its work from the parent conversation on your PC."
private const val LOCAL_STATE_SAVE_ERROR = "Could not save local state."
private const val LOCAL_CLEAR_ERROR = "Could not clear local data. Retry signing out."
private const val DESKTOP_COMPOSER_RECHECK_MS = 10_000L

class MobileController internal constructor(private val scope: CoroutineScope, private val computationDispatcher: CoroutineDispatcher,
    private val captureFactory: () -> PcmCapture, private val now: () -> Long, private val sessionOwner: MobileSessionOwner,
    startRecordingService: suspend (() -> Unit) -> AutoCloseable? = { null },
    private val dictationProviderStore: DictationProviderStore? = null,
    private val dictationProviderClient: DictationProviderClient? = null,
    private val newChatFiles: NewChatFiles? = null) {
    constructor(factory: (String) -> MobileApi, store: PrivateStore, scope: CoroutineScope,
        computationDispatcher: CoroutineDispatcher = scope.coroutineContext[ContinuationInterceptor] as? CoroutineDispatcher ?: Dispatchers.Default,
        captureFactory: () -> PcmCapture = { throw IllegalStateException("Audio capture is unavailable.") },
        now: () -> Long = System::currentTimeMillis) :
        this(scope, computationDispatcher, captureFactory, now, MobileSessionOwner(factory, store, now, computationDispatcher))

    private val mutable = MutableStateFlow(ScreenState())
    @Volatile private var downloadSelection = 0L
    val state = mutable.asStateFlow()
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

    private val sessions = sessionOwner.sessions
    internal val newChatCoordinator = NewChatDraftCoordinator(sessions, persistence, scope, now, newChatFiles,
        ::scheduleSave, ::openServerChat)
    internal val newChatDrafts get() = newChatCoordinator.state
    private val dictationProviderGate = Mutex()
    private var dictationProviderSettings: DictationProviderSettings? = null
    private var dictationStatusJob: Job? = null
    private val dictationRouting = DictationRouting(
        inspect = { origin ->
            try {
                sessions.authorizedOnWithIdentity(origin) { token, identity ->
                    if (!identity.capabilities.dictation) DictationServerStatus.Unavailable
                    else try {
                        if (dictationAvailable(token)) DictationServerStatus.Available else DictationServerStatus.Unavailable
                    } catch (error: ApiFailure) {
                        if (error.status == 404) DictationServerStatus.Legacy else throw error
                    }
                }
            } catch (error: ApiFailure) {
                if (error.code == "codex_account_missing") DictationServerStatus.Unavailable else throw error
            }
        },
        server = ::serverDictation,
        fallback = ::providerDictation
    )
    private val quickServerActivity = CrossServerActiveCatalog { origin ->
        sessions.authorizedOn(origin) { token -> checkNotNull(chats(token).body) }
    }
    private val desktopApplication = DesktopApplicationCoordinator(sessions, scope, ::clearPrivate)
    internal val desktopApplicationState = desktopApplication.state
    internal val desktopApplicationActions: DesktopApplicationUiActions = desktopApplication
    private val timeline = TimelineCoordinator(sessions, persistence, scope, now,
        context = { TimelineContext(state.value.selectedId, state.value.history, state.value.activity, state.value.historyPosition, saved.session?.capabilities, visible) },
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
            CommandContext(reading.selectedId, visible, reading.isSubagent, saved.session?.capabilities, reading.composer, reading.settingsBusy || reading.continuingInterruptedTurn || reading.messageEdit?.saving == true, reading.queueEdit != null,
                reading.draft, ComposerSelection(reading.selectedModel, reading.selectedEffort, reading.selectedMode, reading.selectedPluginIds, reading.selectedPermission), visibleAttachments(reading.selectedId))
        }, persistLatest = ::persist, scheduleSave = ::scheduleSave,
        refreshDraft = { id -> if (state.value.selectedId == id) mutable.value = mutable.value.copy(draft = saved.drafts[id].orEmpty(), attachments = visibleAttachments(id)) },
        refresh = { foreground() }, revoked = ::clearPrivate,
        storageFailed = { mutable.value = mutable.value.copy(historyError = LOCAL_STATE_SAVE_ERROR) }, reportError = ::composerError,
        changed = { next -> mutable.value = mutable.value.copy(sending = next.running, pendingSend = next.pendingSend, pendingStop = next.pendingStop,
            commandUncertain = next.uncertain, commandCompatibilityIssue = next.compatibilityIssue, pendingCommand = next.pending) },
        acceptedSend = ::rememberMobileSendDestination)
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
            AttachmentContext(reading.selectedId, reading.isSubagent, reading.queueEdit != null, commands.isPending(reading.selectedId), reading.composer, saved.session?.capabilities)
        }, scheduleSave = ::scheduleSave, reportError = ::composerError, revoked = ::clearPrivate,
        changed = { next -> if (state.value.selectedId == next.threadId) mutable.value = mutable.value.copy(attachments = next.attachments) },
        metadataCommitted = ::privateStateSaved)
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
        startRecordingService = startRecordingService, resolveTranscription = ::resolveDictation,
        prepareCapture = ::prepareDictationCapture)
    private val newChatVoice: DictationCoordinator = DictationCoordinator(sessions, scope, captureFactory,
        context = {
            val view = newChatDrafts.value
            val draft = view.active
            DictationContext(draft?.id, visible, draft != null, false, null,
                view.busy || draft?.creation != null || draft?.message != null, draft?.text.orEmpty(), null, null, null,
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
                val provider = providerDictation()
                try { source.authorized { transcribe(it, id, wav) } }
                catch (error: ApiFailure) {
                    if (provider == null || error.status !in setOf(404, 501) && error.code != "codex_account_missing") throw error
                    provider.transcribe(id, wav)
                }
            }
        })
    private val rootHistory = HistoryCoordinator(sessions, persistence, timeline, scope,
        context = { HistoryReadContext(state.value.selectedId, state.value.history, state.value.isSubagent) },
        persistLatest = ::persistReadSnapshot, updates = object : HistoryReadUpdates {
            override fun loading(older: Boolean) {
                mutable.value = if (older) mutable.value.copy(olderBusy = true, olderError = null) else mutable.value.copy(historyBusy = true)
            }
            override fun loaded(page: HistoryPage, older: Boolean) {
                mutable.value = if (older) mutable.value.copy(history = page, olderBusy = false)
                else mutable.value.copy(history = page, retainedHistory = false, historyBusy = false, historyError = null,
                    backgroundReadErrors = state.value.backgroundReadErrorsWith(ConversationReadArea.History, null),
                    olderError = state.value.olderError.takeIf { page.nextCursor != null }, freshness = "Up to date")
                if (!older) commands.reconcileMessageReceipt(page.threadId)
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
                mutable.value = mutable.value.copy(selectedId = null, selectedChatSummary = null, messageEdit = null, history = null, retainedHistory = false, historyBusy = false, activity = null, activityBusy = false, activityCurrent = false, listError = "This chat is no longer available.")
                showComposerDraft(null)
            }
            override fun stopped() { mutable.value = mutable.value.copy(historyBusy = false, olderBusy = false) }
        }, computationDispatcher = computationDispatcher)
    private var selectionGeneration = 0
    private var composerPredictionObserver: ComposerPredictionObserver? = null
    private val openedCompletionPushes = linkedSetOf<Triple<UiConnection, String?, String>>()
    private var accountGeneration = 0
    private var serverSelectionGeneration = 0
    private var changingServer = false
    private var readRecoveryJob: Job? = null
    private var branchJob: Job? = null
    private var messageEditJob: Job? = null
    private var listPageJob: Job? = null
    private var saveJob: Job? = null
    private var composerJob: Job? = null
    private var composerConnectJob: Job? = null
    private var composerLoadError: String? = null
    private var desktopHandoffError: String? = null
    private var nextDesktopComposerReadAt = 0L
    private val composerRetry = ReadRetryBackoff()
    private val settingsJobs = mutableMapOf<String, Job>()
    private val status = SessionStatusCoordinator(scope, sessions, mutable, { visible }, { accountGeneration to selectionGeneration })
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
            override fun refreshSecondaryReads() {
                val checkedAt = now()
                val reading = state.value
                val phase = reading.activity?.takeIf { reading.activityCurrent && it.threadId == reading.selectedId }?.phase
                    ?: reading.selectedChat?.phase
                val idleDesktop = reading.composer?.queueOnly == true && phase == "idle"
                if (composerJob?.isActive != true && composerRetry.canRead(checkedAt) &&
                    (composerLoadError != null || idleDesktop && checkedAt >= nextDesktopComposerReadAt))
                    loadComposer(resetRetry = false)
            }
            override fun projectChats(reset: Boolean) { projectState.loadProjectChats(reset) }
            override suspend fun catalog(reset: Boolean) { refreshList(reset) }
            override suspend fun history(reset: Boolean) { refreshHistory(reset) }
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
            requestedQuestionId = next.requestedQuestionId, questionAnswerReceipts = next.questionAnswerReceipts) })
    private val projectState: ProjectCoordinator = ProjectCoordinator(sessions, persistence, scope, now,
        context = {
            val session = saved.session
            ProjectContext(selectionGeneration, visible, session != null,
                session?.capabilities?.projects == true)
        },
        persistLatest = ::persist, scheduleSave = ::scheduleSave, revoked = ::clearPrivate,
        rememberChat = ::rememberSelectedChat, catalogChanged = { mutable.value = mutable.value.copy(catalog = it) },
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
        restoreDictationProvider()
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
            savedServers = saved.serverOrigins(), serverNames = saved.serverNames(), serverSelectionGeneration = serverSelectionGeneration,
            pinnedProjects = saved.pinnedProjects,
            dictationProvider = dictationProviderSettings.toUiState(),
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
        fun normalized(origin: String) = validateServerUrl(origin, BuildConfig.ALLOW_LOOPBACK_HTTP)
        val origin = try { normalized(server) } catch (error: IllegalArgumentException) {
            mutable.update { it.copy(pairError = error.message, pairServerAlreadyActive = false, serverSwitchError = null) }
            return
        }
        val existing = saved.serverOrigins().find { runCatching { normalized(it) }.getOrNull() == origin }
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

    fun switchServer(origin: String) = switchServer(origin, null)

    internal fun openPushTarget(serverId: String?, deviceId: String?, threadId: String?, profileId: String?,
        completion: PushPredictionTap? = null): Boolean {
        if (!canChangeServer()) return false
        when (val target = state.value.pushNavigation(serverId, deviceId, threadId, profileId, saved.pushUiBindings())) {
            PushNavigation.Defer -> return false
            PushNavigation.Ignore -> Unit
            is PushNavigation.Open -> {
                val alreadySelected = state.value.selectedId == target.threadId
                select(target.threadId)
                if (alreadySelected && visible && completion != null) foreground(preserveHistory = true)
                queuePushPrediction(completion)
                chatOpened()
            }
            is PushNavigation.Switch -> switchServer(target.origin, target.threadId, completion = completion)
        }
        return true
    }

    internal fun openServerChat(origin: String, chat: Chat) {
        if (!canChangeServer()) return
        if (origin != saved.serverUrl) {
            switchServer(origin, chat.id, chat)
        } else {
            if (state.value.selectedId != chat.id) {
                navigationWindows.clear()
                changeSelection(chat.id, chat, null, emptyList())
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

    internal suspend fun refreshQuickServerActivity(origins: List<String>, updated: (CrossServerActiveSource) -> Unit) =
        quickServerActivity.refresh(origins, updated)

    internal suspend fun observeComputerReachability(
        origins: List<String>,
        updated: (String, ComputerReachability) -> Unit
    ) = coroutineScope {
        val generation = serverSelectionGeneration
        val probes = Semaphore(3)
        for (origin in origins.distinct()) launch {
            val result = probes.withPermit {
                try { sessions.computerReachability(origin) }
                catch (cancelled: CancellationException) { throw cancelled }
                catch (_: Exception) { ComputerReachability.Unverified }
            }
            if (generation == serverSelectionGeneration) updated(origin, result)
        }
    }

    internal fun refreshDictationServers() {
        if (!state.value.privateStateRestored || dictationStatusJob?.isActive == true) return
        dictationStatusJob = scope.launch(start = CoroutineStart.LAZY) {
            mutable.update { it.copy(dictationCapabilitiesBusy = true) }
            try { observeDictationServers() }
            finally {
                if (dictationStatusJob == currentCoroutineContext()[Job])
                    mutable.update { it.copy(dictationCapabilitiesBusy = false) }
            }
        }
        dictationStatusJob?.start()
    }

    private suspend fun observeDictationServers(stopAtPreferred: Boolean = false): Map<String, DictationServerStatus> {
        val generation = serverSelectionGeneration
        val origins = saved.serverOrigins()
        val results = dictationRouting.observe(origins.sortedBy { it != saved.serverUrl }, stopAtPreferred)
        if (generation == serverSelectionGeneration) mutable.update { current ->
            current.copy(dictationServerStatuses = if (results.size == origins.size) results else current.dictationServerStatuses + results)
        }
        return results
    }

    private suspend fun resolveDictation(): DictationTranscriber {
        val owner = sessions.captureOwner()
        val statuses = observeDictationServers(stopAtPreferred = true)
        owner()
        return dictationRouting.select(statuses)
    }

    private suspend fun prepareDictationCapture() {
        val statuses = state.value.dictationServerStatuses
        val availabilityKnown = statuses.isNotEmpty() && statuses.values.all { it == DictationServerStatus.Unavailable }
        if (dictationProviderSettings == null && (saved.session?.capabilities?.dictation != true || availabilityKnown))
            resolveDictation()
    }

    private fun serverDictation(origin: String): DictationTranscriber {
        val activeOrigin = saved.serverUrl
        val source = sessions.captureServer(origin)
        return DictationTranscriber { id, wav ->
            try {
                source.authorized { transcribe(it, id, wav) }
            } catch (error: ApiFailure) {
                if (error.status != 401 || origin == activeOrigin) throw error
                throw DictationRouteFailure(DictationProblemKind.DictationServerConnection,
                    "The selected dictation server requires pairing.", retryable = false)
            } catch (_: CancellationException) {
                currentCoroutineContext().ensureActive()
                throw DictationRouteFailure(DictationProblemKind.DictationServerConnection,
                    "The selected dictation server changed.", retryable = false)
            }
        }
    }

    private fun providerDictation(): DictationTranscriber? {
        val settings = dictationProviderSettings ?: return null
        val client = dictationProviderClient ?: return null
        return DictationTranscriber { id, wav ->
            if (dictationProviderSettings != settings)
                throw DictationRouteFailure(DictationProblemKind.ProviderChanged, "The dictation provider changed.", retryable = false)
            client.transcribe(settings, id, wav)
        }
    }

    private fun DictationProviderSettings?.toUiState() =
        this?.let { DictationProviderUiState(it.endpoint, it.model, it.apiKey != null) } ?: DictationProviderUiState()

    private suspend fun restoreDictationProvider() = dictationProviderGate.withLock {
        try { dictationProviderSettings = dictationProviderStore?.load() }
        catch (error: CancellationException) { throw error }
        catch (_: Exception) { dictationProviderSettings = null }
    }

    internal suspend fun saveDictationProvider(endpoint: String, model: String, newApiKey: String?): Boolean =
        updateDictationProvider {
            val validated = validateDictationProviderSettings(endpoint, model, newApiKey)
            val priorKey = dictationProviderSettings?.takeIf { it.endpoint == validated.endpoint }?.apiKey
            validated.copy(apiKey = validated.apiKey ?: priorKey)
        }

    internal suspend fun clearDictationProvider(): Boolean = updateDictationProvider { null }

    private suspend fun updateDictationProvider(change: () -> DictationProviderSettings?): Boolean {
        val store = dictationProviderStore ?: return false
        return dictationProviderGate.withLock {
            try {
                val next = change()
                withContext(NonCancellable) {
                    store.save(next)
                    dictationProviderSettings = next
                    mutable.update { it.copy(dictationProvider = next.toUiState()) }
                }
                true
            } catch (error: CancellationException) {
                throw error
            } catch (_: Exception) {
                false
            }
        }
    }

    internal suspend fun quickServerChats(origin: String, project: String?, cursor: String?): ChatPage =
        sessions.authorizedOn(origin) { token ->
            val result = if (project == null) chats(token, cursor)
            else projectChats(token, project.takeUnless { it == PROJECTLESS_FILTER }, project == PROJECTLESS_FILTER, cursor, null)
            checkNotNull(result.body)
        }

    internal suspend fun quickServerSearch(origin: String, project: String?, query: String, cursor: String?): ChatPage =
        sessions.authorizedOn(origin) { token ->
            searchChats(token, query, project.takeUnless { it == PROJECTLESS_FILTER }, project == PROJECTLESS_FILTER, cursor)
        }

    private suspend fun <T> onScheduler(origin: String, work: suspend MobileApi.(String) -> T): T =
        sessions.authorizedOnWithIdentity(origin) { token, identity ->
            if (!identity.capabilities.scheduledTasks) scheduledTasksUnavailable()
            work(token)
        }

    internal suspend fun scheduledTasks(origin: String): ScheduledTaskList =
        onScheduler(origin) { scheduledTasks(it) }

    internal suspend fun scheduledTask(origin: String, id: String, cursor: String? = null): ScheduledTaskDetailPage =
        onScheduler(origin) { scheduledTask(it, id, cursor) }

    internal suspend fun changeScheduledTask(origin: String, request: ScheduledTaskRequest): CreateThreadResult =
        onScheduler(origin) { changeScheduledTask(it, request) }

    internal suspend fun quickServerProjects(origin: String, cursor: String?, query: String? = null): ProjectPage =
        sessions.authorizedOn(origin) { token -> checkNotNull(projects(token, cursor, query = query).body) }

    internal fun browseConnection(origin: String): FeedConnection? {
        val profile = saved.takeIf { it.serverUrl == origin }
            ?: saved.inactiveServers.find { it.serverUrl == origin }
        return profile?.session?.let { FeedConnection(origin, it.serverId, it.deviceId, it.accountEpoch) }
    }

    internal fun browsePins(connection: FeedConnection): List<Project> =
        saved.takeIf { it.serverUrl == connection.origin }?.pinnedProjects
            ?: saved.inactiveServers.find { it.serverUrl == connection.origin }?.pinnedProjects.orEmpty()

    internal fun setBrowsePin(connection: FeedConnection, project: Project, pinned: Boolean): List<Project> {
        val pins = browsePins(connection)
        if (!canChangeServer() || browseConnection(connection.origin) != connection) return pins
        val updated = if (pinned) {
            if (!project.canPin() || pins.size >= MAX_PINNED_PROJECTS || pins.any { it.id == project.id }) return pins
            listOf(project) + pins
        } else pins.filterNot { it.id == project.id }
        if (pins == updated) return pins
        if (saved.serverUrl == connection.origin) {
            saved = saved.copy(pinnedProjects = updated)
            mutable.update { it.copy(pinnedProjects = updated) }
        } else {
            saved = saved.copy(inactiveServers = saved.inactiveServers.map {
                if (it.serverUrl == connection.origin) it.copy(pinnedProjects = updated) else it
            })
        }
        scheduleSave()
        return updated
    }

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
        } else if (visible) foreground()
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
        composerPredictionObserver?.let(::clearComposerPrediction)
        composerPredictionObserver = null
        mutable.update { it.copy(pendingPushPrediction = null) }
        desktopApplication.clear(currentJob)
        dictationStatusJob?.cancel()
        readScheduler.stop(currentJob)
        if (readRecoveryJob != currentJob) readRecoveryJob?.cancel()
        downloadSelection++
        clearMessageMedia(currentJob)
        voice.clear(currentJob)
        rootHistory.stop(currentJob); timeline.clear(currentJob); observations.clear(currentJob); agents.clear(currentJob); commands.clear(currentJob); queueState.clear(currentJob); accountGeneration++; selectionGeneration++; status.clear(currentJob); navigationWindows.clear()
        listOfNotNull(branchJob, messageEditJob, listPageJob, saveJob, composerJob, composerConnectJob).filter { it != currentJob }.forEach { it.cancel() }
        messageEditJob = null
        composerLoadError = null; desktopHandoffError = null; nextDesktopComposerReadAt = 0; composerRetry.reset()
        projectState.clear(currentJob)
        chatNames.clear(currentJob)
        questions.clear(currentJob)
        settingsJobs.values.toList().filter { it != currentJob }.forEach { it.cancel() }; settingsJobs.clear()
        goals.clear(currentJob)
        uploads.clear(currentJob)
        voice.resetLegacy()
    }
    private suspend fun clearPrivate(message: String? = null) {
        val removed = saved
        val abandoned = removed.newChatDrafts.values.filter { it.destination.origin == removed.serverUrl }
        if (newChatDrafts.value.active?.destination?.origin == removed.serverUrl) cancelNewChatDictation()
        sessions.invalidate()
        clearFeatureRuntime(kotlinx.coroutines.currentCoroutineContext()[Job])
        serverSelectionGeneration++
        saved = SavedState(keepAwake = removed.keepAwake, theme = removed.theme, inactiveServers = removed.inactiveServers,
            newChatDrafts = removed.newChatDrafts - abandoned.map { it.id }, lastMobileDestinations = removed.lastMobileDestinations - removed.serverUrl)
        newChatCoordinator.pairingRemoved(removed.serverUrl)
        if (removed.session != null) sessionOwner.pairingRemoved(removed)
        val epoch = accountGeneration
        sessionOwner.logoutCleanup.update { it.copy(localPending = true, localBusy = true) }
        mutable.value = ScreenState(ready = true, keepAwake = saved.keepAwake, theme = saved.theme, pairError = message,
            dictationProvider = dictationProviderSettings.toUiState(),
            savedServers = saved.serverOrigins(), serverNames = saved.serverNames(), serverSelectionGeneration = serverSelectionGeneration)
        showLogoutCleanup()
        try {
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
        readRecoveryJob?.cancel(); mutable.value = mutable.value.copy(readRecoveryPending = false); goals.background(); clearMessageMedia(); stopTimelines(); closeSubagents(); observations.clearDetails(); observations.stop(); questions.stopObservation(); queueState.stopObservation(); rootHistory.stop(); listPageJob?.cancel(); composerJob?.cancel(); projectState.stopObservation(); selectionGeneration++; status.clear(); mutable.value = mutable.value.copy(historyBusy = false, listBusy = false, catalogCurrent = false, olderBusy = false, composerBusy = false, activityBusy = false, activityCurrent = false, queueBusy = false, queueCurrent = false, freshness = "Saved snapshot"); scheduleSave()
    }
    fun retry() { foreground() }
    /** One read-only recovery pass. A committed message receipt can settle its exact pending send. */
    fun retryConversationProblems() {
        if (!visible || saved.session == null || readRecoveryJob?.isActive == true) return
        val failures = conversationReadFailures(state.value)
        val selection = selectionGeneration; val epoch = accountGeneration; val id = state.value.selectedId ?: return
        val firstRead = CompletableDeferred<Unit>()
        foreground(preserveHistory = true, firstRead = firstRead)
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
                val mediaReads = async { media.awaitCurrentReads() }
                val requested = listOf(timelineReads, historyReads, mediaReads)
                firstRead.await()
                val observationReads = async { observations.awaitReads() }
                val queueReads = async { queueState.awaitRead() }
                val questionReads = async { questions.awaitRead() }
                (requested + observationReads + queueReads + questionReads + listOfNotNull(composerJob)).distinct().joinAll()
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
        val remembered = saved.lastMobileDestinations.values.sortedByDescending { it.sentAt }.firstNotNullOfOrNull {
            saved.lastMobileDestination(it.destination.origin)
        }
        val targetOrigin = origin ?: remembered?.origin ?: saved.serverUrl.takeIf { saved.session != null }
            ?: saved.serverOrigins().singleOrNull() ?: return
        val pairing = saved.newChatDestination(targetOrigin) ?: return
        val destination = when {
            sourceChat != null -> draftDestinationForChat(pairing, sourceChat, useSource = true)
            projectFilter != null -> pairing.withProject(projectFilter, projectName ?:
                saved.newChatProfile(targetOrigin)?.projects?.projects?.find { it.id == projectFilter }?.name)
            else -> saved.lastMobileDestination(targetOrigin) ?: if (origin == null && targetOrigin == saved.serverUrl)
                state.value.selectedChat?.let { draftDestinationForChat(pairing, it) } ?: pairing else pairing
        }
        cancelRecordedDictation()
        newChatCoordinator.start(destination)
    }

    private fun draftDestinationForChat(pairing: NewChatDestination, chat: Chat, useSource: Boolean = false): NewChatDestination {
        val folder = state.value.projectChats?.takeIf { panel ->
            pairing.origin == saved.serverUrl && state.value.projectChatsCurrent && (panel.priority + panel.recent).any { it.id == chat.id }
        }
        val filter = chat.projectId ?: PROJECTLESS_FILTER.takeIf {
            chat.project == null && (chat.projectMembershipKnown || folder != null && state.value.selectedProjectId == PROJECTLESS_FILTER)
        }
        return pairing.withProject(filter, chat.project, chat.id.takeIf { filter != null && useSource })
    }

    private fun rememberMobileSendDestination(threadId: String) {
        val pairing = saved.newChatDestination(saved.serverUrl) ?: return
        val target = knownChat(threadId)?.let { draftDestinationForChat(pairing, it) } ?: pairing
        saved = saved.recordMobileDestination(LastMobileDestination(target, now()))
        scheduleSave()
    }

    internal fun newChatDefault(origin: String): NewChatModelChoice? = saved.newChatDefaultChoice(origin)

    internal suspend fun newChatDefaultOptions(origin: String): NewChatDefaultOptions {
        val target = saved.newChatDestination(origin)
            ?: throw ApiFailure(503, "Choose a paired PC.")
        val source = sessions.captureServer(origin)
        val models = source.authorized { token ->
            newComposer(token).models.filter(ComposerModel::supportsDraftEffort).distinctBy(ComposerModel::id)
        }
        if (saved.newChatProfile(origin)?.let(target::matches) != true)
            throw ApiFailure(409, "The selected PC pairing changed.")
        return NewChatDefaultOptions(target, models)
    }

    internal fun setNewChatDefault(options: NewChatDefaultOptions, choice: NewChatModelChoice?): Boolean {
        val target = options.target
        val profile = saved.newChatProfile(target.origin)?.takeIf(target::matches) ?: return false
        if (choice != null && !ComposerOptions(models = options.models).supportsDraftChoice(choice)) return false
        val updated = choice?.let { NewChatDefault(target, it) }
        if (profile.newChatDefault == updated) return true
        saved = if (saved.serverUrl == target.origin && saved.session != null) saved.copy(newChatDefault = updated)
        else saved.copy(inactiveServers = saved.inactiveServers.map {
            if (target.matches(it)) it.copy(newChatDefault = updated) else it
        })
        scheduleSave()
        return true
    }

    internal fun resumeNewChatDraft(id: String) {
        if (!canChangeServer()) return
        cancelRecordedDictation()
        newChatCoordinator.resume(id)
    }
    internal fun closeNewChatDraft() {
        cancelNewChatDictation()
        newChatCoordinator.close()
    }
    internal fun startNewChatDictation() = newChatVoice.startMain()
    internal fun cancelNewChatDictation() { newChatVoice.cancel() }
    internal fun finishNewChatDictation() = newChatVoice.finish()
    internal fun sendNewChatDictation() = newChatVoice.finish(sendAfter = true)
    internal fun retryNewChatDictation() = newChatVoice.retry()
    private fun restoreMessageEdit(id: String?) {
        val current = state.value
        val edit = id?.let { saved.messageEdits[it] }?.let {
            MessageEditState(UUID.randomUUID().toString(), current.historyThreadOwner(), it.turnId, it.messageId,
                original = null, text = it.text, visible = false, issue = when (it.recovery) {
                    "uncertain" -> MessageEditIssue.Uncertain
                    "resend" -> MessageEditIssue.Resend
                    else -> null
                })
        }
        mutable.value = current.copy(messageEdit = edit)
    }

    private fun sentMessage(current: ScreenState, turnId: String, messageId: String): Message? =
        turnEvents(current, turnId).firstNotNullOfOrNull { it.message?.takeIf { message -> message.id == messageId } }
            ?: current.history?.turns?.firstOrNull { it.id == turnId }?.messages?.firstOrNull { it.id == messageId }

    internal fun openMessageEdit(owner: HistoryThreadOwner, turnId: String, message: Message) {
        val current = state.value
        if (!visible || !canChangeServer() || current.historyThreadOwner() != owner || messageEditJob?.isActive == true) return
        val source = sentMessage(current, turnId, message.id) ?: return
        if (source != message || !current.canEditSentMessage(turnId, source)) return
        val edit = current.messageEdit?.copy(original = source.text, visible = true) ?: MessageEditState(
            UUID.randomUUID().toString(), owner, turnId, message.id, source.text, source.text)
        mutable.value = current.copy(messageEdit = edit)
        checkMessageEdit(edit.contextId)
    }

    internal fun resumeMessageEdit(contextId: String) {
        val edit = activeMessageEdit(contextId) ?: return
        if (!visible || !canChangeServer()) return
        mutable.value = state.value.copy(messageEdit = edit.copy(visible = true))
        if (!edit.recovery) checkMessageEdit(contextId)
    }

    private fun activeMessageEdit(contextId: String): MessageEditState? = state.value.let { current ->
        current.messageEdit?.takeIf { it.contextId == contextId && it.owner == current.historyThreadOwner() }
    }

    internal fun closeMessageEdit(contextId: String) {
        val edit = activeMessageEdit(contextId) ?: return
        if (edit.saving) return
        mutable.value = state.value.copy(messageEdit = edit.takeIf { it.recovery || it.text != it.original }?.copy(visible = false))
    }

    internal fun discardMessageEdit(contextId: String) {
        val edit = activeMessageEdit(contextId) ?: return
        val id = edit.owner.threadId ?: return
        if (edit.saving || !edit.recovery && edit.text == edit.original) return
        saved = saved.copy(messageEdits = saved.messageEdits - id)
        mutable.value = state.value.copy(messageEdit = null)
        scheduleSave()
    }

    internal fun messageEditText(contextId: String, text: String) {
        val edit = activeMessageEdit(contextId) ?: return
        if (!edit.visible || edit.saving || edit.recovery || text.codePointCount(0, text.length) > 16_000) return
        mutable.value = state.value.copy(messageEdit = edit.copy(text = text))
        val id = edit.owner.threadId ?: return
        val record = saved.messageEdits[id]?.takeIf { it.recovery == null && it.messageId == edit.messageId && it.turnId == edit.turnId }
            ?: return
        saved = saved.copy(messageEdits = saved.messageEdits + (id to record.copy(text = text)))
        scheduleSave()
    }

    internal fun checkMessageEdit(contextId: String) {
        val edit = activeMessageEdit(contextId) ?: return
        val id = edit.owner.threadId ?: return
        if (!visible || !canChangeServer() || !edit.visible || edit.loading || edit.saving || messageEditJob?.isActive == true) return
        if (edit.recovery) {
            invalidateEditedHistory(id)
            return
        }
        val selection = selectionGeneration
        mutable.value = state.value.copy(messageEdit = edit.copy(preview = null, loading = true, issue = null))
        val job = scope.launch(start = CoroutineStart.LAZY) {
            try {
                val preview = authorized {
                    if (selection != selectionGeneration || activeMessageEdit(contextId)?.visible != true) throw CancellationException()
                    messageEditPreview(it, id, edit.turnId, edit.messageId)
                }
                require(preview.revision.length in 1..128 && preview.revision.isNotBlank() && preview.laterTurnCount >= 0)
                activeMessageEdit(contextId)?.let { latest ->
                    if (selection == selectionGeneration) mutable.value = state.value.copy(messageEdit = latest.copy(preview = preview))
                }
            } catch (error: Exception) {
                if (error is CancellationException) throw error
                if (selection == selectionGeneration && activeMessageEdit(contextId) != null) {
                    if (error is ApiFailure && error.status == 401) clearPrivate(error.message)
                    else activeMessageEdit(contextId)?.let { latest ->
                        mutable.value = state.value.copy(messageEdit = latest.copy(issue = MessageEditIssue.PreviewUnavailable),
                            composerCompatibilityIssue = desktopCompatibilityIssue(error) ?: state.value.composerCompatibilityIssue)
                    }
                }
            } finally {
                activeMessageEdit(contextId)?.let { latest ->
                    mutable.value = state.value.copy(messageEdit = latest.copy(loading = false))
                }
            }
        }
        messageEditJob = job
        job.start()
    }

    internal fun canSaveMessageEdit(contextId: String): Boolean {
        val edit = activeMessageEdit(contextId) ?: return false
        val current = state.value
        val source = sentMessage(current, edit.turnId, edit.messageId) ?: return false
        return visible && canChangeServer() && current.canEditSentMessage(edit.turnId, source)
    }

    internal fun saveMessageEdit(contextId: String) {
        val edit = activeMessageEdit(contextId) ?: return
        val id = edit.owner.threadId ?: return
        val preview = edit.preview ?: return
        if (!edit.visible || !edit.canSave || !canSaveMessageEdit(contextId) || messageEditJob?.isActive == true) return
        if (id !in saved.messageEdits && saved.messageEdits.size >= 8) {
            mutable.value = state.value.copy(messageEdit = edit.copy(issue = MessageEditIssue.Storage))
            return
        }
        val request = MessageEditRequest(UUID.randomUUID().toString(), edit.turnId, edit.messageId, preview.revision, edit.text)
        val fence = SavedMessageEdit(edit.turnId, edit.messageId, edit.text, "uncertain")
        val epoch = accountGeneration
        val selection = selectionGeneration
        saved = saved.copy(messageEdits = saved.messageEdits + (id to fence))
        mutable.value = state.value.copy(messageEdit = edit.copy(saving = true, issue = null))
        val job = scope.launch(start = CoroutineStart.LAZY) {
            var dispatched = false
            fun ownsFence() = epoch == accountGeneration && saved.messageEdits[id] == fence
            fun settle(issue: MessageEditIssue?, recovery: String? = null) {
                if (!ownsFence()) return
                saved = saved.copy(messageEdits = if (issue == null) saved.messageEdits - id
                    else saved.messageEdits + (id to fence.copy(recovery = recovery)))
                val current = state.value
                val displayed = current.messageEdit
                if (current.selectedId == id && displayed?.turnId == edit.turnId && displayed.messageId == edit.messageId) {
                    mutable.value = current.copy(messageEdit = issue?.let {
                        displayed.copy(saving = false, preview = null, issue = it)
                    })
                }
                if (issue == null || recovery != null) invalidateEditedHistory(id)
                scheduleSave()
            }
            try {
                persist()
                if (!ownsFence()) return@launch
                val result = authorized {
                    if (dispatched || !ownsFence() || selection != selectionGeneration || !canSaveMessageEdit(contextId)) throw CancellationException()
                    dispatched = true
                    editMessage(it, id, request)
                }
                require(result.operationId == request.operationId && result.action == "edit_message" && result.status in setOf("accepted", "uncertain"))
                if (result.status == "accepted") settle(null) else settle(MessageEditIssue.Uncertain, "uncertain")
            } catch (error: Exception) {
                if (!ownsFence()) return@launch
                if (!dispatched) settle(if (error is CancellationException) MessageEditIssue.Refused else MessageEditIssue.Storage)
                else if (error is ApiFailure && error.status == 401) clearPrivate(error.message)
                else when (messageEditWriteIssue(error)) {
                    MessageEditIssue.Resend -> settle(MessageEditIssue.Resend, "resend")
                    MessageEditIssue.Refused -> settle(MessageEditIssue.Refused)
                    else -> settle(MessageEditIssue.Uncertain, "uncertain")
                }
                if (error is CancellationException) throw error
                desktopCompatibilityIssue(error)?.takeIf { epoch == accountGeneration && state.value.selectedId == id }?.let {
                    mutable.value = state.value.copy(composerCompatibilityIssue = it)
                }
            }
        }
        messageEditJob = job
        job.start()
    }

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

    fun branchFromMessage(turnId: String, message: Message) {
        val snapshot = state.value; val id = snapshot.selectedId ?: return
        if (!canBranchMessage(snapshot, turnId, message) || branchJob?.isActive == true) return
        val pending = saved.pendingBranch ?: PendingBranch(id, BranchRequest(UUID.randomUUID().toString(), turnId, message.id))
        if (pending.sourceId != id || pending.request.turnId != turnId || pending.request.messageId != message.id) {
            mutable.value = mutable.value.copy(branch = BranchState(pending, uncertain = true)); return
        }
        saved = saved.copy(pendingBranch = pending); runBranch(pending)
    }
    fun retryBranch() { saved.pendingBranch?.let { if (branchJob?.isActive != true) runBranch(it) } }
    fun dismissBranch(forget: Boolean = false) {
        if (branchJob?.isActive == true) return
        if (forget) { saved = saved.copy(pendingBranch = null); scheduleSave() }
        mutable.value = mutable.value.copy(branch = null)
    }
    fun openCreatedBranch() {
        val branch = state.value.branch ?: return
        branch.created?.let { openBranch(branch.pending.sourceId, it) }
    }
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
    private fun runBranch(pending: PendingBranch) {
        if (branchJob?.isActive == true) return
        val generation = accountGeneration; val origin = state.value.selectedId
        mutable.value = mutable.value.copy(branch = BranchState(pending, busy = true))
        branchJob = scope.launch {
            try {
                persist()
                val result = authorized { this.branch(it, pending.sourceId, pending.request) }
                if (generation != accountGeneration || saved.session == null) return@launch
                require(result.operationId == pending.request.operationId && result.action == "branch")
                if (result.status != "accepted") { mutable.value = mutable.value.copy(branch = BranchState(pending, uncertain = true)); return@launch }
                val chat = requireNotNull(result.thread)
                require(chat.id != pending.sourceId)
                val catalog = (saved.catalog ?: ChatPage(1, emptyList(), emptyList(), revision = "branch", observedAt = now(), activityCoverage = "observed")).let { it.copy(recent = listOf(chat) + it.recent.filterNot { row -> row.id == chat.id }) }
                saved = saved.copy(pendingBranch = null, catalog = catalog)
                mutable.value = mutable.value.copy(catalog = catalog)
                if (state.value.selectedId == origin) openBranch(pending.sourceId, chat)
                else mutable.value = mutable.value.copy(branch = BranchState(pending, created = chat))
                persist()
            } catch (error: Exception) {
                if (error is CancellationException) throw error
                if (generation != accountGeneration || saved.session == null) return@launch
                val uncertain = error !is ApiFailure || error.status == 0 || error.status >= 500 || error.code == "source_changed"
                if (!uncertain) { saved = saved.copy(pendingBranch = null); scheduleSave() }
                mutable.value = mutable.value.copy(branch = BranchState(pending, error = error.message, uncertain = uncertain))
            }
        }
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
        mutable.value = previous.copy(activity = next.page, activityBusy = next.busy, activityCurrent = next.current,
            activityError = next.error, activityCompatibilityIssue = next.compatibilityIssue, activityDetailTarget = next.detailTarget,
            backgroundReadErrors = previous.backgroundReadErrorsWith(ConversationReadArea.Activity, next.error.takeIf { next.backgroundRetry }),
            activityDetail = next.detail, activityDetailBusy = next.detailBusy, activityDetailCurrent = next.detailCurrent, activityDetailError = next.detailError)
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

    fun retryTurn(turnId: String) {
        val current = state.value
        val progress = current.activityProgressUi()
        if (progress.failure?.turnId != turnId || !progress.failure.canRetry ||
            progress.retry?.let { it.busy || it.locked } == true || current.continuingInterruptedTurn) return
        submitTurnRetry(current, turnId, continuingInterrupted = false)
    }

    internal fun continueInterruptedTurn(owner: HistoryThreadOwner, turnId: String): Boolean {
        val current = state.value
        val continuation = current.composerUi().continueAction ?: return false
        if (!visible || !canChangeServer() || continuation.owner != owner || continuation.turnId != turnId || !continuation.enabled) return false
        submitTurnRetry(current, turnId, continuingInterrupted = true)
        return true
    }

    private fun submitTurnRetry(current: ScreenState, turnId: String, continuingInterrupted: Boolean) {
        val id = current.selectedId ?: return
        val epoch = accountGeneration
        val generation = selectionGeneration
        val attempt = TurnRetryState(id, turnId, busy = true, continuingInterrupted = continuingInterrupted)
        mutable.value = current.copy(turnRetry = attempt)
        scope.launch {
            fun stillSelected() = epoch == accountGeneration && generation == selectionGeneration && state.value.selectedId == id
            fun ownsAttempt() = epoch == accountGeneration && state.value.turnRetry === attempt
            try {
                if (!stillSelected()) {
                    if (ownsAttempt()) mutable.value = mutable.value.copy(turnRetry = null)
                    return@launch
                }
                val result = authorized {
                    if (continuingInterrupted) {
                        if (!visible || !canChangeServer() || !stillSelected() || state.value.composerUi().continueAction?.turnId != turnId) {
                            throw CancellationException("Continuation target changed.")
                        }
                        this.continueInterruptedTurn(it, id, turnId)
                    } else this.retryTurn(it, id, turnId)
                }
                require(result.action == "retry_turn" && result.status in setOf("accepted", "uncertain"))
                if (ownsAttempt()) mutable.value = mutable.value.copy(turnRetry =
                    attempt.copy(busy = false, locked = true, uncertain = result.status == "uncertain"))
            } catch (error: Exception) {
                if (error is CancellationException) {
                    if (continuingInterrupted && ownsAttempt()) mutable.value = mutable.value.copy(turnRetry = null)
                    throw error
                }
                if (ownsAttempt()) {
                    val latest = state.value
                    val issue = if (continuingInterrupted && stillSelected()) desktopCompatibilityIssue(error) else null
                    mutable.value = latest.copy(turnRetry = attempt.copy(busy = false, failed = issue == null),
                        composerCompatibilityIssue = issue ?: latest.composerCompatibilityIssue)
                }
            } finally {
                if (stillSelected()) observations.refresh()
            }
        }
    }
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
        else loadTimeline(target.turnId, older = target.cursor != null, reset = false, explicit = explicit)
    }
    private fun loadTimeline(turnId: String, older: Boolean, reset: Boolean, explicit: Boolean) = timeline.loadTimeline(turnId, older, reset, explicit)
    fun loadHistoryGroup(turnId: String, group: HistoryGroup, older: Boolean = false, retry: Boolean = false) = timeline.loadHistoryGroup(turnId, group, older, retry)
    fun openActivityDetail(turnId: String, itemId: String) = observations.openDetail(turnId, itemId)
    fun retryActivityDetail() = observations.retryDetail()
    fun closeActivityDetail() = observations.closeDetail()
    fun networkAvailable() { if (visible) { closeSubagents(); closeActivityDetail(); selectionGeneration++; status.clear(); observations.stop(); foreground() } }
    private fun rememberSelectedChat(page: ChatPage) {
        val summary = (page.priority + page.recent).find { it.id == state.value.selectedId } ?: return
        saved = saved.copy(selectedChatSummary = summary)
        mutable.value = mutable.value.copy(selectedChatSummary = summary)
    }
    private suspend fun refreshList(reset: Boolean) {
        val epoch = accountGeneration; val current = saved.catalog
        mutable.value = mutable.value.copy(listBusy = true)
        try {
            val response = authorized { this.chats(it, revision = current?.revision) }
            if (epoch != accountGeneration) return
            if (!response.notModified) {
                val next = response.body!!; saved = saved.copy(catalog = next)
                val visiblePage = state.value.catalog
                val displayed = if (reset || visiblePage == null || visiblePage.recent.size <= 10) next else {
                    val priority = next.priority.map { it.id }.toSet()
                    next.copy(recent = (next.recent + visiblePage.recent).distinctBy { it.id }.filter { it.id !in priority }, nextCursor = visiblePage.nextCursor)
                }
                val previousPhase = mutable.value.selectedChat?.phase
                mutable.value = mutable.value.copy(catalog = displayed)
                rememberSelectedChat(displayed)
                if (previousPhase != null && previousPhase != mutable.value.selectedChat?.phase) loadComposer()
            } else if (reset) mutable.value = mutable.value.copy(catalog = current)
            val retryLocalSave = state.value.historyError == LOCAL_STATE_SAVE_ERROR || state.value.listError == LOCAL_STATE_SAVE_ERROR
            mutable.value = mutable.value.copy(listBusy = false, catalogCurrent = true, listError = null,
                backgroundReadErrors = state.value.backgroundReadErrorsWith(ConversationReadArea.Catalog, null))
            if (!response.notModified || retryLocalSave) persistReadSnapshot()
        } catch (error: Exception) { failure(error, false, background = true); throw error }
    }
    fun select(id: String?) {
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
        downloadSelection++
        chatNames.selectionChanged()
        cancelRecordedDictation()
        stopTimelines()
        agents.clear()
        observations.clearDetails(); observations.stop(); clearMessageMedia()
        selectionGeneration++; status.clear(); queueState.stopObservation(); readScheduler.stop(); rootHistory.stop(); composerJob?.cancel()
        saved = saved.copy(selectedId = id, selectedChatSummary = summary, selectedSubagent = subagent, parentChats = parents)
        val history = restoredHistory ?: saved.snapshots[id]?.page
        val retainedTimelines = navigationWindows.takeTimelines(id) ?: restoredTimelines(id)
        mutable.value = mutable.value.copy(selectedId = id, history = history, retainedHistory = history != null, draft = saved.drafts[id].orEmpty(), historyError = null, olderError = null, freshness = "Saved snapshot", historyBusy = false, olderBusy = false,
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
    private suspend fun refreshHistory(reset: Boolean) = rootHistory.refresh(reset)
    fun older() = rootHistory.earlier()
    fun moreChats() {
        if (listPageJob?.isActive == true || state.value.listBusy) return
        val current = state.value.catalog ?: return; val cursor = current.nextCursor ?: return
        val epoch = accountGeneration
        listPageJob = scope.launch {
            mutable.value = mutable.value.copy(listBusy = true)
            try {
                val next = authorized { this.chats(it, cursor) }.body!!
                if (epoch != accountGeneration) return@launch
                val priorityIds = next.priority.map { it.id }.toSet()
                mutable.value = mutable.value.copy(catalog = next.copy(recent = (current.recent + next.recent).distinctBy { it.id }.filter { it.id !in priorityIds }), listBusy = false, listError = null,
                    backgroundReadErrors = state.value.backgroundReadErrorsWith(ConversationReadArea.Catalog, null))
            } catch (error: Exception) { if (epoch == accountGeneration) failure(error, false) }
        }
    }
    private class ComposerPredictionObserver(val owner: HistoryThreadOwner, val scope: CoroutineScope, var selection: Int) {
        private var previousActivity: ComposerPredictionActivity? = null
        var automaticTurnId: String? = null
            private set
        var handledTurnId: String? = null
        var request: ComposerPredictionRequest? = null

        fun reset(selection: Int) {
            this.selection = selection
            previousActivity = null
            automaticTurnId = null
            handledTurnId = null
        }

        fun observe(activity: ComposerPredictionActivity) {
            val previous = previousActivity
            if (activity == previous) return
            previousActivity = activity
            // The first current activity is the opening baseline. A turn can finish between two polls.
            automaticTurnId = activity.turnId.takeIf {
                activity.phase == "idle" && previous != null &&
                    (previous.turnId != activity.turnId || previous.phase == "running" || previous.phase == "waiting")
            }
        }
    }

    private enum class ComposerPredictionOrigin {
        ObservedTurn, CompletionPush, Manual;

        val allowsUnloaded get() = this != ObservedTurn
    }

    private class ComposerPredictionRequest(val target: ComposerPredictionTarget, val origin: ComposerPredictionOrigin) {
        var showStatus = origin == ComposerPredictionOrigin.Manual
        var job: Job? = null
    }

    internal suspend fun observeComposerPredictions(owner: HistoryThreadOwner) = coroutineScope {
        if (owner.threadId == null || state.value.historyThreadOwner() != owner) return@coroutineScope
        composerPredictionObserver?.let(::clearComposerPrediction)
        val observer = ComposerPredictionObserver(owner, this, selectionGeneration)
        composerPredictionObserver = observer
        try {
            state.collect { current ->
                if (composerPredictionObserver !== observer) return@collect
                if (observer.selection != selectionGeneration) {
                    clearComposerPrediction(observer)
                    observer.reset(selectionGeneration)
                }
                if (!visible || !canChangeServer() || current.historyThreadOwner() != owner) {
                    clearComposerPrediction(observer)
                    return@collect
                }
                val panel = current.composerPredictionPanel
                val request = observer.request
                if (panel != null && !canShowComposerPrediction(observer, panel.target, manual = true) ||
                    request != null && !canShowComposerPrediction(observer, request.target, request.origin.allowsUnloaded)) {
                    clearComposerPrediction(observer)
                }
                current.currentComposerPredictionActivity()?.let {
                    observer.observe(ComposerPredictionActivity(it.turnId, it.phase))
                }
                if (offerCompletionPushPrediction(observer, current)) return@collect
                val target = current.composerPredictionTarget() ?: return@collect
                if (observer.automaticTurnId == target.turnId && observer.handledTurnId != target.turnId) {
                    startComposerPrediction(observer, target, ComposerPredictionOrigin.ObservedTurn)
                }
            }
        } finally {
            if (composerPredictionObserver === observer) {
                clearComposerPrediction(observer)
                if (state.value.historyThreadOwner() == owner) mutable.update { it.copy(pendingPushPrediction = null) }
                composerPredictionObserver = null
            }
        }
    }

    private fun offerCompletionPushPrediction(observer: ComposerPredictionObserver, current: ScreenState): Boolean {
        val pending = current.pendingPushPrediction ?: return false
        if (now() >= pending.expiresAt || current.draft.isNotEmpty()) {
            mutable.update { it.copy(pendingPushPrediction = null) }
            return false
        }
        val target = current.composerPredictionTarget(manual = true) ?: return false
        val threadId = target.owner.threadId ?: return false
        if (!isCompletionPushEvent(pending.eventId, threadId, target.turnId)) return false
        mutable.update { it.copy(pendingPushPrediction = null) }
        if (observer.handledTurnId != target.turnId) startComposerPrediction(observer, target, ComposerPredictionOrigin.CompletionPush)
        return true
    }

    private fun canShowComposerPrediction(observer: ComposerPredictionObserver, target: ComposerPredictionTarget, manual: Boolean): Boolean {
        val threadId = target.owner.threadId ?: return false
        return composerPredictionObserver === observer && observer.owner == target.owner && observer.selection == selectionGeneration &&
            visible && canChangeServer() && !commands.isPending(threadId) && state.value.composerPredictionTarget(manual) == target
    }

    private fun clearComposerPrediction(observer: ComposerPredictionObserver) {
        val request = observer.request
        observer.request = null
        request?.job?.cancel()
        if (state.value.composerPredictionPanel != null) {
            mutable.value = state.value.copy(composerPredictionPanel = null)
        }
    }

    internal fun requestComposerPrediction(target: ComposerPredictionTarget) {
        val observer = composerPredictionObserver ?: return
        startComposerPrediction(observer, target, ComposerPredictionOrigin.Manual)
    }

    internal fun dismissComposerPrediction(target: ComposerPredictionTarget) {
        val observer = composerPredictionObserver ?: return
        if (!canShowComposerPrediction(observer, target, manual = true)) return
        observer.handledTurnId = target.turnId
        mutable.update { it.copy(pendingPushPrediction = null) }
        clearComposerPrediction(observer)
    }

    internal fun dismissComposerPrediction(prediction: ComposerPredictionOffer) {
        val panel = state.value.composerPredictionPanel as? ComposerPredictionPanelState.Offered
        if (panel?.prediction === prediction) dismissComposerPrediction(prediction.target)
    }

    private fun startComposerPrediction(observer: ComposerPredictionObserver, target: ComposerPredictionTarget, origin: ComposerPredictionOrigin) {
        val threadId = target.owner.threadId ?: return
        if (!canShowComposerPrediction(observer, target, origin.allowsUnloaded)) return
        observer.handledTurnId = target.turnId
        val showStatus = origin == ComposerPredictionOrigin.Manual

        val pending = observer.request
        if (pending?.target == target) {
            if (showStatus && !pending.showStatus) {
                pending.showStatus = true
                mutable.value = state.value.copy(composerPredictionPanel = ComposerPredictionPanelState.Loading(target))
            }
            return
        }
        val visibleOffer = state.value.composerPredictionPanel as? ComposerPredictionPanelState.Offered
        if (visibleOffer?.target == target) return
        clearComposerPrediction(observer)

        val request = ComposerPredictionRequest(target, origin)
        val account = accountGeneration
        observer.request = request
        if (showStatus) mutable.value = state.value.copy(composerPredictionPanel = ComposerPredictionPanelState.Loading(target))
        fun ownsRequest() = observer.request === request && canShowComposerPrediction(observer, target, origin.allowsUnloaded)
        val job = observer.scope.launch(start = CoroutineStart.LAZY) {
            try {
                val result = try {
                    authorized { token ->
                        if (!ownsRequest()) throw CancellationException("Composer prediction target changed.")
                        composerPrediction(token, threadId, target.turnId, manual = origin.allowsUnloaded)
                    }
                } catch (cancelled: CancellationException) {
                    throw cancelled
                } catch (error: Exception) {
                    if (error is ApiFailure && error.status == 401) scope.launch {
                        if (account == accountGeneration) clearPrivate(error.message)
                    }
                    null
                }
                currentCoroutineContext().ensureActive()
                if (!ownsRequest()) return@launch
                val text = result?.takeIf { it.turnId == target.turnId }?.text
                    ?.takeIf { it.isNotBlank() && it.length <= 480 && it.none(Char::isISOControl) }
                val panel = when {
                    text != null -> ComposerPredictionPanelState.Offered(
                        ComposerPredictionOffer(target, text, result?.settings?.takeIf { it.isValid() }),
                    )
                    request.showStatus -> ComposerPredictionPanelState.Unavailable(target)
                    else -> null
                }
                mutable.value = state.value.copy(composerPredictionPanel = panel)
            } finally {
                if (observer.request === request) {
                    observer.request = null
                    if (state.value.composerPredictionPanel == ComposerPredictionPanelState.Loading(target)) {
                        mutable.value = state.value.copy(composerPredictionPanel = null)
                    }
                }
            }
        }
        request.job = job
        job.start()
    }

    internal fun acceptComposerPrediction(prediction: ComposerPredictionOffer, text: String): Boolean {
        val observer = composerPredictionObserver ?: return false
        val panel = state.value.composerPredictionPanel as? ComposerPredictionPanelState.Offered
        if (panel?.prediction !== prediction || !canShowComposerPrediction(observer, prediction.target, manual = true)) return false
        clearComposerPrediction(observer)
        draft(text)
        return true
    }

    internal fun sendComposerPrediction(prediction: ComposerPredictionOffer): Boolean {
        val observer = composerPredictionObserver ?: return false
        if (!state.value.canSendComposerPrediction(prediction) ||
            !canShowComposerPrediction(observer, prediction.target, manual = true) ||
            !commands.submitPrediction(prediction)) return false
        clearComposerPrediction(observer)
        return true
    }

    fun draft(value: String) {
        val current = state.value; val id = current.selectedId ?: return
        if (current.isSubagent || current.queueEdit != null || commands.isPending(id)) return
        if (current.goalEditor != null) { goals.editDraft(value); return }
        if (value.isNotEmpty()) current.composerPredictionTarget(manual = true)?.let(::dismissComposerPrediction)
        saved = saved.copy(drafts = saved.drafts + (id to value.take(16_000)))
        mutable.update { it.copy(draft = value.take(16_000), pendingPushPrediction = if (value.isEmpty()) it.pendingPushPrediction else null) }
        scheduleSave()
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

    fun composerError(message: String?) {
        desktopHandoffError = null
        mutable.value = mutable.value.copy(composerError = message, composerErrorIsLoad = false, composerHandoffWaiting = false)
    }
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
        composerLoadError = null
        desktopHandoffError = null
        nextDesktopComposerReadAt = 0
        questions.select(id)
        queueState.select()
        mutable.value = mutable.value.copy(questionDictatingId = null, questionDictationPreview = "", questionDictationError = null)
        val selection = saved.composerSelections[id] ?: ComposerSelection()
        mutable.value = mutable.value.copy(composer = null, composerBusy = false, composerErrorIsLoad = false, composerHandoffWaiting = false,
            composerError = commands.recoveryMessage(id), composerCompatibilityIssue = null,
            selectedModel = selection.model, selectedEffort = selection.effort, selectedMode = selection.mode, selectedPluginIds = selection.pluginIds, selectedPermission = selection.permission,
            attachments = visibleAttachments(id), settingsBusy = settingsJobs[id]?.isActive == true, dictating = false, dictationPreview = "")
        commands.select(); uploads.select()
    }
    fun refreshComposer() = loadComposer(background = false)
    internal fun questionConversationVisible(threadId: String, visible: Boolean) = questions.conversationVisible(threadId, visible)
    /** Explicit editing/settings interaction, separate from background observation. */
    fun connectComposer() = loadComposer(ComposerConnect.Settings)
    internal fun connectDesktopHandoff() {
        val current = state.value
        if (current.session?.capabilities?.sessionConnect != true || !current.composer.offersDesktopHandoff || current.isSubagent || current.queueEdit != null ||
            current.goalEditor != null || current.recordedDictation != null || current.sending ||
            current.pendingSend || current.pendingStop || current.commandUncertain || current.queueMutating || current.pendingQueueMutation) return
        loadComposer(ComposerConnect.DesktopHandoff)
    }
    private fun invalidateOwnerReads() {
        goals.invalidateOwnership()
        questions.stopObservation()
        questions.startPolling()
    }

    private fun invalidateOnComposerModeChange(options: ComposerOptions) {
        val previous = state.value.composer ?: return
        if (previous.queueOnly != options.queueOnly) invalidateOwnerReads()
    }

    private enum class ComposerConnect { Settings, DesktopHandoff }

    private fun loadComposer(connection: ComposerConnect? = null, resetRetry: Boolean = true, background: Boolean = connection == null) {
        val id = state.value.selectedId ?: return
        if (settingsJobs[id]?.isActive == true || composerConnectJob?.isActive == true) return
        if (resetRetry) composerRetry.reset()
        composerJob?.cancel()
        if (state.value.isSubagent) { mutable.value = mutable.value.copy(composer = ComposerOptions(unavailableReason = SUBAGENT_READ_ONLY), composerBusy = false); return }
        if (saved.session?.capabilities?.composer != true) { mutable.value = mutable.value.copy(composer = null, composerBusy = false); return }
        val generation = selectionGeneration; val epoch = accountGeneration
        val reconnect = connection != null && saved.session?.capabilities?.sessionConnect == true
        val requestedHandoff = reconnect && connection == ComposerConnect.DesktopHandoff
        val job = scope.launch(start = CoroutineStart.LAZY) {
            mutable.value = mutable.value.copy(composerBusy = true)
            var acquiringWriter = requestedHandoff
            try {
                if (acquiringWriter) authorized { connectDesktopHandoff(it, id) }
                else if (reconnect) authorized { connectSession(it, id) }
                acquiringWriter = false
                if (generation != selectionGeneration || epoch != accountGeneration || state.value.selectedId != id) return@launch
                if (reconnect) invalidateOwnerReads()
                val options = authorized { this.composer(it, id) }
                if (generation != selectionGeneration || epoch != accountGeneration || state.value.selectedId != id) return@launch
                val previous = state.value.composer
                val modeChanged = previous != null && previous.queueOnly != options.queueOnly
                if (!reconnect) invalidateOnComposerModeChange(options)
                val old = saved.composerSelections[id]
                val model = old?.model?.takeIf { value -> options.models.any { it.id == value } } ?: options.selectedModel
                val modelOption = options.models.find { it.id == model }
                val effort = old?.effort?.takeIf { it in modelOption?.efforts.orEmpty() } ?: options.selectedEffort?.takeIf { it in modelOption?.efforts.orEmpty() } ?: modelOption?.defaultEffort
                val mode = old?.mode?.takeIf { value -> options.modes.any { it.id == value } } ?: options.selectedMode
                val plugins = old?.pluginIds.orEmpty().filter { value -> !options.pluginsAvailable || options.plugins.any { it.id == value } }.distinct().take(MAX_COMPOSER_PLUGINS)
                val selected = when {
                    state.value.queueEdit != null -> currentSelection()
                    options.queueOnly -> (old ?: ComposerSelection()).copy(pluginIds = plugins)
                    else -> ComposerSelection(model, effort, mode, plugins, old?.permission)
                }
                if (old != selected) saved = saved.copy(composerSelections = saved.composerSelections + (id to selected))
                val error = if (requestedHandoff && options.queueOnly) {
                    (options.unavailableReason ?: "Desktop still owns this chat. Refresh its settings before trying again.")
                        .also { desktopHandoffError = it }
                } else state.value.composerError.takeUnless { it == composerLoadError || !options.queueOnly && it == desktopHandoffError }
                if (!options.queueOnly) desktopHandoffError = null
                val handoffErrorVisible = error != null && error == desktopHandoffError
                val handoffWaiting = handoffErrorVisible && (state.value.composerHandoffWaiting || requestedHandoff && options.queueOnly)
                mutable.value = mutable.value.copy(composer = options, composerBusy = false, composerErrorIsLoad = handoffErrorVisible, composerHandoffWaiting = handoffWaiting,
                    composerError = error, composerCompatibilityIssue = null, selectedModel = selected.model, selectedEffort = selected.effort, selectedMode = selected.mode,
                    backgroundReadErrors = state.value.backgroundReadErrorsWith(ConversationReadArea.Composer, null),
                    selectedPluginIds = selected.pluginIds, selectedPermission = selected.permission, attachments = visibleAttachments(id))
                if (modeChanged || reconnect && !options.queueOnly) queueState.refreshOwnership()
                composerLoadError = null
                nextDesktopComposerReadAt = now() + DESKTOP_COMPOSER_RECHECK_MS
                composerRetry.reset()
                if (old != selected) persist()
            } catch (error: Exception) {
                if (error is CancellationException) throw error
                if (epoch != accountGeneration || generation != selectionGeneration) return@launch
                if (error is ApiFailure && error.status == 401) clearPrivate(error.message)
                else {
                    val message = error.message ?: "Composer options could not be loaded."
                    if (acquiringWriter) {
                        desktopHandoffError = message
                        composerLoadError = null
                        nextDesktopComposerReadAt = now() + DESKTOP_COMPOSER_RECHECK_MS
                    } else {
                        composerRetry.failed(error, now())
                        composerLoadError = message
                    }
                    val current = state.value
                    val options = if (requestedHandoff) current.composer?.copy(canAttemptDesktopHandoff = false) else current.composer
                    val commandPending = commands.isPending(id)
                    val handoffWaiting = if (commandPending) current.composerHandoffWaiting else acquiringWriter && (error as? ApiFailure)?.code == "desktop_handoff_waiting"
                    mutable.value = current.copy(composer = options, composerBusy = false, composerErrorIsLoad = !commandPending,
                        composerError = if (commandPending) current.composerError else message, composerHandoffWaiting = handoffWaiting,
                        backgroundReadErrors = current.backgroundReadErrorsWith(ConversationReadArea.Composer,
                            message.takeIf { background && !commandPending && error.isTransientReadFailure() }),
                        composerCompatibilityIssue = desktopCompatibilityIssue(error) ?: current.composerCompatibilityIssue)
                }
            }
        }
        composerJob = job
        composerConnectJob = job.takeIf { reconnect }
        job.start()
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
    private fun selection(value: ComposerSelection) {
        val id = state.value.selectedId ?: return; if (state.value.settingsBusy || state.value.isSubagent || state.value.queueEdit != null || commands.isPending(id)) return
        saved = saved.copy(composerSelections = saved.composerSelections + (id to value))
        mutable.value = mutable.value.copy(selectedModel = value.model, selectedEffort = value.effort, selectedMode = value.mode, selectedPluginIds = value.pluginIds, selectedPermission = value.permission, composerError = null, composerErrorIsLoad = false)
        scheduleSave()
    }
    private fun currentSelection() = ComposerSelection(state.value.selectedModel, state.value.selectedEffort, state.value.selectedMode, state.value.selectedPluginIds, state.value.selectedPermission)
    fun permission(value: String?) {
        if (state.value.recordedDictation != null || state.value.composer?.queueOnly == true) return
        val observed = state.value.composer?.permissions
        if (value != null && (observed?.known != true || !observed.canSelect || value !in PERMISSION_PRESETS || value !in observed.available)) return
        selection(currentSelection().copy(permission = value?.takeUnless { it == observed?.current }))
    }
    fun model(id: String) { val model = state.value.composer?.takeUnless { it.queueOnly }?.models?.find { it.id == id } ?: return; selection(currentSelection().copy(model = id, effort = model.defaultEffort)) }
    fun effort(value: String) { if (value in state.value.composer?.takeUnless { it.queueOnly }?.models?.find { it.id == state.value.selectedModel }?.efforts.orEmpty()) selection(currentSelection().copy(effort = value)) }
    fun changeSpeed(tier: String?) {
        val current = state.value
        val id = current.selectedId ?: return
        val options = current.composer?.takeUnless { it.queueOnly } ?: return
        val observed = options.speed?.takeIf { it.known } ?: return
        val model = options.models.find { it.id == current.selectedModel } ?: return
        val ownerModel = options.selectedModel ?: return
        if (current.isSubagent || current.queueEdit != null || current.recordedDictation != null || current.sending || current.pendingSend || current.pendingStop || current.commandUncertain || current.settingsBusy || settingsJobs[id]?.isActive == true || !options.canSend || observed.selectedTier == "flex") return
        if (tier != null && model.serviceTiers.none { it.id == tier }) return
        if (current.selectedEffort !in model.efforts && !(current.selectedEffort == null && model.efforts.isEmpty())) return
        val normalizedTier = observed.selectedTier.takeUnless { it == "default" }
        if (tier == normalizedTier && model.id == ownerModel && current.selectedEffort == options.selectedEffort) return
        val request = ComposerSpeedChange(UUID.randomUUID().toString(), model.id, current.selectedEffort, tier,
            ComposerSpeedExpected(ownerModel, options.selectedEffort, observed.selectedTier))
        val generation = selectionGeneration; val epoch = accountGeneration
        composerJob?.cancel()
        mutable.value = current.copy(settingsBusy = true, composerBusy = false, composerError = null, composerErrorIsLoad = false,
            backgroundReadErrors = current.backgroundReadErrorsWith(ConversationReadArea.Composer, null))
        val job = scope.launch(start = CoroutineStart.LAZY) {
            try {
                val receipt = authorized { this.changeSpeed(it, id, request) }
                if (epoch != accountGeneration || generation != selectionGeneration || state.value.selectedId != id) return@launch
                require(receipt.operationId == request.operationId && receipt.action == "settings" && receipt.status == "accepted") { "The setting change could not be confirmed." }
                val refreshed = authorized { this.composer(it, id) }
                if (epoch != accountGeneration || generation != selectionGeneration || state.value.selectedId != id) return@launch
                // The new owner can be verified even when it cannot confirm the old speed change.
                invalidateOnComposerModeChange(refreshed)
                if (refreshed.queueOnly) mutable.value = mutable.value.copy(composer = refreshed)
                require(refreshed.speed?.known == true && refreshed.speed.selectedTier.takeUnless { it == "default" } == tier && refreshed.selectedModel == request.model && refreshed.selectedEffort == request.effort) { "The source setting changed again. Refresh before choosing a speed." }
                mutable.value = mutable.value.copy(composer = refreshed, composerError = null, composerErrorIsLoad = false)
                composerLoadError = null
            } catch (error: Exception) {
                if (error is CancellationException) throw error
                if (epoch != accountGeneration || generation != selectionGeneration || state.value.selectedId != id) return@launch
                if (error is ApiFailure && error.status == 401) { clearPrivate(error.message); return@launch }
                // Never replay a setting write after an ambiguous acknowledgement.
                // A new read is required before another explicit choice is allowed.
                composerLoadError = error.message ?: "The setting change could not be confirmed. Refresh settings."
                mutable.value = mutable.value.copy(composer = state.value.composer?.copy(speed = ComposerSpeed()), composerError = composerLoadError, composerErrorIsLoad = true)
            } finally {
                if (epoch == accountGeneration) {
                    settingsJobs.remove(id)
                    if (state.value.selectedId == id) {
                        mutable.value = mutable.value.copy(settingsBusy = false)
                        if (generation != selectionGeneration) loadComposer()
                    }
                }
            }
        }
        settingsJobs[id] = job
        job.start()
    }
    fun closeSessionStatus() = status.close()
    fun openSessionStatus() = status.open()
    fun refreshSessionStatus() = status.refresh()
    fun mode(id: String) { if (state.value.composer?.takeUnless { it.queueOnly }?.modes?.any { it.id == id } == true) selection(currentSelection().copy(mode = id)) }
    fun togglePlugin(id: String) {
        val current = currentSelection()
        if (id !in current.pluginIds && (state.value.composer?.pluginsAvailable != true || state.value.composer?.plugins?.none { it.id == id } != false)) return
        if (id !in current.pluginIds && current.pluginIds.size >= MAX_COMPOSER_PLUGINS) { composerError("Select up to eight plugins per message. Remove one before adding another."); return }
        selection(current.copy(pluginIds = if (id in current.pluginIds) current.pluginIds - id else current.pluginIds + id))
    }
    fun attach(source: AttachmentSource) = uploads.attach(source)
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
