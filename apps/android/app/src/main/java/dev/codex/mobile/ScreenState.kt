package dev.codex.mobile

data class ScreenState(
    val privateClearPending: Boolean = false, val privateClearBusy: Boolean = false, val remoteLogoutPending: Boolean = false,
    internal val chatRename: ChatRenameState? = null,
    val readRecoveryPending: Boolean = false,
    val branch: BranchState? = null,
    val chatCreation: ChatCreationState? = null, val createdChatId: String? = null,
    val sessionStatus: SessionStatusPage? = null, val sessionStatusReceivedNanos: Long? = null, val sessionStatusBusy: Boolean = false, val sessionStatusError: String? = null, val sessionStatusVisible: Boolean = false,
    val messageMedia: Map<MessageMediaTarget, MessageMediaState> = emptyMap(), val mediaPreview: MessageMediaTarget? = null, val mediaActive: Boolean = false,
    val ready: Boolean = false, val session: Session? = null, val serverUrl: String = "",
    val savedServers: List<String> = emptyList(), val serverSwitchBusy: Boolean = false, val serverSwitchError: String? = null,
    val serverNames: Map<String, String> = emptyMap(),
    val pairServerAlreadyActive: Boolean = false, val serverSelectionGeneration: Int = 0,
    val catalog: ChatPage? = null, val catalogCurrent: Boolean = false, val selectedId: String? = null, val history: HistoryPage? = null,
    internal val retainedHistory: Boolean = false,
    val listBusy: Boolean = false, val historyBusy: Boolean = false, val olderBusy: Boolean = false,
    val pairing: Boolean = false, val freshness: String = "Saved snapshot", val listError: String? = null,
    val historyError: String? = null, val olderError: String? = null, val pairError: String? = null, val draft: String = "",
    val keepAwake: Boolean = true, val theme: String = "dark",
    val composer: ComposerOptions? = null, val composerBusy: Boolean = false, val composerError: String? = null,
    val composerErrorIsLoad: Boolean = false, val composerHandoffWaiting: Boolean = false, val settingsBusy: Boolean = false,
    val selectedModel: String? = null, val selectedEffort: String? = null, val selectedMode: String = "default", val selectedPluginIds: List<String> = emptyList(), val selectedPermission: String? = null,
    val attachments: List<DraftAttachment> = emptyList(), val sending: Boolean = false, val pendingSend: Boolean = false, val pendingStop: Boolean = false, val commandUncertain: Boolean = false,
    internal val pendingCommand: PendingCommand? = null,
    val dictating: Boolean = false, val dictationPreview: String = "",
    val dictationServerStatuses: Map<String, DictationServerStatus> = emptyMap(),
    val dictationCapabilitiesBusy: Boolean = false, val dictationProvider: DictationProviderUiState = DictationProviderUiState(),
    val projects: ProjectPage? = null, val projectsBusy: Boolean = false, val projectsError: String? = null, val projectQuery: String = "",
    val pinnedProjects: List<Project> = emptyList(),
    val selectedProjectId: String? = null, val projectChats: ChatPage? = null, val projectChatsBusy: Boolean = false,
    val projectChatsError: String? = null, val projectChatsCurrent: Boolean = false,
    val activity: ActivityPage? = null, val activityBusy: Boolean = false, val activityError: String? = null, val activityCurrent: Boolean = false,
    val goalPage: GoalPage? = null, val goalBusy: Boolean = false, val goalError: String? = null, val goalPending: Boolean = false, val goalVisible: Boolean = false,
    val goalEditor: GoalComposerDraft? = null, val goalReplacementVisible: Boolean = false,
    val timelines: Map<String, TimelineWindow> = emptyMap(), val historyGroups: Map<String, TimelineWindow> = emptyMap(),
    val selectedChatSummary: Chat? = null,
    val questions: QuestionPage? = null, val questionsBusy: Boolean = false, val questionsCurrent: Boolean = false, val questionsError: String? = null,
    val questionDrafts: Map<String, String> = emptyMap(), val answering: Boolean = false, val pendingAnswer: Boolean = false,
    val pendingAnswerQuestionId: String? = null, val answerUncertain: Boolean = false, val answerError: String? = null,
    val skippedQuestionIds: Set<String> = emptySet(), val questionDictatingId: String? = null,
    val requestedQuestionId: String? = null, val questionAnswerReceipts: List<AcknowledgedAnswer> = emptyList(),
    val questionDictationPreview: String = "", val questionDictationError: String? = null,
    val recordedDictation: RecordedDictationState? = null,
    val activityDetailTarget: ActivityDetailTarget? = null, val activityDetail: ActivityDetail? = null,
    val activityDetailBusy: Boolean = false, val activityDetailError: String? = null, val activityDetailCurrent: Boolean = false,
    val subagents: SubagentPage? = null, val subagentsVisible: Boolean = false, val subagentsBusy: Boolean = false,
    val subagentsError: String? = null, val subagentsCurrent: Boolean = false,
    val parentChat: Chat? = null, val isSubagent: Boolean = false, val historyPosition: HistoryPosition = HistoryPosition(),
    val queue: QueuePage? = null, val queueBusy: Boolean = false, val queueCurrent: Boolean = false, val queueError: String? = null,
    val queueMutating: Boolean = false, val pendingQueueMutation: Boolean = false, val queueMutationUncertain: Boolean = false, val queueMutationError: String? = null,
    val queueEdit: QueueEditState? = null, val turnRetry: TurnRetryState? = null, val privateStateRestoreFailure: PrivateStateRestoreFailure? = null,
    val activityCompatibilityIssue: DesktopCompatibilityIssue? = null, val composerCompatibilityIssue: DesktopCompatibilityIssue? = null,
    val queueCompatibilityIssue: DesktopCompatibilityIssue? = null, val commandCompatibilityIssue: DesktopCompatibilityIssue? = null,
    val queueMutationCompatibilityIssue: DesktopCompatibilityIssue? = null
) {
    val privateStateRestored: Boolean get() = ready && privateStateRestoreFailure == null
    internal fun serverLabel(origin: String): String = serverNames[origin] ?: origin.removePrefix("https://").removePrefix("http://")
    val selectedChat: Chat? get() = selectedChatSummary?.takeIf { it.id == selectedId }
        ?: (catalog?.priority.orEmpty() + catalog?.recent.orEmpty() + projectChats?.priority.orEmpty() + projectChats?.recent.orEmpty()).find { it.id == selectedId }
    val queueEditError: String? get() = queueEditProblem(QueueObservation(page = queue, busy = queueBusy, current = queueCurrent, error = queueError,
        mutating = queueMutating, pending = pendingQueueMutation, uncertain = queueMutationUncertain, mutationError = queueMutationError, edit = queueEdit), selectedId, isSubagent, session?.capabilities)
    val queueEditCanSave: Boolean get() = queueEdit?.let { it.text.isNotBlank() || it.item.attachments.isNotEmpty() } == true && queueEditError == null && recordedDictation == null && !pendingSend && !pendingStop && !sending
}
