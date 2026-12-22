package dev.codex.mobile

internal data class QueueUiState(
    val selectedId: String?, val queue: QueuePage?, val queueCurrent: Boolean,
    val queueError: String?, val queueMutating: Boolean, val pendingQueueMutation: Boolean,
    val queueMutationUncertain: Boolean, val queueMutationError: String?, val queueEdit: QueueEditState?,
    val queueEditError: String?, val queueEditCanSave: Boolean, val recordedDictation: RecordedDictationState?,
    val composer: ComposerOptions?, val working: Boolean, val goal: GoalUiState,
)

internal fun ScreenState.queueUi(): QueueUiState {
    val currentChat = if (catalogCurrent) catalog?.let { (it.priority + it.recent).find { chat -> chat.id == selectedId } } else null
    val currentProjectChat = if (projectChatsCurrent) projectChats?.let { (it.priority + it.recent).find { chat -> chat.id == selectedId } } else null
    val phase = activity?.takeIf { activityCurrent && it.threadId == selectedId }?.phase ?: (currentChat ?: currentProjectChat)?.phase
    return QueueUiState(selectedId, queue, queueCurrent, queueError, queueMutating, pendingQueueMutation,
        queueMutationUncertain, queueMutationError, queueEdit, queueEditError, queueEditCanSave,
        recordedDictation, composer, phase in setOf("running", "waiting"), goalUi())
}
internal fun QueueUiState.hasGoalTray() = goal.hasGoalTray()

internal interface QueueUiActions {
    val goalActions: GoalUiActions
    fun refreshQueue()
    fun beginQueueEdit(id: String)
    fun queueEditText(value: String)
    fun cancelQueueEdit()
    fun saveQueueEdit()
    fun confirmQueueMutationReviewed()
    fun migrateQueued(id: String)
    fun moveQueued(id: String, index: Int)
    fun removeQueued(id: String)
    fun removeQueuedAfterReview(id: String)
    fun removeSavedQueued(id: String, reviewed: Boolean = false)
    fun retryQueueMutation()
    fun sendQueuedNow(id: String)
    fun sendSavedQueuedNow(id: String)
}

internal class ControllerQueueUiActions(private val controller: MobileController) : QueueUiActions {
    override val goalActions get() = controller.goalUiActions
    override fun refreshQueue() { controller.refreshQueue() }
    override fun beginQueueEdit(id: String) { controller.beginQueueEdit(id) }
    override fun queueEditText(value: String) { controller.queueEditText(value) }
    override fun cancelQueueEdit() { controller.cancelQueueEdit() }
    override fun saveQueueEdit() { controller.saveQueueEdit() }
    override fun confirmQueueMutationReviewed() { controller.confirmQueueMutationReviewed() }
    override fun migrateQueued(id: String) { controller.migrateQueued(id) }
    override fun moveQueued(id: String, index: Int) { controller.moveQueued(id, index) }
    override fun removeQueued(id: String) { controller.removeQueued(id) }
    override fun removeQueuedAfterReview(id: String) { controller.removeQueuedAfterReview(id) }
    override fun removeSavedQueued(id: String, reviewed: Boolean) { controller.removeSavedQueued(id, reviewed) }
    override fun retryQueueMutation() { controller.retryQueueMutation() }
    override fun sendQueuedNow(id: String) { controller.sendQueuedNow(id) }
    override fun sendSavedQueuedNow(id: String) { controller.sendSavedQueuedNow(id) }
}
