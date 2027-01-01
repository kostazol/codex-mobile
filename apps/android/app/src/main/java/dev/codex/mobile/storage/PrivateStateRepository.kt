package dev.codex.mobile

import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.CoroutineDispatcher
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.NonCancellable
import kotlinx.coroutines.currentCoroutineContext
import kotlinx.coroutines.ensureActive
import kotlinx.coroutines.withContext
import kotlinx.coroutines.sync.Mutex
import kotlinx.coroutines.sync.withLock

internal data class StoredSession(val origin: String, val session: Session?, val pendingRefreshId: String?,
    val address: String = origin)

/** Authorization cannot mutate drafts, navigation or operation receipts. */
internal interface SessionPersistence {
    val credentials: StoredSession
    fun reserveRefresh(origin: String, operationId: String)
    fun observeCapabilities(capabilities: Capabilities): Session
    suspend fun flush(verify: () -> Unit)
    suspend fun commitRefresh(origin: String, session: Session, verify: () -> Unit)
    suspend fun commitPair(origin: String, session: Session, verify: () -> Unit)
    suspend fun commitServerAddress(origin: String, address: String, session: Session, verify: () -> Unit)
    fun savedConnection(origin: String): StoredSession?
    suspend fun selectServer(origin: String, verify: () -> Unit)
}

/** Owns the existing private schema and serializes all commits to its one file. */
internal class PrivateStateRepository(private val store: PrivateStore, private val now: () -> Long,
    private val computationDispatcher: CoroutineDispatcher) : SessionPersistence, TimelineStorage, HistoryStorage, ActivityStorage, CommandStorage, QueueStorage, AttachmentStorage, GoalStorage, QuestionStorage, ProjectStorage, ChatRenameStorage {
    constructor(store: PrivateStore, now: () -> Long) : this(store, now, Dispatchers.Default)
    private val gate = Mutex()
    private var revision = 0L
    private var restoreBlocked = false
    var value = SavedState()
        set(next) { field = next; revision++ }

    suspend fun restore(): SavedState {
        val before = revision
        restoreBlocked = true
        val loaded = store.load()
        currentCoroutineContext().ensureActive()
        if (before != revision) throw CancellationException("Private state was replaced during restore.")
        val restored = withContext(computationDispatcher) { boundSavedState(loaded, now()) }
        currentCoroutineContext().ensureActive()
        if (before != revision) throw CancellationException("Private state was replaced during restore.")
        value = restored
        restoreBlocked = false
        return restored
    }

    override val credentials get() = value.storedSession()
    override fun historySnapshot(threadId: String): Snapshot? {
        val snapshot = value.snapshots[threadId] ?: return null
        if (now() - snapshot.storedAt in 0..86_400_000) return snapshot
        value = value.copy(snapshots = value.snapshots - threadId); return null
    }
    override fun activitySnapshot(threadId: String): ActivitySnapshot? {
        val snapshot = value.activities[threadId] ?: return null
        if (now() - snapshot.storedAt in 0..86_400_000) return snapshot
        value = value.copy(activities = value.activities - threadId); return null
    }
    private var serverSelection = 0L
    private fun readIdentity() = serverSelection to credentials.let { listOf(it.origin, it.address, it.session?.serverId, it.session?.accountEpoch, it.session?.deviceId) }
    private suspend fun admitReadCache(build: (SavedState) -> SavedState) {
        val identity = readIdentity()
        while (true) {
            currentCoroutineContext().ensureActive()
            if (readIdentity() != identity) return
            val before = value
            val candidate = build(before)
            // Share cache byte/count/expiry rules without processing durable user data.
            // Memory has an absolute four-MiB cache budget; disk additionally reserves
            // room for the current durable payload within its five-MiB file budget.
            val reads = SavedState(selectedId = candidate.selectedId, snapshots = candidate.snapshots,
                activities = candidate.activities, projectCatalogs = candidate.projectCatalogs, timelines = candidate.timelines)
            val retained = withContext(computationDispatcher) { boundSavedState(reads, now()) }
            currentCoroutineContext().ensureActive()
            if (readIdentity() != identity) return
            val latest = value
            // Rebase concurrent cache results; unrelated drafts/credential refreshes
            // must neither be overwritten nor cause repeated loss of the other cache.
            if (latest.selectedId != before.selectedId || latest.snapshots !== before.snapshots || latest.activities !== before.activities ||
                latest.projectCatalogs !== before.projectCatalogs || latest.timelines !== before.timelines) continue
            value = latest.copy(snapshots = retained.snapshots, activities = retained.activities,
                projectCatalogs = retained.projectCatalogs, timelines = retained.timelines)
            return
        }
    }
    override suspend fun rememberActivity(threadId: String, page: ActivityPage) = admitReadCache {
        it.copy(activities = it.activities + (threadId to ActivitySnapshot(page, now(), ACTIVITY_PROJECTION_VERSION)))
    }
    override suspend fun rememberHistory(threadId: String, page: HistoryPage) = admitReadCache {
        val changes = it.snapshots[threadId]?.speedChanges.orEmpty()
        it.copy(snapshots = it.snapshots + (threadId to Snapshot(page, now(), HISTORY_PROJECTION_VERSION, changes)))
    }
    override fun forgetHistory(threadId: String) { value = value.copy(snapshots = value.snapshots - threadId, activities = value.activities - threadId) }
    override fun attachments(threadId: String?) = value.attachments[threadId].orEmpty()
    override fun removeAttachment(threadId: String, attachmentId: String) {
        value = value.copy(attachments = value.attachments + (threadId to attachments(threadId).filterNot { it.id == attachmentId }))
    }
    override suspend fun commitAttachment(threadId: String, attachment: Attachment, verify: () -> Unit) {
        fun append(current: SavedState): SavedState {
            val existing = current.attachments[threadId].orEmpty()
            val same = existing.find { it.id == attachment.id }
            require(same == null || same == attachment) { "Attachment metadata changed." }
            return if (same != null) current else current.copy(attachments = current.attachments + (threadId to existing + attachment))
        }
        commit(verify, ::append) { latest, _ -> append(latest) }
    }
    override fun pendingCommand(threadId: String?) = value.pendingCommands[threadId]
    override val pendingCommandCount get() = value.pendingCommands.size
    override fun reserveCommand(threadId: String, pending: PendingCommand) { value = value.copy(pendingCommands = value.pendingCommands + (threadId to pending)) }
    override fun markCommandUncertain(threadId: String, pending: PendingCommand) {
        val current = value.pendingCommands[threadId]
        if (current != null && (current.operationId != pending.operationId || current.action != pending.action || current.message != pending.message)) throw CancellationException("The command reservation changed.")
        value = value.copy(pendingCommands = value.pendingCommands + (threadId to pending.copy(uncertain = true)))
    }
    override fun removeCommand(threadId: String, operationId: String) {
        if (value.pendingCommands[threadId]?.operationId == operationId) value = value.copy(pendingCommands = value.pendingCommands - threadId)
    }
    override fun acceptCommand(threadId: String, pending: PendingCommand) {
        value = acceptedCommand(value, threadId, pending)
    }
    override suspend fun commitAcceptedCommand(threadId: String, pending: PendingCommand, verify: () -> Unit) {
        fun accept(current: SavedState) = acceptedCommand(current, threadId, pending)
        commit(verify, ::accept) { latest, _ -> accept(latest) }
    }
    private fun acceptedCommand(state: SavedState, threadId: String, pending: PendingCommand): SavedState {
        val current = state.pendingCommands[threadId]
        if (current?.operationId != pending.operationId || current.action != pending.action || current.message != pending.message) throw CancellationException("The command reservation changed.")
        val selection = state.composerSelections[threadId]
        val sent = pending.message
        val consumed = pending.action == "send" && sent?.model != null && sent.predictionTurnId == null &&
            selection != null && selection.model == sent.model && selection.effort == sent.effort
        return state.copy(pendingCommands = state.pendingCommands - threadId,
            composerSelections = if (consumed) state.composerSelections + (threadId to selection!!.copy(pendingModelChoice = false)) else state.composerSelections,
            drafts = if (pending.action == "send" && state.drafts[threadId] == pending.message!!.text) state.drafts - threadId else state.drafts,
            attachments = if (pending.action == "send") state.attachments + (threadId to state.attachments[threadId].orEmpty().filterNot { it.id in pending.message!!.attachmentIds }) else state.attachments)
    }
    override fun pendingQueueMutation(threadId: String?) = value.pendingQueueMutations[threadId]
    override fun submittedQueueEdit(threadId: String?) = value.submittedQueueEdits[threadId]
    override val pendingQueueMutationCount get() = value.pendingQueueMutations.size
    override suspend fun reserveQueueMutation(threadId: String, pending: PendingQueueMutation,
        submitted: () -> SubmittedQueueEdit?, verify: () -> Unit): Boolean = gate.withLock {
        check(!restoreBlocked) { "Private state must be restored before writing." }
        currentCoroutineContext().ensureActive()
        verify()
        val existing = pendingQueueMutation(threadId)
        if (existing != null && existing != pending) throw CancellationException("The queue reservation changed.")
        if (existing == null && pendingQueueMutationCount >= 20) return@withLock false
        val previousEdit = submittedQueueEdit(threadId)
        val correction = submitted()
        if (correction != null) {
            require(existing == null && correction.operationId == pending.request.operationId && pending.request.action == "edit" &&
                correction.editor.threadId == threadId && correction.editor.itemId == pending.request.itemId &&
                correction.editor.revision == pending.request.expectedRevision && correction.editor.text == pending.request.text)
            if (previousEdit == null && value.submittedQueueEdits.size >= 20) return@withLock false
        }

        // Retain the exact operation for retry if a storage failure is ambiguous.
        if (existing == null) value = value.copy(pendingQueueMutations = value.pendingQueueMutations + (threadId to pending),
            submittedQueueEdits = if (correction != null) value.submittedQueueEdits + (threadId to correction) else value.submittedQueueEdits)
        try {
            store.save(value)
        } catch (_: PrivateStateCapacityException) {
            currentCoroutineContext().ensureActive()
            verify()
            if (existing == null) {
                removeQueueMutation(threadId, pending.request.operationId)
                if (correction != null && submittedQueueEdit(threadId) == correction) {
                    value = value.copy(submittedQueueEdits = if (previousEdit != null) value.submittedQueueEdits + (threadId to previousEdit)
                        else value.submittedQueueEdits - threadId)
                }
            }
            return@withLock false
        }
        currentCoroutineContext().ensureActive()
        verify()
        true
    }
    override suspend fun commitReconciledQueueMutation(threadId: String, pending: PendingQueueMutation, confirmed: Boolean, verify: () -> Unit) {
        fun settle(state: SavedState): SavedState {
            if (state.pendingQueueMutations[threadId] != pending) throw CancellationException("The queue reservation changed.")
            val correction = state.submittedQueueEdits[threadId]?.takeIf { it.operationId == pending.request.operationId }
            val edits = when {
                correction == null -> state.submittedQueueEdits
                confirmed -> state.submittedQueueEdits - threadId
                else -> state.submittedQueueEdits + (threadId to correction.copy(editor = correction.editor.copy(originalChanged = true, recoveryRequired = true)))
            }
            return state.copy(pendingQueueMutations = state.pendingQueueMutations - threadId, submittedQueueEdits = edits)
        }
        commit(verify, ::settle) { latest, _ -> settle(latest) }
    }
    override suspend fun discardSubmittedQueueEdit(threadId: String, contextId: String, verify: () -> Unit) {
        fun discard(state: SavedState): SavedState = if (state.submittedQueueEdits[threadId]?.editor?.contextId == contextId)
            state.copy(submittedQueueEdits = state.submittedQueueEdits - threadId) else state
        commit(verify, ::discard) { latest, _ -> discard(latest) }
    }
    override fun removeQueueMutation(threadId: String, operationId: String) {
        if (value.pendingQueueMutations[threadId]?.request?.operationId == operationId) value = value.copy(pendingQueueMutations = value.pendingQueueMutations - threadId)
    }
    override fun markQueueMutationUncertain(threadId: String, pending: PendingQueueMutation) {
        val current = value.pendingQueueMutations[threadId]
        if (current != null && current.request != pending.request) throw CancellationException("The queue reservation changed.")
        value = value.copy(pendingQueueMutations = value.pendingQueueMutations + (threadId to pending.copy(uncertain = true)))
    }
    override fun pendingGoal(threadId: String) = value.pendingGoals[threadId]
    override val pendingGoalCount get() = value.pendingGoals.size
    override fun setPendingGoal(threadId: String, request: GoalMutation?) {
        value = value.copy(pendingGoals = if (request == null) value.pendingGoals - threadId else value.pendingGoals + (threadId to request))
    }
    override fun goalDraft(threadId: String) = value.goalDrafts[threadId]
    override fun setGoalDraft(threadId: String, draft: GoalComposerDraft?) {
        value = value.copy(goalDrafts = if (draft == null) value.goalDrafts - threadId else value.goalDrafts + (threadId to draft))
    }
    override fun pendingAnswer(threadId: String) = value.pendingAnswers[threadId]
    override val pendingAnswerCount get() = value.pendingAnswers.size
    override fun setPendingAnswer(threadId: String, answer: PendingAnswer?) {
        value = value.copy(pendingAnswers = if (answer == null) value.pendingAnswers - threadId else value.pendingAnswers + (threadId to answer))
    }
    override fun questionDrafts(threadId: String) = value.questionDrafts[threadId].orEmpty()
    override fun setQuestionDrafts(threadId: String, drafts: Map<String, String>) {
        value = value.copy(questionDrafts = if (drafts.isEmpty()) value.questionDrafts - threadId else value.questionDrafts + (threadId to drafts))
    }
    override fun skippedQuestions(threadId: String) = value.skippedQuestions[threadId].orEmpty()
    override fun setSkippedQuestions(threadId: String, skipped: List<SkippedQuestion>) {
        val updated = (value.skippedQuestions - threadId) + (threadId to skipped)
        value = value.copy(skippedQuestions = updated.entries.toList().takeLast(20).associate { it.toPair() })
    }
    override fun acknowledgedAnswers(threadId: String) = value.acknowledgedAnswers[threadId].orEmpty()
    override fun acceptAnswer(threadId: String, drafts: Map<String, String>, acknowledged: List<AcknowledgedAnswer>) {
        value = value.copy(pendingAnswers = value.pendingAnswers - threadId,
            questionDrafts = if (drafts.isEmpty()) value.questionDrafts - threadId else value.questionDrafts + (threadId to drafts),
            acknowledgedAnswers = value.acknowledgedAnswers + (threadId to acknowledged))
    }
    override var projects: ProjectPage?
        get() = value.projects
        set(page) { value = value.copy(projects = page) }
    override var selectedProjectId: String?
        get() = value.selectedProjectId
        set(id) { value = value.copy(selectedProjectId = id) }
    override var pendingCreation: CreateThreadRequest?
        get() = value.pendingCreation
        set(request) { value = value.copy(pendingCreation = request) }
    override val catalog get() = value.catalog
    override fun pendingRename(id: String) = value.pendingRenames[id]
    override fun setPendingRename(id: String, request: RenameThreadRequest?) {
        check(request == null || id in value.pendingRenames || value.pendingRenames.size < 20)
        value = value.copy(pendingRenames = if (request == null) value.pendingRenames - id else value.pendingRenames + (id to request))
    }
    override fun acceptRename(id: String, name: String) {
        value = value.copy(
            selectedChatSummary = value.selectedChatSummary?.renamed(id, name),
            catalog = value.catalog?.renamed(id, name),
            projectCatalogs = value.projectCatalogs.mapValues { (_, snapshot) -> snapshot.copy(page = snapshot.page.renamed(id, name)) },
            parentChats = value.parentChats.map { parent -> parent.copy(chat = parent.chat.renamed(id, name)) })
    }
    override fun projectChats(projectId: String) = value.projectCatalogs[projectId]
    override fun rememberProjectChats(projectId: String, snapshot: CatalogSnapshot) {
        value = value.copy(projectCatalogs = value.projectCatalogs + (projectId to snapshot))
    }
    override fun acceptCreation(projectId: String, catalog: ChatPage, folder: CatalogSnapshot) {
        value = value.copy(pendingCreation = null, catalog = catalog, projectCatalogs = value.projectCatalogs + (projectId to folder))
    }
    override fun latestTimeline(threadId: String?) = value.timelines[threadId]
    override fun rememberTimeline(threadId: String, page: TimelinePage) {
        value = value.copy(timelines = ((value.timelines - threadId) + (threadId to TimelineSnapshot(page, now(), TIMELINE_PROJECTION_VERSION))).entries.toList().takeLast(20).associate { it.toPair() })
    }
    fun readingPosition(threadId: String?, history: HistoryPage?): HistoryPosition {
        val position = value.historyPositions[threadId] ?: return HistoryPosition()
        if (history == null) return HistoryPosition()
        if (position.anchorKey != null) return position
        val activity = value.activities[threadId]?.page
        val separateActivity = activity != null && history.turns.none { it.id == activity.turnId } && (activity.items.isNotEmpty() || activity.truncated)
        val rows = history.turns.size + (if (history.nextCursor != null) 1 else 0) + (if (separateActivity) 1 else 0)
        return position.takeIf { it.index < rows } ?: HistoryPosition()
    }
    fun rememberReadingPosition(threadId: String, index: Int, offset: Int, followLatest: Boolean, anchorKey: String?, expandedWork: List<String>?): HistoryPosition? {
        if (threadId != value.selectedId && value.parentChats.none { it.chat.id == threadId }) return null
        val groups = (expandedWork ?: value.historyPositions[threadId]?.expandedWork.orEmpty()).filter { isHistoryDisclosureKey(it) && it.length <= 1280 }.distinct().takeLast(20)
        val position = HistoryPosition(index.coerceIn(0, 10000), offset.coerceIn(0, 1000000), followLatest, anchorKey?.take(1280), groups)
        if (value.historyPositions[threadId] == position) return null
        value = value.copy(historyPositions = ((value.historyPositions - threadId) + (threadId to position)).entries.toList().takeLast(20).associate { it.toPair() })
        return position
    }
    override fun reserveRefresh(origin: String, operationId: String) {
        value = value.updateCredentials(origin) { it.copy(pendingRefreshId = operationId) }
    }
    override fun observeCapabilities(capabilities: Capabilities): Session {
        val session = requireNotNull(value.session).copy(capabilities = capabilities)
        value = value.copy(session = session)
        return session
    }

    suspend fun renameServer(origin: String, rawName: String) {
        val trimmed = rawName.trim()
        require(validServerName(trimmed))
        val name = trimmed.ifEmpty { null }
        fun rename(current: SavedState): SavedState {
            if (current.serverUrl == origin && current.session != null) return current.copy(serverName = name)
            return current.copy(inactiveServers = current.inactiveServers.map { profile ->
                if (profile.serverUrl == origin) profile.copy(serverName = name) else profile
            })
        }
        currentCoroutineContext().ensureActive()
        withContext(NonCancellable) {
            commit({}, { original ->
                require(origin in original.serverOrigins())
                rename(original)
            }) { latest, _ -> rename(latest) }
        }
    }

    suspend fun persist() = flush { }
    override suspend fun flush(verify: () -> Unit) = gate.withLock {
        check(!restoreBlocked) { "Private state must be restored before writing." }
        currentCoroutineContext().ensureActive(); verify()
        store.save(value)
        currentCoroutineContext().ensureActive(); verify()
    }

    private suspend fun commit(verify: () -> Unit, build: (SavedState) -> SavedState, publish: (SavedState, SavedState) -> SavedState) = gate.withLock {
        check(!restoreBlocked) { "Private state must be restored before writing." }
        currentCoroutineContext().ensureActive(); verify()
        var candidate = build(value)
        while (true) {
            store.save(candidate)
            currentCoroutineContext().ensureActive(); verify()
            val latest = publish(value, candidate)
            if (latest == candidate) { value = latest; break }
            // Commit intervening private edits before publishing a credential or
            // attachment result; owner activation can cancel deferred saves.
            candidate = latest
        }
    }

    suspend fun commitNewChatDraft(expected: NewChatDraft?, draft: NewChatDraft?, verify: () -> Unit = {},
        acceptedDestination: LastMobileDestination? = null) {
        val id = (expected ?: requireNotNull(draft)).id
        fun update(state: SavedState): SavedState {
            if (state.newChatDrafts[id] != expected) throw CancellationException("The new chat draft changed.")
            if (draft != null && state.newChatProfile(draft.destination.origin)?.let(draft.destination::matches) != true)
                throw CancellationException("The selected PC pairing changed.")
            val retained = if (draft != null) state.newChatDrafts + (id to draft) else state.newChatDrafts - id
            val next = state.copy(newChatDrafts = retained)
            if (acceptedDestination == null) return next
            val sent = requireNotNull(expected)
            val thread = requireNotNull(sent.thread)
            val chat = thread.copy(title = sent.previewTitle.ifBlank { thread.title }, updatedAt = acceptedDestination.sentAt)
            val shortcut = NewChatShortcut(sent.destination.copy(sourceThreadId = null), chat)
            val shortcuts = next.newChatShortcuts + (sent.id to shortcut)
            return next.copy(newChatShortcuts = shortcuts).recordMobileDestination(acceptedDestination).rememberFirstMessageChoice(sent)
        }
        commit(verify, ::update) { latest, _ -> update(latest) }
    }

    private fun SavedState.rememberFirstMessageChoice(sent: NewChatDraft): SavedState {
        // Receipt recovery must use the exact request, even if the catalog changed.
        val message = requireNotNull(sent.message)
        val choice = completeDraftChoice(message.model, message.effort) ?: return this
        val threadId = requireNotNull(sent.thread).id
        if (sent.destination.matches(this)) return rememberCreatedChatChoice(threadId, choice)
        return copy(inactiveServers = inactiveServers.map {
            if (sent.destination.matches(it)) it.rememberCreatedChatChoice(threadId, choice) else it
        })
    }

    private fun SavedState.updateCredentials(origin: String, update: (SavedState) -> SavedState): SavedState {
        if (serverUrl == origin && session != null) return update(this)
        return copy(inactiveServers = inactiveServers.map { if (it.serverUrl == origin) update(it) else it })
    }

    override suspend fun commitRefresh(origin: String, session: Session, verify: () -> Unit) {
        fun refresh(state: SavedState) = state.updateCredentials(origin) { it.copy(session = session, pendingRefreshId = null) }
        commit(verify, ::refresh) { latest, _ -> refresh(latest) }
    }

    private suspend fun activate(verify: () -> Unit, select: (SavedState) -> SavedState) {
        fun activateProfile(state: SavedState) = state.activateServer(select(state))
        commit(verify, ::activateProfile) { latest, _ -> activateProfile(latest) }
        serverSelection++
    }

    override suspend fun commitPair(origin: String, session: Session, verify: () -> Unit) =
        activate(verify) { SavedState(serverUrl = origin, session = session) }

    override suspend fun commitServerAddress(origin: String, address: String, session: Session, verify: () -> Unit) {
        fun change(state: SavedState) = state.updateCredentials(origin) {
            it.copy(serverAddress = address.takeUnless { value -> value == origin }, session = session, pendingRefreshId = null)
        }
        commit(verify, ::change) { latest, _ -> change(latest) }
    }

    private fun SavedState.storedSession() = StoredSession(serverUrl, session, pendingRefreshId, connectionAddress)

    override fun savedConnection(origin: String): StoredSession? = value.inactiveServers.find { it.serverUrl == origin }
        ?.storedSession()

    override suspend fun selectServer(origin: String, verify: () -> Unit) =
        activate(verify) { state -> requireNotNull(state.inactiveServers.find { it.serverUrl == origin }) }
}
