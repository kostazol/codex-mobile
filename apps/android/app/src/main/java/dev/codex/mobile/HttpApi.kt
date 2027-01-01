package dev.codex.mobile

import java.io.OutputStream
import kotlinx.coroutines.CoroutineDispatcher

/** Stable entry point. Each domain owns its request and response contract under transport/. */
class HttpApi(serverUrl: String, ioDispatcher: CoroutineDispatcher,
    computationDispatcher: CoroutineDispatcher = MobileExecution().computation) : MobileApi, ChatLookupApi {
    constructor(serverUrl: String) : this(serverUrl, MobileExecution().io)

    private val transport = BridgeTransport(serverUrl, ioDispatcher, computationDispatcher)

    override suspend fun pair(secret: String, operationId: String): Session = transport.pair(secret, operationId)
    override suspend fun addressProof(deviceId: String, challenge: String): String = transport.addressProof(deviceId, challenge)
    override suspend fun refresh(token: String, operationId: String): Session = transport.refresh(token, operationId)
    override suspend fun identity(token: String): Identity = transport.identity(token)
    override suspend fun logout(token: String) = transport.logout(token)
    override suspend fun desktopStatus(token: String): DesktopApplicationStatus = transport.desktopStatus(token)
    override suspend fun startDesktop(token: String, request: DesktopApplicationStart): DesktopApplicationResult =
        transport.startDesktop(token, request)
    override suspend fun computerReachability(): ComputerReachability = transport.computerReachability()
    override suspend fun sessionStatus(token: String, id: String): SessionStatusPage = transport.sessionStatus(token, id)
    override suspend fun workingDirectory(token: String, id: String): String? = transport.workingDirectory(token, id)

    internal suspend fun pushClientConfiguration(token: String): PushFirebaseConfig? = transport.pushClientConfiguration(token)
    suspend fun pushStatus(token: String): PushStatus = transport.pushStatus(token)
    suspend fun pushRegister(token: String, fcmToken: String, key: String): PushStatus = transport.pushRegister(token, fcmToken, key)
    suspend fun pushConfirm(token: String, bindingId: String, challenge: String): PushStatus = transport.pushConfirm(token, bindingId, challenge)
    suspend fun pushAction(token: String, action: String) = transport.pushAction(token, action)
    internal suspend fun pushReceipt(token: String, receipt: PushReceiptWork) = transport.pushReceipt(token, receipt)

    override suspend fun chats(token: String, cursor: String?, revision: String?): Reply<ChatPage> = transport.chats(token, cursor, revision)
    override suspend fun lookupChats(token: String, ids: List<String>): ChatPage = transport.lookupChats(token, ids)
    override suspend fun searchChats(token: String, query: String, projectId: String?, projectless: Boolean,
        cursor: String?): ChatPage =
        transport.searchChats(token, query, projectId, projectless, cursor)
    override suspend fun projects(token: String, cursor: String?, revision: String?, query: String?): Reply<ProjectPage> =
        transport.projects(token, cursor, revision, query)
    override suspend fun projectChats(token: String, projectId: String?, projectless: Boolean, cursor: String?, revision: String?): Reply<ChatPage> =
        transport.projectChats(token, projectId, projectless, cursor, revision)
    override suspend fun branch(token: String, id: String, request: BranchRequest): CreateThreadResult = transport.branch(token, id, request)
    override suspend fun renameThread(token: String, id: String, request: RenameThreadRequest): CommandResult =
        transport.renameThread(token, id, request)
    override suspend fun createThread(token: String, request: CreateThreadRequest): CreateThreadResult = transport.createThread(token, request)

    override suspend fun scheduledTasks(token: String): ScheduledTaskList = transport.scheduledTasks(token)
    override suspend fun scheduledTask(token: String, id: String, cursor: String?): ScheduledTaskDetailPage =
        transport.scheduledTask(token, id, cursor)
    override suspend fun changeScheduledTask(token: String, request: ScheduledTaskRequest): CreateThreadResult =
        transport.changeScheduledTask(token, request)

    override suspend fun activity(token: String, id: String, revision: String?): Reply<ActivityPage> = transport.activity(token, id, revision)
    override suspend fun timeline(token: String, id: String, turnId: String, cursor: String?, revision: String?): Reply<TimelinePage> =
        transport.timeline(token, id, turnId, cursor, revision)
    override suspend fun historyGroup(token: String, id: String, turnId: String, groupId: String, cursor: String?): Reply<TimelinePage> =
        transport.historyGroup(token, id, turnId, groupId, cursor)
    override suspend fun history(token: String, id: String, cursor: String?, revision: String?): Reply<HistoryPage> =
        transport.history(token, id, cursor, revision)
    override suspend fun subagents(token: String, id: String, cursor: String?, revision: String?): Reply<SubagentPage> =
        transport.subagents(token, id, cursor, revision)
    override suspend fun activityDetail(token: String, id: String, turnId: String, itemId: String, revision: String?): Reply<ActivityDetail> =
        transport.activityDetail(token, id, turnId, itemId, revision)

    override suspend fun connectSession(token: String, id: String) = transport.connectSession(token, id)
    override suspend fun connectDesktopHandoff(token: String, id: String) = transport.connectDesktopHandoff(token, id)
    override suspend fun composer(token: String, id: String): ComposerOptions = transport.composer(token, id)
    override suspend fun composerPrediction(token: String, id: String, turnId: String, manual: Boolean): ComposerPrediction =
        transport.composerPrediction(token, id, turnId, manual)
    override suspend fun newComposer(token: String): ComposerOptions = transport.newComposer(token)
    override suspend fun changeSpeed(token: String, id: String, body: ComposerSpeedChange): CommandResult =
        transport.changeSpeed(token, id, body)
    override suspend fun goal(token: String, id: String): GoalPage = transport.goal(token, id)
    override suspend fun mutateGoal(token: String, id: String, body: GoalMutation): CommandResult = transport.mutateGoal(token, id, body)

    override suspend fun questions(token: String, id: String, revision: String?): Reply<QuestionPage> = transport.questions(token, id, revision)
    override suspend fun observeQuestions(token: String, id: String, turnId: String) = transport.observeQuestions(token, id, turnId)
    override suspend fun answer(token: String, id: String, body: AnswerRequest): CommandResult = transport.answer(token, id, body)

    override suspend fun send(token: String, id: String, body: MessageRequest): CommandResult = transport.send(token, id, body)
    override suspend fun messageReceipt(token: String, id: String, body: MessageRequest): CommandResult? =
        transport.messageReceipt(token, id, body)
    override suspend fun queue(token: String, id: String, revision: String?): Reply<QueuePage> = transport.queue(token, id, revision)
    override suspend fun changeQueue(token: String, id: String, mutation: QueueMutation): QueuePage = transport.changeQueue(token, id, mutation)
    override suspend fun retryTurn(token: String, id: String, turnId: String): CommandResult = transport.retryTurn(token, id, turnId)
    override suspend fun messageEditPreview(token: String, id: String, turnId: String, messageId: String): MessageEditPreview =
        transport.messageEditPreview(token, id, turnId, messageId)
    override suspend fun editMessage(token: String, id: String, body: MessageEditRequest): CommandResult = transport.editMessage(token, id, body)
    override suspend fun continueInterruptedTurn(token: String, id: String, turnId: String): CommandResult =
        transport.continueInterruptedTurn(token, id, turnId)
    override suspend fun continueAfterUsageLimit(token: String, id: String, turnId: String): CommandResult =
        transport.continueInterruptedTurn(token, id, turnId, afterUsageLimit = true)
    override suspend fun usageLimitAutoSettings(token: String): UsageLimitAutoSettings = transport.usageLimitAutoSettings(token)
    override suspend fun setUsageLimitAutoSettings(token: String, enabled: Boolean): UsageLimitAutoSettings =
        transport.setUsageLimitAutoSettings(token, enabled)
    override suspend fun usageLimitContinuation(token: String, id: String): UsageLimitContinuationResponse =
        transport.usageLimitContinuation(token, id)
    override suspend fun setUsageLimitContinuation(token: String, id: String, turnId: String, enabled: Boolean): UsageLimitContinuationResponse =
        transport.setUsageLimitContinuation(token, id, turnId, enabled)
    override suspend fun stop(token: String, id: String, operationId: String): CommandResult = transport.stop(token, id, operationId)

    override suspend fun dictationAvailable(token: String): Boolean = transport.dictationAvailable(token)
    override suspend fun transcribe(token: String, operationId: String, wav: ByteArray): DictationResult =
        transport.transcribe(token, operationId, wav)
    override suspend fun uploadSource(token: String, source: AttachmentSource, operationId: String, progress: (Long) -> Unit): Attachment =
        transport.uploadSource(token, source, operationId, progress)
    override suspend fun cancelUpload(token: String, operationId: String) = transport.cancelUpload(token, operationId)

    override suspend fun messageMedia(token: String, id: String, turnId: String, attachment: MessageAttachment,
        requireActive: () -> Unit): MessageMediaState =
        transport.messageMedia(token, id, turnId, attachment, requireActive)
    override suspend fun messageDownloadMetadata(token: String, id: String, turnId: String, itemId: String,
        attachmentId: String): AttachmentDownloadMetadata =
        transport.messageDownloadMetadata(token, id, turnId, itemId, attachmentId)
    override suspend fun systemMessageDownload(token: String, id: String, turnId: String, itemId: String,
        attachmentId: String): SystemMessageDownloadRequest =
        transport.systemMessageDownload(token, id, turnId, itemId, attachmentId)
    override suspend fun saveMessageDownload(token: String, id: String, turnId: String, itemId: String, attachmentId: String,
        metadata: AttachmentDownloadMetadata, requireActive: () -> Unit, openOutput: () -> OutputStream) =
        transport.saveMessageDownload(token, id, turnId, itemId, attachmentId, metadata, requireActive, openOutput)

    override suspend fun waitForChanges(token: String, threadId: String?, catalogRevision: String?,
        historyRevision: String?, activityRevision: String?, timeoutMs: Int): LiveWaitResult =
        transport.waitForChanges(token, threadId, catalogRevision, historyRevision, activityRevision, timeoutMs)
    override suspend fun streamEvents(token: String, threadId: String?, catalogRevision: String?,
        historyRevision: String?, activityRevision: String?,
        onConnected: () -> Unit, onEvent: suspend (LiveWaitResult) -> Unit): Unit =
        transport.streamEvents(token, threadId, catalogRevision, historyRevision, activityRevision, onConnected, onEvent)
}
