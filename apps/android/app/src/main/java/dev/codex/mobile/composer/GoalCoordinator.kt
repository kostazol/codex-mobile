package dev.codex.mobile

import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.CoroutineStart
import kotlinx.coroutines.Job
import kotlinx.coroutines.currentCoroutineContext
import kotlinx.coroutines.launch
import java.util.UUID

internal interface GoalStorage {
    fun pendingGoal(threadId: String): GoalMutation?
    val pendingGoalCount: Int
    fun setPendingGoal(threadId: String, request: GoalMutation?)
    fun goalDraft(threadId: String): GoalComposerDraft?
    fun setGoalDraft(threadId: String, draft: GoalComposerDraft?)
}

internal data class GoalContext(
    val threadId: String?,
    val selection: Int,
    val visible: Boolean,
    val isSubagent: Boolean,
    val queueEditing: Boolean,
    val commandPending: Boolean
)

internal data class GoalView(
    val goalPage: GoalPage? = null,
    val goalBusy: Boolean = false,
    val goalError: String? = null,
    val goalErrorCode: String? = null,
    val goalPending: Boolean = false,
    val goalVisible: Boolean = false,
    val goalEditor: GoalComposerDraft? = null,
    val goalReplacementVisible: Boolean = false
)

internal class GoalCoordinator(
    private val sessions: AuthorizedSession,
    private val storage: GoalStorage,
    private val scope: CoroutineScope,
    private val context: () -> GoalContext,
    private val canSubmit: () -> Boolean,
    private val persistLatest: suspend () -> Unit,
    private val scheduleSave: () -> Unit,
    private val resetDictation: () -> Unit,
    private val activityChanged: () -> Unit,
    private val changed: (GoalView) -> Unit
) {
    private var owner = Any()
    private var readGeneration = 0
    private val goalJobs = mutableMapOf<String, Job>()
    private var view = GoalView()
        set(value) { field = value; changed(value) }

    fun clear(except: Job?) {
        owner = Any()
        val retired = goalJobs.values.toList()
        goalJobs.clear()
        retired.filter { it != except }.forEach { it.cancel() }
        view = GoalView()
    }

    fun select(threadId: String?) {
        view = GoalView(
            goalPending = threadId != null && storage.pendingGoal(threadId) != null,
            goalEditor = threadId?.let(storage::goalDraft)?.takeIf { it.active }
        )
    }

    fun background() { view = view.copy(goalPage = null, goalBusy = false) }

    fun invalidateOwnership() {
        if (view.goalPage == null && !view.goalVisible && view.goalEditor == null && !view.goalBusy) return
        invalidateObservedGoal()
    }

    fun invalidateObservedGoal() {
        // A goal response sampled before this activity transition cannot restore older actions.
        readGeneration++
        view = view.copy(goalPage = null)
        if (context().visible) refreshGoal()
    }

    fun editDraft(value: String) {
        val id = context().threadId ?: return
        val current = view.goalEditor ?: return
        if (view.goalBusy || view.goalPending || value.length > MAX_GOAL_DRAFT_LENGTH) return
        val draft = current.copy(text = value)
        storage.setGoalDraft(id, draft)
        view = view.copy(goalEditor = draft)
        scheduleSave()
    }

    fun openGoal() { if (context().threadId != null) { view = view.copy(goalVisible = true); refreshGoal() } }
    fun closeGoal() { view = view.copy(goalVisible = false) }
    fun beginGoalComposer(edit: Boolean, messageDraft: String) {
        if (!edit && messageDraft.draftProblem() != null) return
        val current = view; val id = context().threadId ?: return
        if (context().isSubagent || context().queueEditing || current.goalBusy || (storage.pendingGoal(id) != null) || context().commandPending) return
        val page = current.goalPage?.takeIf { it.threadId == id }
        val draft = if (edit) {
            val goal = page?.goal ?: return
            if ("edit" !in page.actions) return
            GoalComposerDraft(UUID.randomUUID().toString(), "edit", goal.objective, page.revision)
        } else {
            GoalComposerDraft(UUID.randomUUID().toString(), text = messageDraft)
        }
        resetDictation()
        storage.setGoalDraft(id, draft)
        view = view.copy(goalEditor = draft, goalVisible = false, goalReplacementVisible = false, goalError = null, goalErrorCode = null)
        scheduleSave(); refreshGoal()
    }
    fun cancelGoalComposer() {
        val id = context().threadId ?: return
        resetDictation()
        val retained = storage.goalDraft(id)?.takeIf { (storage.pendingGoal(id) != null) }?.copy(active = false)
        storage.setGoalDraft(id, retained)
        view = view.copy(goalEditor = null, goalReplacementVisible = false, goalError = null, goalErrorCode = null)
        scheduleSave()
    }
    fun reviewGoalComposer() {
        val current = view; val id = context().threadId ?: return
        val draft = current.goalEditor ?: return; val page = current.goalPage?.takeIf { it.threadId == id } ?: return
        if (current.goalBusy || current.goalPending || context().isSubagent || (if (draft.action == "edit") "edit" !in page.actions else !page.canCreate && "edit" !in page.actions)) return
        val reviewed = draft.copy(expectedRevision = page.revision)
        storage.setGoalDraft(id, reviewed)
        view = view.copy(goalEditor = reviewed, goalReplacementVisible = false, goalError = null, goalErrorCode = null); scheduleSave()
    }
    fun dismissGoalReplacement() { view = view.copy(goalReplacementVisible = false) }
    fun submitGoalComposer(replaceConfirmed: Boolean = false) {
        val current = view; val draft = current.goalEditor ?: return
        if (!canSubmit()) return
        val page = current.goalPage!!
        if (draft.action == "create" && page.goal != null && !replaceConfirmed) { view = view.copy(goalReplacementVisible = true); return }
        view = view.copy(goalReplacementVisible = false)
        mutateGoal(if (draft.action == "create" && page.goal != null) "edit" else draft.action, draft.text, draft.expectedRevision)
    }
    fun refreshGoal() {
        val id = context().threadId ?: return
        if (goalJobs[id]?.isActive == true) return
        val generation = context().selection; val epoch = owner; val requestGeneration = readGeneration
        view = view.copy(goalPage = null, goalBusy = true, goalError = null, goalErrorCode = null, goalPending = (storage.pendingGoal(id) != null))
        val job = scope.launch(start = CoroutineStart.LAZY) {
            val running = currentCoroutineContext()[Job]
            fun ownsJob() = epoch === owner && goalJobs[id] === running
            fun currentRead() = generation == context().selection && context().threadId == id && requestGeneration == readGeneration
            try {
                val page = sessions.authorized { this.goal(it, id) }
                require(page.threadId == id && page.revision.isNotBlank() && page.revision.length <= 128 && page.actions.all { it in setOf("edit", "pause", "resume", "remove") } && (page.goal?.objective?.toByteArray()?.size ?: 0) <= 16000)
                if (ownsJob() && currentRead()) {
                    val draft = view.goalEditor?.let { if (it.expectedRevision == null) it.copy(expectedRevision = page.revision) else it }
                    if (draft != null) { storage.setGoalDraft(id, draft); scheduleSave() }
                    view = view.copy(goalPage = page, goalEditor = draft)
                }
            } catch (error: Exception) {
                if (error is CancellationException) throw error
                if (ownsJob() && currentRead()) view = view.copy(goalError = error.message ?: "Goal could not be refreshed.", goalErrorCode = (error as? ApiFailure)?.code)
            } finally { if (ownsJob()) {
                goalJobs.remove(id)
                if (currentRead()) view = view.copy(goalBusy = false)
                else if (context().visible && context().threadId == id) { view = view.copy(goalBusy = false); refreshGoal() }
            } }
        }
        goalJobs[id] = job
        job.start()
    }
    fun mutateGoal(action: String, objective: String? = null, expectedRevision: String? = null) {
        val id = context().threadId ?: return
        val page = view.goalPage?.takeIf { it.threadId == id } ?: return
        if (expectedRevision != null && expectedRevision != page.revision) { view = view.copy(goalError = "The goal changed while editing. Your draft is preserved; review the current goal before saving.", goalErrorCode = null); return }
        val available = if (action == "create") page.canCreate && page.goal == null else action in page.actions
        if (context().isSubagent || view.goalBusy || (storage.pendingGoal(id) != null) || !available || storage.pendingGoalCount >= 20) return
        if (action in setOf("edit", "create") && (objective.isNullOrBlank() || objective.toByteArray().size > 16000)) return
        val request = GoalMutation(UUID.randomUUID().toString(), page.revision, action, objective?.trim())
        storage.setPendingGoal(id, request)
        sendGoal(id, request)
    }
    fun retryGoal() { val id = context().threadId ?: return; storage.pendingGoal(id)?.let { sendGoal(id, it) } }
    fun reviewedGoal() {
        val id = context().threadId ?: return
        if (view.goalBusy || view.goalPage?.threadId != id) return
        storage.setPendingGoal(id, null)
        view = view.copy(goalPending = false, goalError = null, goalErrorCode = null); scheduleSave()
    }
    private fun sendGoal(id: String, request: GoalMutation) {
        if (goalJobs[id]?.isActive == true || context().isSubagent) return
        val generation = context().selection; val epoch = owner
        view = view.copy(goalBusy = true, goalPending = true, goalError = null, goalErrorCode = null)
        val job = scope.launch(start = CoroutineStart.LAZY) {
            val running = currentCoroutineContext()[Job]
            fun ownsJob() = epoch === owner && goalJobs[id] === running
            var failure: String? = null
            var failureCode: String? = null
            try {
                persistLatest() // The operation ID survives process death before dispatch.
                if (!ownsJob()) return@launch
                val receipt = sessions.authorized { this.mutateGoal(it, id, request) }
                require(receipt.operationId == request.operationId && receipt.action == "settings" && receipt.status == "accepted") { "The goal change could not be confirmed. Refresh and review it." }
                if (!ownsJob()) return@launch
                storage.setPendingGoal(id, null); persistLatest()
                if (!ownsJob()) return@launch
                val draft = storage.goalDraft(id)
                if (request.action in setOf("create", "edit") && draft != null && draft.text.trim() == request.objective && draft.expectedRevision == request.expectedRevision) {
                    storage.setGoalDraft(id, null); persistLatest()
                    if (!ownsJob()) return@launch
                    if (context().threadId == id && view.goalEditor?.contextId == draft.contextId) view = view.copy(goalEditor = null, goalReplacementVisible = false)
                }
                if (request.action == "remove" && context().threadId == id) view = view.copy(goalVisible = false)
            } catch (error: Exception) {
                if (error is CancellationException) throw error
                if (!ownsJob()) return@launch
                failure = error.message ?: "The goal change could not be confirmed. Refresh and review it."
                failureCode = (error as? ApiFailure)?.code
                if (error is ApiFailure && error.status in 400..499 && error.status != 408) { storage.setPendingGoal(id, null); persistLatest() }
            } finally {
                if (ownsJob()) {
                    goalJobs.remove(id)
                    if (generation == context().selection && context().threadId == id) {
                        view = view.copy(goalBusy = false, goalPage = null, goalError = failure, goalErrorCode = failureCode, goalPending = (storage.pendingGoal(id) != null))
                        if (failure == null) { refreshGoal(); activityChanged() }
                    } else if (context().visible && context().threadId == id) {
                        view = view.copy(goalBusy = false, goalPage = null, goalPending = (storage.pendingGoal(id) != null))
                        refreshGoal()
                    }
                }
            }
        }
        goalJobs[id] = job
        job.start()
    }
}
