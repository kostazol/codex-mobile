package dev.codex.mobile

import kotlinx.serialization.Serializable
import kotlinx.serialization.EncodeDefault
import kotlinx.serialization.ExperimentalSerializationApi
import kotlinx.serialization.Required
import kotlinx.serialization.Transient
import kotlinx.serialization.json.Json
import java.io.OutputStream

val WireJson = Json { ignoreUnknownKeys = true; encodeDefaults = true }
const val MAX_ATTACHMENT_NAME_LENGTH = 160
const val MAX_COMPOSER_PLUGINS = 8
const val PROJECTLESS_FILTER = "__projectless__"
// Force a full read when adding activity fields. A 304 cannot recover fields
// an older APK discarded while storing the server ETag.
internal const val ACTIVITY_PROJECTION_VERSION = 5

@Serializable data class Capabilities(
    val renameThreads: Boolean = false,
    val createThreads: Boolean = false,
    val messageBranching: Boolean = false,
    val sessionConnect: Boolean = false,
    val commands: Boolean = false, val messageQueue: Boolean = false,
    val dictation: Boolean = false, val attachments: Boolean = false, val push: Boolean = false,
    val timeline: Boolean = false, val historicalAttachments: Boolean = false,
    val composer: Boolean = false, val plugins: Boolean = false, val sessionStatus: Boolean = false,
    val projects: Boolean = false, val activity: Boolean = false, val questions: Boolean = false, val activityDetails: Boolean = false, val subagents: Boolean = false,
    val scheduledTasks: Boolean = false,
    val composerPredictions: Boolean = false,
    val liveEvents: Boolean = false,
    val usageLimitContinuation: Boolean = false,
    val usageLimitAutoSettings: Boolean = false,
)
@Serializable data class Identity(val apiVersion: Int, val serverId: String, val accountEpoch: String, val capabilities: Capabilities)
@Serializable data class Session(
    val apiVersion: Int, val serverId: String, val accountEpoch: String, val capabilities: Capabilities,
    val deviceId: String, val accessToken: String, val refreshToken: String,
    val accessExpiresAt: Long, val refreshExpiresAt: Long
)
@OptIn(ExperimentalSerializationApi::class)
@Serializable data class Chat(val id: String, val title: String, val updatedAt: Long, val phase: String, val queued: Boolean = false, val project: String? = null,
    @EncodeDefault(EncodeDefault.Mode.NEVER) val projectId: String? = null,
    val automationId: String? = null, val automationName: String? = null,
    val projectMembershipKnown: Boolean = false)
@Serializable data class SubagentSummary(val id: String, val parentThreadId: String, val title: String, val agentPath: String? = null,
    val nickname: String? = null, val role: String? = null, val phase: String, val updatedAt: Long, val readOnly: Boolean = true)
@Serializable data class SubagentPage(val schemaVersion: Int, val threadId: String, val parentThreadId: String? = null,
    val agents: List<SubagentSummary>, val nextCursor: String? = null, val truncated: Boolean = false, val revision: String, val observedAt: Long)
@Serializable data class HistoryPosition(val index: Int = 0, val offset: Int = 0, val followLatest: Boolean = true, val anchorKey: String? = null,
    val expandedWork: List<String> = emptyList())
@Serializable data class ParentChat(val chat: Chat, val subagent: SubagentSummary? = null, val branchChildId: String? = null)
@OptIn(ExperimentalSerializationApi::class)
@Serializable data class Message(val id: String, val role: String, val text: String, val truncated: Boolean = false,
    val attachments: List<MessageAttachment> = emptyList(), val attachmentsTruncated: Boolean = false,
    val questions: List<MessageQuestion> = emptyList(), val questionReplies: List<QuestionReply> = emptyList(), val branchable: Boolean = false,
    val editableStart: Boolean = false,
    @EncodeDefault(EncodeDefault.Mode.NEVER) val additionalWorkspaceLinks: List<MessageAttachment> = emptyList(),
    @EncodeDefault(EncodeDefault.Mode.NEVER) val additionalWorkspaceLinksTruncated: Boolean? = null)
@Serializable data class MessageQuestion(val id: String, val question: String, val options: List<String> = emptyList(), val truncated: Boolean = false)
@Serializable data class QuestionReply(val questionId: String, val question: String, val answer: String, val truncated: Boolean = false)
@Serializable data class MessageAttachment(val id: String, val itemId: String, val name: String, val kind: String,
    val mimeType: String? = null, val canOpen: Boolean = false, val unavailableReason: String? = null, val size: Long? = null, val linkTarget: String? = null)
data class MessageMediaTarget(val threadId: String, val turnId: String, val messageId: String, val attachmentId: String)
data class MessageMediaBody(val bytes: ByteArray, val mimeType: String?)
@Serializable data class AttachmentDownloadMetadata(val name: String, val sizeBytes: Long,
    @Transient internal val sourceItemId: String? = null, @Transient internal val target: MessageMediaTarget? = null)
class SystemMessageDownloadRequest(val url: String, val ticket: String, val metadata: AttachmentDownloadMetadata)
data class MessageMediaState(
    val busy: Boolean = false,
    val body: MessageMediaBody? = null,
    val error: String? = null,
    val downloadRequired: AttachmentDownloadMetadata? = null,
)
@OptIn(ExperimentalSerializationApi::class)
@Serializable data class ActivityItem(val id: String, val kind: String, val title: String, val text: String, val status: String,
    val truncated: Boolean = false, val image: MessageAttachment? = null, val groupable: Boolean = false,
    @EncodeDefault(EncodeDefault.Mode.NEVER) val actionKind: String? = null,
    @EncodeDefault(EncodeDefault.Mode.NEVER) val actionTitle: String? = null)
@Serializable data class TurnSettings(val model: String, val effort: String, val serviceTier: String? = null)
@Serializable data class Turn(val id: String, val status: String, val startedAt: Long? = null, val messages: List<Message>, val truncated: Boolean = false,
    val activity: List<ActivityItem> = emptyList(), val activityTruncated: Boolean = false, val outline: TimelinePage? = null,
    val settings: TurnSettings? = null)
@Serializable data class Project(val id: String, val name: String)
@Serializable data class ProjectPage(val schemaVersion: Int, val projects: List<Project>, val nextCursor: String? = null, val revision: String, val observedAt: Long)
internal const val MAX_PINNED_PROJECTS = 400
private val pinnedProjectId = Regex("[a-zA-Z0-9_-]{1,128}")

internal fun Project.canPin(): Boolean =
    id != PROJECTLESS_FILTER && pinnedProjectId.matches(id) && name.length <= 160 && name.isNotBlank()
@Serializable data class ActivityPage(val schemaVersion: Int, val threadId: String, val turnId: String? = null, val phase: String,
    val items: List<ActivityItem>, val truncated: Boolean = false, val revision: String, val observedAt: Long,
    val progress: ActivityProgress? = null, val participants: List<ActivityParticipant> = emptyList(), val participantsTruncated: Boolean = false,
    val goalKnown: Boolean = false, val goal: ThreadGoal? = null, val failure: TurnFailure? = null,
    val canContinue: Boolean = false, val canEditMessages: Boolean = false)
@Serializable data class TurnFailure(val turnId: String, val kind: String, val canRetry: Boolean = false)
@Serializable data class ThreadGoal(val objective: String, val truncated: Boolean = false, val status: String,
    val tokensUsed: Long = 0, val tokenBudget: Long? = null, val timeUsedSeconds: Long = 0)
@Serializable data class ActivityProgress(val itemId: String, val text: String, val truncated: Boolean = false)
@Serializable data class ActivityParticipant(val agent: SubagentSummary, val eventId: String, val event: String)
@OptIn(ExperimentalSerializationApi::class)
@Serializable data class HistoryGroup(val id: String, val key: String, val kind: String, val count: Int? = null,
    val partial: Boolean = false, val categories: List<String> = emptyList(), val running: Boolean = false,
    @EncodeDefault(EncodeDefault.Mode.NEVER) val actionKind: String? = null,
    @EncodeDefault(EncodeDefault.Mode.NEVER) val actionTitle: String? = null)
@OptIn(ExperimentalSerializationApi::class)
@Serializable data class TimelineEvent(val id: String, val kind: String,
    @EncodeDefault(EncodeDefault.Mode.NEVER) val message: Message? = null,
    @EncodeDefault(EncodeDefault.Mode.NEVER) val activity: ActivityItem? = null,
    @EncodeDefault(EncodeDefault.Mode.NEVER) val participant: ActivityParticipant? = null,
    @EncodeDefault(EncodeDefault.Mode.NEVER) val group: HistoryGroup? = null,
    @EncodeDefault(EncodeDefault.Mode.NEVER) val foldedBy: String? = null,
    @EncodeDefault(EncodeDefault.Mode.NEVER) val detailRef: String? = null)
@Serializable data class TimelinePage(val schemaVersion: Int, val threadId: String, val turnId: String,
    val events: List<TimelineEvent>, val olderCursor: String? = null, val revision: String, val observedAt: Long, val truncated: Boolean = false,
    val grouped: Boolean = false, val groupId: String? = null)
@Serializable data class TimelineSnapshot(val page: TimelinePage, val storedAt: Long, val projectionVersion: Int = 0)
data class TimelineWindow(val page: TimelinePage? = null, val latest: TimelinePage? = null, val busy: Boolean = false,
    val olderBusy: Boolean = false, val current: Boolean = false, val error: String? = null, val newerAvailable: Boolean = false, val failedOlder: Boolean = false,
    val backgroundRetry: Boolean = false)
data class ActivityDetailTarget(val threadId: String, val turnId: String, val itemId: String)
@Serializable data class ActivityDetail(val schemaVersion: Int, val threadId: String, val turnId: String, val itemId: String,
    val kind: String, val title: String, val status: String, val command: String? = null, val output: String? = null, val exitCode: Int? = null,
    val truncated: Boolean = false, val available: Boolean = false, val unavailableReason: String? = null, val revision: String, val observedAt: Long)
@Serializable data class ChatPage(
    val schemaVersion: Int, val priority: List<Chat>, val recent: List<Chat>, val nextCursor: String? = null,
    val revision: String, val observedAt: Long, val activityCoverage: String, val searchCoverage: String? = null,
    val catalogState: String? = null
) {
    val refreshing: Boolean get() = catalogState == "refreshing"
}
@Serializable data class HistoryPage(
    val schemaVersion: Int, val threadId: String, val turns: List<Turn>, val nextCursor: String? = null,
    val revision: String, val observedAt: Long, val truncated: Boolean = false
)
@Serializable data class ChatSpeedChange(val id: String, val turnId: String, val from: String, val to: String, val afterMessageId: String? = null)
@Serializable data class Snapshot(val page: HistoryPage, val storedAt: Long, val projectionVersion: Int = 0,
    val speedChanges: List<ChatSpeedChange> = emptyList())
@Serializable data class CatalogSnapshot(val page: ChatPage, val storedAt: Long)
// Older APKs retained server revisions while discarding new activity fields.
@Serializable data class ActivitySnapshot(val page: ActivityPage, val storedAt: Long, val projectionVersion: Int = 0)
@Serializable data class Question(val id: String, val turnId: String, val question: String, val options: List<String>,
    val answer: String? = null, val choicesOnly: Boolean = false)
@Serializable data class QuestionPage(val schemaVersion: Int, val threadId: String, val questions: List<Question>, val truncated: Boolean = false,
    val revision: String, val observedAt: Long, val canAnswer: Boolean = false, val unavailableReason: String? = null,
    val pendingNativeTurnId: String? = null, val pendingNativeApproval: Boolean = false)
@Serializable data class AnswerRequest(val operationId: String, val questionId: String, val turnId: String, val answer: String)
@Serializable data class PendingAnswer(val request: AnswerRequest, val uncertain: Boolean = false)
@Serializable data class AcknowledgedAnswer(val questionId: String, val turnId: String, val answer: String)
@Serializable data class SkippedQuestion(val questionId: String, val turnId: String)
@Serializable data class ComposerServiceTier(val id: String, val label: String, val description: String = "")
@Serializable data class ComposerSpeed(val known: Boolean = false, val selectedTier: String? = null,
    val lastKnownTier: String? = null, val desktopWritable: Boolean = false)
@Serializable data class ComposerPermissions(val known: Boolean = false, val current: String? = null, val available: List<String> = emptyList(), val canSelect: Boolean = false, val unavailableReason: String? = null)
internal val PERMISSION_PRESETS = setOf("default", "auto-review", "read-only", "full-access")
@OptIn(ExperimentalSerializationApi::class)
@Serializable data class ComposerSpeedExpected(val model: String, val effort: String?, val tier: String?,
    @EncodeDefault(EncodeDefault.Mode.NEVER) val known: Boolean = true)
@Serializable data class ComposerSpeedChange(val operationId: String, val model: String, val effort: String?, val tier: String?, val expected: ComposerSpeedExpected)
@OptIn(ExperimentalSerializationApi::class)
@Serializable data class ComposerModel(val id: String, val label: String, val description: String = "", val efforts: List<String> = emptyList(), val defaultEffort: String? = null,
    @EncodeDefault(EncodeDefault.Mode.NEVER) val serviceTiers: List<ComposerServiceTier>? = null)
@Serializable data class ComposerMode(val id: String, val label: String)
@Serializable data class ComposerPlugin(val id: String, val label: String, val description: String = "")
@Serializable data class SavedDesktopComposerSettings(val model: String? = null, val effort: String? = null)
@Serializable data class ComposerOptions(
    val models: List<ComposerModel> = emptyList(), val modes: List<ComposerMode> = emptyList(), val plugins: List<ComposerPlugin> = emptyList(),
    val selectedModel: String? = null, val selectedEffort: String? = null, val selectedMode: String = "default",
    val canSend: Boolean = false, val canStop: Boolean = false, val unavailableReason: String? = null,
    val pluginsAvailable: Boolean = true, val pluginsUnavailableReason: String? = null, val speed: ComposerSpeed? = null, val permissions: ComposerPermissions? = null, val fileUpload: FileUploadPolicy? = null,
    val queueOnly: Boolean = false, val lastSavedDesktopSettings: SavedDesktopComposerSettings? = null,
    val canAttemptDesktopHandoff: Boolean = false,
)
@Serializable data class FileUploadPolicy(val protocol: String, val chunkBytes: Int, val maxFileBytes: Long? = null, val maxAttachments: Int = 8)
internal val ComposerOptions.attachmentMaximum: Long? get() = fileUpload?.maxFileBytes
internal val ComposerOptions.attachmentCount: Int get() = fileUpload?.maxAttachments?.coerceIn(1, 8) ?: 0
internal val ComposerOptions?.offersDesktopHandoff: Boolean get() = this?.let { it.queueOnly && it.canAttemptDesktopHandoff } == true
@Serializable data class ComposerSelection(
    val model: String? = null, val effort: String? = null, val mode: String = "default",
    val pluginIds: List<String> = emptyList(), val permission: String? = null,
    // True applies to the next message. False is a receipt only. Older saved pairs have no marker.
    val pendingModelChoice: Boolean? = null,
)

internal fun SavedState.draftModelChoice(id: String?): ComposerSelection? {
    val selection = composerSelections[id]?.takeIf { it.model != null } ?: return null
    // Keep an unmarked pair with an existing draft, including a file-only draft.
    val pending = selection.pendingModelChoice ?: (!drafts[id].isNullOrEmpty() || !attachments[id].isNullOrEmpty())
    return selection.takeIf { pending }
}

// An unmarked pre-upgrade pair can belong to the existing draft only.
internal fun SavedState.retireEmptyLegacyChoice(id: String): SavedState {
    val old = composerSelections[id] ?: return this
    if (old.model == null || old.pendingModelChoice != null || draftModelChoice(id) != null) return this
    return copy(composerSelections = composerSelections + (id to old.copy(pendingModelChoice = false)))
}
@Serializable data class Attachment(val id: String, val name: String, val mimeType: String, val size: Long, val expiresAt: Long)
data class DraftAttachment(val id: String, val name: String, val mimeType: String, val size: Long = 0, val uploading: Boolean = false, val error: String? = null, val expiresAt: Long? = null, val uploadedBytes: Long = 0)
data class AttachmentSource(val name: String, val mimeType: String, val size: Long? = null, val open: () -> java.io.InputStream)
@OptIn(ExperimentalSerializationApi::class)
@Serializable data class MessageRequest(
    val operationId: String, val text: String, val model: String? = null, val effort: String? = null,
    @EncodeDefault(EncodeDefault.Mode.NEVER) val mode: String? = null, val pluginIds: List<String> = emptyList(), val attachmentIds: List<String> = emptyList(),
    @EncodeDefault(EncodeDefault.Mode.NEVER) val delivery: String? = null,
    @EncodeDefault(EncodeDefault.Mode.NEVER) val permission: String? = null,
    @EncodeDefault(EncodeDefault.Mode.NEVER) val predictionTurnId: String? = null,
)
@Serializable data class QueuePreviewAttachment(val name: String, val kind: String)
@OptIn(ExperimentalSerializationApi::class)
@Serializable data class QueueItem(
    val id: String, val message: MessageRequest, val attachments: List<Attachment>, val state: String,
    val error: String? = null, val createdAt: Long, val canSendNow: Boolean = false, val editable: Boolean = true,
    val sendNowUnavailableReason: String? = null, val previewAttachments: List<QueuePreviewAttachment> = emptyList(),
    val canMutate: Boolean = true,
    @EncodeDefault(EncodeDefault.Mode.NEVER) val canRestoreToSharedQueue: Boolean = false
)
@Serializable data class QueueResolution(val operationId: String, val outcome: String)
@OptIn(ExperimentalSerializationApi::class)
@Serializable data class QueuePage(
    val schemaVersion: Int, val threadId: String, val items: List<QueueItem>, val revision: String, val observedAt: Long,
    @Required val source: String = "codex", val legacyItems: List<QueueItem> = emptyList(), val truncated: Boolean = false,
    val reconciledOperations: List<QueueResolution> = emptyList(),
    @EncodeDefault(EncodeDefault.Mode.NEVER) val orderComplete: Boolean? = null,
)
internal val QueuePage.hasCompleteOrder: Boolean get() = orderComplete ?: !truncated

internal fun validateQueuePage(page: QueuePage, id: String) {
    require(page.schemaVersion == 1 && page.threadId == id && page.source == "codex") { "The PC returned an invalid Codex queue." }
    for (rows in listOf(page.items, page.legacyItems)) {
        require(rows.size <= 20 && rows.map { it.id }.distinct().size == rows.size) { "The PC returned an invalid queue page." }
        require(rows.all { it.id.isNotBlank() && it.id.length <= 128 && it.state in setOf("queued", "dispatching", "uncertain", "failed") && it.message.text.length <= 16000 && it.attachments.size <= 8 && it.previewAttachments.size <= 8 && it.previewAttachments.all { media -> media.name.length <= 160 && media.kind in setOf("image", "file") } }) { "The PC returned an invalid queued message." }
    }
    require(WireJson.encodeToString(page).toByteArray(Charsets.UTF_8).size <= 128 * 1024) { "The queue exceeded its byte limit." }
    require(page.reconciledOperations.size <= 20 && page.reconciledOperations.map { it.operationId }.distinct().size == page.reconciledOperations.size && page.reconciledOperations.all { it.operationId.isNotBlank() && it.operationId.length <= 128 && it.outcome in setOf("accepted", "queued", "delivered", "recoverable") }) { "The PC returned invalid queue delivery receipts." }
}
@OptIn(ExperimentalSerializationApi::class)
@Serializable data class QueueMutation(val operationId: String, val expectedRevision: String, val action: String, val itemId: String?,
    @EncodeDefault(EncodeDefault.Mode.NEVER) val text: String? = null, @EncodeDefault(EncodeDefault.Mode.NEVER) val index: Int? = null)
@Serializable data class PendingQueueMutation(val request: QueueMutation, val uncertain: Boolean = false)
@Serializable data class QueueEditState(val threadId: String, val itemId: String, val text: String, val revision: String,
    val item: QueueItem, val contextId: String, val saveConflict: Boolean = false, val originalChanged: Boolean = false,
    val recoveryRequired: Boolean = false)
@Serializable data class SubmittedQueueEdit(val operationId: String, val editor: QueueEditState)
@Serializable data class DictationResult(val operationId: String, val text: String)
@Serializable internal data class DictationStatusResponse(val available: Boolean)
data class DictationTarget(val threadId: String, val questionId: String? = null, val turnId: String? = null, val queueItemId: String? = null, val queueEditContextId: String? = null)
data class RecordedDictationState(val target: DictationTarget, val phase: String, val durationMs: Long = 0, val level: Float = 0f, val error: String? = null, val canRetry: Boolean = false, val canEditDraft: Boolean = false, val stoppedForSilence: Boolean = false, val problem: DictationProblem? = null)
@Serializable data class CommandResult(val operationId: String, val status: String, val action: String)
@Serializable data class MessageEditPreview(val revision: String, val laterTurnCount: Int)
@Serializable data class MessageEditRequest(val operationId: String, val turnId: String, val messageId: String, val revision: String, val text: String)
@Serializable data class SavedMessageEdit(val turnId: String, val messageId: String, val text: String, val recovery: String? = null)
@OptIn(ExperimentalSerializationApi::class)
@Serializable data class CreateThreadRequest(val operationId: String,
    @EncodeDefault(EncodeDefault.Mode.NEVER) val projectId: String? = null,
    @EncodeDefault(EncodeDefault.Mode.NEVER) val fromThreadId: String? = null,
    @EncodeDefault(EncodeDefault.Mode.NEVER) val projectless: Boolean = false)
@Serializable data class CreateThreadResult(val operationId: String, val status: String, val action: String, val thread: Chat? = null)
data class ChatCreationState(val request: CreateThreadRequest, val busy: Boolean = false, val error: String? = null, val uncertain: Boolean = false, val created: Chat? = null)
@Serializable data class BranchRequest(val operationId: String, val turnId: String, val messageId: String)
@OptIn(ExperimentalSerializationApi::class)
@Serializable data class PendingBranch(
    val sourceId: String, val request: BranchRequest,
    @EncodeDefault(EncodeDefault.Mode.NEVER) val choice: NewChatModelChoice? = null,
)
data class BranchState(val pending: PendingBranch, val busy: Boolean = false, val error: String? = null, val uncertain: Boolean = false, val created: Chat? = null)
@OptIn(ExperimentalSerializationApi::class)
@Serializable data class PendingCommand(val operationId: String, val action: String, val message: MessageRequest? = null, val uncertain: Boolean = false,
    @EncodeDefault(EncodeDefault.Mode.NEVER) val completedBeforeSend: List<String> = emptyList(),
    @EncodeDefault(EncodeDefault.Mode.NEVER) val expectedQueuePreview: Boolean? = null)
@Serializable data class GoalPage(val threadId: String, val revision: String, val goal: ThreadGoal? = null, val actions: List<String> = emptyList(), val unavailableReason: String? = null, val editUnavailableReason: String? = null, val canCreate: Boolean = false, val unavailableCode: String? = null)
@Serializable data class GoalMutation(val operationId: String, val expectedRevision: String, val action: String, val objective: String? = null)
@Serializable data class RenameThreadRequest(val operationId: String, val name: String)
internal const val MAX_GOAL_DRAFT_LENGTH = 16_000
@Serializable data class GoalComposerDraft(val contextId: String, val action: String = "create", val text: String = "", val expectedRevision: String? = null, val active: Boolean = true)
@OptIn(ExperimentalSerializationApi::class)
@Serializable data class SavedState(
    val pendingBranch: PendingBranch? = null,
    val pendingCreation: CreateThreadRequest? = null,
    val pendingRenames: Map<String, RenameThreadRequest> = emptyMap(),
    val pendingGoals: Map<String, GoalMutation> = emptyMap(),
    val goalDrafts: Map<String, GoalComposerDraft> = emptyMap(),
    val schemaVersion: Int = 1, val serverUrl: String = "", val session: Session? = null,
    val selectedId: String? = null, val drafts: Map<String, String> = emptyMap(),
    val snapshots: Map<String, Snapshot> = emptyMap(), val catalog: ChatPage? = null,
    val keepAwake: Boolean = true, val pendingRefreshId: String? = null,
    val theme: String = "dark", val composerSelections: Map<String, ComposerSelection> = emptyMap(),
    val attachments: Map<String, List<Attachment>> = emptyMap(), val pendingCommands: Map<String, PendingCommand> = emptyMap(),
    val projects: ProjectPage? = null, val selectedProjectId: String? = null,
    val projectCatalogs: Map<String, CatalogSnapshot> = emptyMap(), val activities: Map<String, ActivitySnapshot> = emptyMap(),
    val selectedChatSummary: Chat? = null, val questionDrafts: Map<String, Map<String, String>> = emptyMap(), val pendingAnswers: Map<String, PendingAnswer> = emptyMap(),
    val acknowledgedAnswers: Map<String, List<AcknowledgedAnswer>> = emptyMap(),
    val parentChats: List<ParentChat> = emptyList(), val selectedSubagent: SubagentSummary? = null,
    val historyPositions: Map<String, HistoryPosition> = emptyMap(), val skippedQuestions: Map<String, List<SkippedQuestion>> = emptyMap(),
    val pendingQueueMutations: Map<String, PendingQueueMutation> = emptyMap(),
    @EncodeDefault(EncodeDefault.Mode.NEVER) val submittedQueueEdits: Map<String, SubmittedQueueEdit> = emptyMap(),
    val timelines: Map<String, TimelineSnapshot> = emptyMap(),
    val inactiveServers: List<SavedState> = emptyList(),
    @EncodeDefault(EncodeDefault.Mode.NEVER) val serverName: String? = null,
    @EncodeDefault(EncodeDefault.Mode.NEVER) val pinnedProjects: List<Project> = emptyList(),
    @EncodeDefault(EncodeDefault.Mode.NEVER) val newChatDrafts: Map<String, NewChatDraft> = emptyMap(),
    @EncodeDefault(EncodeDefault.Mode.NEVER) val newChatShortcuts: Map<String, NewChatShortcut> = emptyMap(),
    @EncodeDefault(EncodeDefault.Mode.NEVER) val lastMobileDestinations: Map<String, LastMobileDestination> = emptyMap(),
    @EncodeDefault(EncodeDefault.Mode.NEVER) val newChatDefault: NewChatDefault? = null,
    @EncodeDefault(EncodeDefault.Mode.NEVER) val messageEdits: Map<String, SavedMessageEdit> = emptyMap(),
    @EncodeDefault(EncodeDefault.Mode.NEVER) val serverAddress: String? = null,
)

// The original serverUrl identifies the saved profile and its Push and draft records.
internal val SavedState.connectionAddress: String get() = serverAddress ?: serverUrl

internal fun SavedState.serverAddresses(): Map<String, String> =
    (listOf(this) + inactiveServers).filter { it.session != null }.associate { it.serverUrl to it.connectionAddress }

internal fun SavedState.serverOrigins(): List<String> =
    (listOfNotNull(serverUrl.takeIf { session != null }) + inactiveServers.map { it.serverUrl }).sorted()

internal fun SavedState.serverNames(): Map<String, String> = buildMap {
    if (session != null) serverName?.let { put(serverUrl, it) }
    for (profile in inactiveServers) profile.serverName?.let { put(profile.serverUrl, it) }
}

internal const val MAX_SERVER_NAME_LENGTH = 60

internal fun validServerName(value: String): Boolean =
    value.length <= MAX_SERVER_NAME_LENGTH && value.none { it.isISOControl() || it == '\u2028' || it == '\u2029' }

internal fun SavedState.activateServer(profile: SavedState): SavedState {
    val previous = copy(inactiveServers = emptyList(), newChatDrafts = emptyMap(), newChatShortcuts = emptyMap(), lastMobileDestinations = emptyMap())
    return profile.copy(keepAwake = keepAwake, theme = theme,
        newChatDrafts = newChatDrafts, newChatShortcuts = newChatShortcuts, lastMobileDestinations = lastMobileDestinations,
        inactiveServers = inactiveServers.filterNot { it.serverUrl == profile.serverUrl } +
            listOfNotNull(previous.takeIf { it.session != null && it.serverUrl != profile.serverUrl }))
}
data class Reply<T>(val body: T? = null, val notModified: Boolean = false)
class ApiFailure(val status: Int, override val message: String, val retryable: Boolean = false, val code: String? = null,
    val requiredAction: String? = null) : Exception(message) {
    val needsDesktopAdaptation: Boolean get() = code == "desktop_incompatible" || requiredAction == "adapt_pc_server"
}
internal fun downloadChanged() = ApiFailure(409, "The attachment changed. Review its name and size again.", code = "attachment_download_changed")

enum class ComputerReachability { Reachable, Unreachable, Unverified }

@Serializable data class LiveWaitResult(
    val changed: Boolean = false,
    val catalogChanged: Boolean = false,
    val historyChanged: Boolean = false,
    val activityChanged: Boolean = false,
)
interface MobileApi {
    suspend fun computerReachability(): ComputerReachability = ComputerReachability.Unverified
    suspend fun desktopStatus(token: String): DesktopApplicationStatus = throw ApiFailure(501, "PC Bridge activation is unavailable.")
    suspend fun startDesktop(token: String, request: DesktopApplicationStart): DesktopApplicationResult = throw ApiFailure(501, "PC Bridge activation is unavailable.")
    suspend fun renameThread(token: String, id: String, request: RenameThreadRequest): CommandResult = throw ApiFailure(501, "Update the PC backend to rename chats.")
    suspend fun branch(token: String, id: String, request: BranchRequest): CreateThreadResult = throw ApiFailure(501, "Update the PC backend to branch from messages.")
    suspend fun createThread(token: String, request: CreateThreadRequest): CreateThreadResult = throw ApiFailure(501, "Update the PC backend to create chats.")
    suspend fun historyGroup(token: String, id: String, turnId: String, groupId: String, cursor: String? = null): Reply<TimelinePage> = throw ApiFailure(501, "Update the PC backend to open history groups.")
    suspend fun sessionStatus(token: String, id: String): SessionStatusPage = throw ApiFailure(501, "Update the PC backend to view context and usage limits.")
    suspend fun workingDirectory(token: String, id: String): String? = null
    suspend fun goal(token: String, id: String): GoalPage = throw ApiFailure(501, "Update the backend to manage goals.")
    suspend fun mutateGoal(token: String, id: String, body: GoalMutation): CommandResult = throw ApiFailure(501, "Goal controls are unavailable.")
    suspend fun pair(secret: String, operationId: String): Session
    suspend fun addressProof(deviceId: String, challenge: String): String =
        throw ApiFailure(501, FAILURE_ADDRESS_PROOF_UNSUPPORTED, code = "address_proof_unsupported")
    suspend fun refresh(token: String, operationId: String): Session
    suspend fun identity(token: String): Identity
    suspend fun chats(token: String, cursor: String? = null, revision: String? = null): Reply<ChatPage>
    suspend fun searchChats(token: String, query: String, projectId: String?, projectless: Boolean,
        cursor: String?): ChatPage = throw ApiFailure(501, "Update the PC backend to search chat history.")
    suspend fun history(token: String, id: String, cursor: String? = null, revision: String? = null): Reply<HistoryPage>
    suspend fun logout(token: String)
    suspend fun connectSession(token: String, id: String) { throw ApiFailure(501, "Update the server to connect this session.") }
    suspend fun connectDesktopHandoff(token: String, id: String) { throw ApiFailure(501, "Update the server to connect this Desktop chat.") }
    suspend fun composer(token: String, id: String): ComposerOptions = throw ApiFailure(501, "Update the PC backend to use the composer.")
    suspend fun composerPrediction(token: String, id: String, turnId: String, manual: Boolean = false): ComposerPrediction =
        ComposerPrediction(turnId, null)
    suspend fun newComposer(token: String): ComposerOptions = throw ApiFailure(501, "Update the PC backend to start a new chat.")
    suspend fun changeSpeed(token: String, id: String, body: ComposerSpeedChange): CommandResult = throw ApiFailure(501, "Update the PC backend to change speed.")
    suspend fun send(token: String, id: String, body: MessageRequest): CommandResult = throw ApiFailure(501, "Sending is unavailable on this backend.")
    suspend fun messageReceipt(token: String, id: String, body: MessageRequest): CommandResult? = null
    suspend fun messageEditPreview(token: String, id: String, turnId: String, messageId: String): MessageEditPreview =
        throw ApiFailure(501, "Editing a sent message is unavailable.")
    suspend fun editMessage(token: String, id: String, body: MessageEditRequest): CommandResult =
        throw ApiFailure(501, "Editing a sent message is unavailable.")
    suspend fun retryTurn(token: String, id: String, turnId: String): CommandResult = throw ApiFailure(501, "Retry is unavailable.")
    suspend fun continueInterruptedTurn(token: String, id: String, turnId: String): CommandResult = throw ApiFailure(501, "Continuation is unavailable.")
    suspend fun continueAfterUsageLimit(token: String, id: String, turnId: String): CommandResult =
        throw ApiFailure(501, "Usage limit continuation is unavailable.")
    suspend fun usageLimitAutoSettings(token: String): UsageLimitAutoSettings =
        throw ApiFailure(501, "Automatic continuation settings are unavailable.")
    suspend fun setUsageLimitAutoSettings(token: String, enabled: Boolean): UsageLimitAutoSettings =
        throw ApiFailure(501, "Automatic continuation settings are unavailable.")
    suspend fun usageLimitContinuation(token: String, id: String): UsageLimitContinuationResponse =
        throw ApiFailure(501, "Usage limit continuation is unavailable.")
    suspend fun setUsageLimitContinuation(token: String, id: String, turnId: String, enabled: Boolean): UsageLimitContinuationResponse =
        throw ApiFailure(501, "Usage limit continuation is unavailable.")
    suspend fun stop(token: String, id: String, operationId: String): CommandResult = throw ApiFailure(501, "Stopping is unavailable on this backend.")
    suspend fun uploadSource(token: String, source: AttachmentSource, operationId: String, progress: (Long) -> Unit): Attachment =
        throw ApiFailure(501, "File attachments are unavailable.")
    suspend fun cancelUpload(token: String, operationId: String) {}
    suspend fun scheduledTasks(token: String): ScheduledTaskList = scheduledTasksUnavailable()
    suspend fun scheduledTask(token: String, id: String, cursor: String?): ScheduledTaskDetailPage = scheduledTasksUnavailable()
    suspend fun changeScheduledTask(token: String, request: ScheduledTaskRequest): CreateThreadResult = scheduledTasksUnavailable()
    suspend fun projects(token: String, cursor: String? = null, revision: String? = null, query: String? = null): Reply<ProjectPage> = throw ApiFailure(501, "Update the PC backend to browse projects.")
    suspend fun projectChats(token: String, projectId: String?, projectless: Boolean, cursor: String? = null, revision: String? = null): Reply<ChatPage> = throw ApiFailure(501, "Update the PC backend to browse project chats.")
    suspend fun activity(token: String, id: String, revision: String? = null): Reply<ActivityPage> = throw ApiFailure(501, "Update the PC backend to view activity.")
    suspend fun waitForChanges(token: String, threadId: String? = null, catalogRevision: String? = null,
        historyRevision: String? = null, activityRevision: String? = null, timeoutMs: Int = 15_000): LiveWaitResult = LiveWaitResult()
    suspend fun streamEvents(token: String, threadId: String? = null, catalogRevision: String? = null,
        historyRevision: String? = null, activityRevision: String? = null,
        onConnected: () -> Unit = {}, onEvent: suspend (LiveWaitResult) -> Unit): Unit =
        throw ApiFailure(501, "Live event streaming is unavailable.")
    suspend fun timeline(token: String, id: String, turnId: String, cursor: String? = null, revision: String? = null): Reply<TimelinePage> = throw ApiFailure(501, "Update the PC backend to view ordered events.")
    suspend fun messageMedia(token: String, id: String, turnId: String, attachment: MessageAttachment,
        requireActive: () -> Unit): MessageMediaState = throw ApiFailure(501, "Update the PC backend to open message attachments.")
    suspend fun messageDownloadMetadata(token: String, id: String, turnId: String, itemId: String, attachmentId: String): AttachmentDownloadMetadata =
        throw ApiFailure(501, "Attachment downloads are unavailable.")
    suspend fun systemMessageDownload(token: String, id: String, turnId: String, itemId: String, attachmentId: String): SystemMessageDownloadRequest =
        throw ApiFailure(501, "System attachment downloads are unavailable.")
    suspend fun saveMessageDownload(token: String, id: String, turnId: String, itemId: String, attachmentId: String,
        metadata: AttachmentDownloadMetadata, requireActive: () -> Unit, openOutput: () -> OutputStream) {
        throw ApiFailure(501, "Attachment downloads are unavailable.")
    }
    suspend fun activityDetail(token: String, id: String, turnId: String, itemId: String, revision: String? = null): Reply<ActivityDetail> = throw ApiFailure(501, "Update the PC backend to view command details.")
    suspend fun questions(token: String, id: String, revision: String? = null): Reply<QuestionPage> = throw ApiFailure(501, "Update the PC backend to view questions.")
    suspend fun observeQuestions(token: String, id: String, turnId: String) { throw ApiFailure(501, "Update the PC backend to observe this question.") }
    suspend fun answer(token: String, id: String, body: AnswerRequest): CommandResult = throw ApiFailure(501, "Update the PC backend to answer questions.")
    suspend fun subagents(token: String, id: String, cursor: String? = null, revision: String? = null): Reply<SubagentPage> = throw ApiFailure(501, "Update the PC backend to browse agents.")
    suspend fun queue(token: String, id: String, revision: String? = null): Reply<QueuePage> = throw ApiFailure(501, "Update the PC backend to view the Mobile queue.")
    suspend fun changeQueue(token: String, id: String, mutation: QueueMutation): QueuePage = throw ApiFailure(501, "Update the PC backend to change the Mobile queue.")
    suspend fun dictationAvailable(token: String): Boolean = throw ApiFailure(404, "Dictation status is unavailable.")
    suspend fun transcribe(token: String, operationId: String, wav: ByteArray): DictationResult = throw ApiFailure(501, "Update the PC backend to use recorded dictation.")
}
/** A successful write preserves durable user intent; only disposable reads may be evicted. */
interface PrivateStore { suspend fun load(): SavedState; suspend fun save(value: SavedState) }
internal class PrivateStateCapacityException : IllegalStateException("Private state exceeds its storage limit.")

internal fun privateStateForWrite(value: SavedState, now: Long): SavedState {
    val retained = boundSavedState(value, now)
    if (!preservesPrivateIntent(value, retained) ||
        value.inactiveServers.map { it.serverUrl } != retained.inactiveServers.map { it.serverUrl } ||
        value.inactiveServers.zip(retained.inactiveServers).any { (before, after) -> !preservesPrivateIntent(before, after) } ||
        encodePrivateState(retained).toByteArray(Charsets.UTF_8).size >= 5 * 1024 * 1024 - 64) throw PrivateStateCapacityException()
    return retained
}

private fun preservesPrivateIntent(value: SavedState, retained: SavedState): Boolean {
    // Admission must refuse an oversized/invalid intent, never acknowledge a lossy write.
    return !(value.schemaVersion != 1 || value.inactiveServers.any { it.inactiveServers.isNotEmpty() } ||
        retained.session != value.session || retained.pendingRefreshId != value.pendingRefreshId ||
        retained.serverName != value.serverName || retained.pinnedProjects != value.pinnedProjects ||
        retained.drafts != value.drafts || retained.attachments != value.attachments ||
        retained.pendingCommands != value.pendingCommands || retained.pendingAnswers != value.pendingAnswers ||
        retained.pendingQueueMutations != value.pendingQueueMutations || retained.submittedQueueEdits != value.submittedQueueEdits || retained.pendingGoals != value.pendingGoals ||
        retained.pendingBranch != value.pendingBranch || retained.pendingCreation != value.pendingCreation ||
        retained.pendingRenames != value.pendingRenames || retained.questionDrafts != value.questionDrafts.filterValues { it.isNotEmpty() } ||
        retained.goalDrafts != value.goalDrafts || retained.newChatDrafts != value.newChatDrafts ||
        retained.newChatShortcuts != value.newChatShortcuts ||
        retained.lastMobileDestinations != value.lastMobileDestinations)
}

fun boundSavedState(value: SavedState, now: Long): SavedState {
    val active = boundServerState(value, now)
    if (value.schemaVersion != 1 || value.inactiveServers.isEmpty()) return active
    val inactive = value.inactiveServers.map { boundServerState(it, now) }
    val durable = active.withoutReadingCache().copy(inactiveServers = inactive.map { it.withoutReadingCache() })
    var cacheBudget = (5 * 1024 * 1024 - 65536 - encodePrivateState(durable).toByteArray(Charsets.UTF_8).size).coerceAtLeast(0)
    fun retainCache(profile: SavedState): SavedState {
        val reads = profile.readingCache()
        val bytes = WireJson.encodeToString(reads).toByteArray(Charsets.UTF_8).size
        if (bytes > cacheBudget) return profile.withoutReadingCache()
        cacheBudget -= bytes
        return profile
    }
    return retainCache(active).copy(inactiveServers = inactive.asReversed().map(::retainCache).asReversed())
}

private fun SavedState.withoutReadingCache() = copy(snapshots = emptyMap(), activities = emptyMap(),
    projectCatalogs = emptyMap(), timelines = emptyMap(), catalog = null, projects = null)

private fun SavedState.readingCache() = SavedState(snapshots = snapshots, activities = activities,
    projectCatalogs = projectCatalogs, timelines = timelines, catalog = catalog, projects = projects)

private fun boundServerState(value: SavedState, now: Long): SavedState {
    val theme = value.theme.takeIf { it in setOf("dark", "light", "system") } ?: "dark"
    if (value.schemaVersion != 1) return SavedState(keepAwake = value.keepAwake, theme = theme)
    fun boundedAgent(agent: SubagentSummary) = agent.copy(title = agent.title.take(512), agentPath = agent.agentPath?.take(1024), nickname = agent.nickname?.take(128), role = agent.role?.take(128), readOnly = true)
    val selectedSubagent = value.selectedSubagent?.takeIf { it.id == value.selectedId && it.id != it.parentThreadId }?.let(::boundedAgent)
    val parentChats = mutableListOf<ParentChat>()
    var expectedParent = selectedSubagent?.parentThreadId
    var expectedChild = value.selectedId
    val visited = mutableSetOf(value.selectedId)
    for (parent in value.parentChats.takeLast(4).asReversed()) {
        val branchParent = parent.branchChildId != null && parent.branchChildId == expectedChild && parent.subagent == null
        if ((!branchParent && parent.chat.id != expectedParent) || !visited.add(parent.chat.id) || (parent.subagent != null && parent.subagent.id != parent.chat.id)) break
        parentChats.add(0, parent.copy(chat = parent.chat.copy(title = parent.chat.title.take(512)), subagent = parent.subagent?.let(::boundedAgent)))
        expectedParent = parent.subagent?.parentThreadId
        expectedChild = parent.chat.id
    }
    val questionDrafts = linkedMapOf<String, Map<String, String>>()
    val acknowledgedAnswers = linkedMapOf<String, List<AcknowledgedAnswer>>()
    val skippedQuestions = linkedMapOf<String, List<SkippedQuestion>>()
    var draftBytes = 0; var acknowledgementBytes = 0
    (listOfNotNull(value.selectedId) + value.questionDrafts.keys.toList().asReversed()).distinct().take(20).forEach { id ->
        val drafts = linkedMapOf<String, String>()
        value.questionDrafts[id].orEmpty().entries.toList().asReversed().take(12).forEach { (questionId, answer) ->
            val bounded = answer.take(4000); val bytes = WireJson.encodeToString(mapOf(id to mapOf(questionId to bounded))).toByteArray(Charsets.UTF_8).size
            if (draftBytes + bytes <= 256 * 1024) { drafts[questionId] = bounded; draftBytes += bytes }
        }
        if (drafts.isNotEmpty()) questionDrafts[id] = drafts.entries.toList().asReversed().associate { it.toPair() }
    }
    (listOfNotNull(value.selectedId) + value.acknowledgedAnswers.keys.toList().asReversed()).distinct().take(20).forEach { id ->
        val acknowledgements = mutableListOf<AcknowledgedAnswer>()
        value.acknowledgedAnswers[id].orEmpty().asReversed().take(12).forEach { answer ->
            val bytes = WireJson.encodeToString(mapOf(id to listOf(answer))).toByteArray(Charsets.UTF_8).size
            if (acknowledgementBytes + bytes <= 64 * 1024) { acknowledgements += answer; acknowledgementBytes += bytes }
        }
        if (acknowledgements.isNotEmpty()) acknowledgedAnswers[id] = acknowledgements.asReversed()
    }
    var skippedBytes = 0
    (listOfNotNull(value.selectedId) + value.skippedQuestions.keys.toList().asReversed()).distinct().take(20).forEach { id ->
        val skipped = mutableListOf<SkippedQuestion>()
        value.skippedQuestions[id].orEmpty().asReversed().distinct().take(64).forEach { question ->
            val bytes = WireJson.encodeToString(mapOf(id to listOf(question))).toByteArray(Charsets.UTF_8).size
            if (skippedBytes + bytes <= 64 * 1024) { skipped += question; skippedBytes += bytes }
        }
        if (skipped.isNotEmpty()) skippedQuestions[id] = skipped.asReversed()
    }
    val recentComposerIds = value.composerSelections.keys.toList().takeLast(20).toSet()
    val retained = value.copy(theme = theme, inactiveServers = emptyList(),
        serverName = value.serverName?.trim()?.takeIf { it.isNotEmpty() && validServerName(it) },
        pinnedProjects = value.pinnedProjects.asSequence().filter(Project::canPin).distinctBy { it.id }.take(MAX_PINNED_PROJECTS).toList(),
        pendingBranch = value.pendingBranch?.takeIf { it.sourceId.matches(Regex("[a-zA-Z0-9_-]{1,128}")) && it.request.operationId.length in 1..128 && it.request.turnId.matches(Regex("[a-zA-Z0-9_-]{1,128}")) && it.request.messageId.length in 1..512 },
        snapshots = emptyMap(), activities = emptyMap(), projectCatalogs = emptyMap(), timelines = emptyMap(),
        projects = value.projects?.takeIf { it.schemaVersion == 1 && now - it.observedAt in 0..86_400_000 },
        selectedChatSummary = value.selectedChatSummary?.takeIf { it.id == value.selectedId },
        drafts = value.drafts.mapValues { it.value.take(16_000) },
        composerSelections = value.composerSelections.filterKeys { id ->
            !value.drafts[id].isNullOrEmpty() || !value.attachments[id].isNullOrEmpty() || id in value.pendingCommands ||
                id in recentComposerIds
        },
        attachments = value.attachments.mapValues { (_, attachments) -> attachments.take(8) },
        pendingCommands = value.pendingCommands.entries.toList().takeLast(20).associate { it.toPair() },
        questionDrafts = questionDrafts, acknowledgedAnswers = acknowledgedAnswers, skippedQuestions = skippedQuestions,
        pendingAnswers = value.pendingAnswers.entries.toList().takeLast(20).associate { it.toPair() },
        pendingQueueMutations = value.pendingQueueMutations.entries.toList().takeLast(20).associate { it.toPair() },
        submittedQueueEdits = value.submittedQueueEdits.entries.filter { (id, submitted) ->
            val editor = submitted.editor
            id.length in 1..128 && editor.threadId == id && editor.itemId == editor.item.id && editor.itemId.length in 1..128 &&
                submitted.operationId.length in 1..128 && editor.contextId.length in 1..128 && editor.revision.length in 1..128 &&
                editor.text.draftProblem() == null && WireJson.encodeToString(submitted).toByteArray(Charsets.UTF_8).size <= 192 * 1024
        }.takeLast(20).associate { it.toPair() },
        messageEdits = value.messageEdits.entries.filter { (id, edit) ->
            id.length in 1..128 && edit.turnId.length in 1..128 && edit.messageId.length in 1..512 &&
                edit.text.codePointCount(0, edit.text.length) <= 16_000 && edit.recovery in setOf(null, "uncertain", "resend")
        }.takeLast(8).associate { it.toPair() },
        pendingGoals = value.pendingGoals.entries.filter { it.key.length <= 128 && it.value.operationId.length <= 128 && it.value.expectedRevision.length <= 128 && (it.value.objective?.toByteArray()?.size ?: 0) <= 16000 }.takeLast(20).associate { it.toPair() },
        pendingRenames = value.pendingRenames.filter { (id, request) -> id.matches(Regex("[a-zA-Z0-9_-]{1,128}")) && request.operationId.length == 36 && validChatName(request.name) }.entries.toList().takeLast(20).associate { it.toPair() },
        goalDrafts = value.goalDrafts.entries.filter { (id, draft) -> id.length in 1..128 && draft.contextId.length in 1..128 && draft.action in setOf("create", "edit") && draft.text.length <= MAX_GOAL_DRAFT_LENGTH && (draft.expectedRevision == null || draft.expectedRevision.length in 1..128) }.takeLast(20).associate { it.toPair() },
        parentChats = parentChats, selectedSubagent = selectedSubagent,
        historyPositions = value.historyPositions.entries.toList().takeLast(20).associate { (id, position) ->
            id to position.copy(index = position.index.coerceIn(0, 10000), offset = position.offset.coerceIn(0, 1000000), anchorKey = position.anchorKey?.take(1280)) })
    // Delivery receipts and drafts precede all disposable read caches in one disk budget.
    val cacheBudget = (5 * 1024 * 1024 - 65536 - WireJson.encodeToString(retained).toByteArray(Charsets.UTF_8).size).coerceIn(0, 4 * 1024 * 1024)
    val kept = linkedMapOf<String, Snapshot>(); val activities = linkedMapOf<String, ActivitySnapshot>(); val catalogs = linkedMapOf<String, CatalogSnapshot>(); val timelines = linkedMapOf<String, TimelineSnapshot>()
    var size = 0
    fun fits(encoded: String): Boolean {
        val bytes = encoded.toByteArray(Charsets.UTF_8).size
        if (size + bytes > cacheBudget) return false
        size += bytes; return true
    }
    val validHistory = value.snapshots.filter { (id, snapshot) -> now - snapshot.storedAt in 0..86_400_000 && snapshot.page.schemaVersion == 1 && snapshot.page.threadId == id }
    val validActivity = value.activities.filter { (id, snapshot) -> now - snapshot.storedAt in 0..86_400_000 && snapshot.page.schemaVersion == 1 && snapshot.page.threadId == id }
    val validTimelines = value.timelines.filter { (id, snapshot) -> now - snapshot.storedAt in 0..86_400_000 && runCatching { validateTimeline(snapshot.page, id, snapshot.page.turnId) }.isSuccess }
    val chatOrder = (validHistory.map { it.key to it.value.storedAt } + validActivity.map { it.key to it.value.storedAt } + validTimelines.map { it.key to it.value.storedAt }).sortedByDescending { it.second }.map { it.first }.distinct()
    val chatIds = (listOfNotNull(value.selectedId?.takeIf { it in chatOrder }) + chatOrder).distinct().take(20)
    chatIds.forEach { id ->
        validTimelines[id]?.let { snapshot -> if (fits(WireJson.encodeToString(snapshot))) timelines[id] = snapshot }
        validActivity[id]?.let { snapshot ->
            val bounded = snapshot.copy(page = snapshot.page.copy(items = snapshot.page.items.takeLast(20), participants = snapshot.page.participants.take(20),
                progress = snapshot.page.progress?.let { it.copy(text = it.text.take(240)) }))
            if (fits(WireJson.encodeToString(bounded))) activities[id] = bounded
        }
        validHistory[id]?.let { snapshot ->
            val bounded = snapshot.copy(page = snapshot.page.copy(turns = snapshot.page.turns.takeLast(10)))
            if (fits(WireJson.encodeToString(bounded))) kept[id] = bounded
        }
    }
    val validCatalogs = value.projectCatalogs.filter { (_, snapshot) -> now - snapshot.storedAt in 0..86_400_000 && snapshot.page.schemaVersion == 1 }
    val projectOrder = validCatalogs.entries.sortedByDescending { it.value.storedAt }.map { it.key }
    (listOfNotNull(value.selectedProjectId?.takeIf { it in validCatalogs }) + projectOrder).distinct().take(20).forEach { id ->
        val snapshot = validCatalogs.getValue(id)
        val bounded = snapshot.copy(page = snapshot.page.copy(recent = snapshot.page.recent.take(10)))
        if (fits(WireJson.encodeToString(bounded))) catalogs[id] = bounded
    }
    return retained.copy(snapshots = kept, activities = activities, projectCatalogs = catalogs, timelines = timelines)
}

fun mergeOlder(current: HistoryPage, older: HistoryPage): HistoryPage {
    require(current.threadId == older.threadId)
    return current.copy(turns = (older.turns + current.turns).distinctBy { it.id }, nextCursor = older.nextCursor)
}
fun mergeLatest(current: HistoryPage?, latest: HistoryPage, reset: Boolean): HistoryPage {
    if (reset || current == null || current.threadId != latest.threadId || current.turns.size <= 10) return latest
    val replacements = latest.turns.associateBy { it.id }
    val oldIds = current.turns.map { it.id }.toSet()
    return latest.copy(turns = current.turns.map { replacements[it.id] ?: it } + latest.turns.filter { it.id !in oldIds }, nextCursor = current.nextCursor)
}

@Serializable data class ContextUsage(val usedTokens: Long? = null, val contextWindow: Long? = null, val remainingTokens: Long? = null,
    val usedPercent: Double? = null, val unavailableReason: String? = null, val savedAt: Long? = null)
@Serializable data class LimitWindow(val remainingPercent: Double, val windowDurationMins: Long? = null, val resetsAt: Long? = null)
@Serializable data class LimitBucket(val id: String, val name: String, val primary: LimitWindow? = null, val secondary: LimitWindow? = null)
@Serializable data class SessionStatusPage(val schemaVersion: Int = 1, val threadId: String, val context: ContextUsage, val limits: List<LimitBucket> = emptyList(), val limitsUnavailableReason: String? = null, val truncated: Boolean = false, val observedAt: Long)
