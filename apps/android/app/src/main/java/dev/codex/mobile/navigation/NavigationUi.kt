package dev.codex.mobile

internal data class SessionStatusUiState(val selectedId: String?, val sessionStatus: SessionStatusPage?,
    val sessionStatusReceivedNanos: Long?, val sessionStatusBusy: Boolean, val sessionStatusError: String?)
internal fun ScreenState.sessionStatusUi() = SessionStatusUiState(selectedId, sessionStatus,
    sessionStatusReceivedNanos, sessionStatusBusy, sessionStatusError)

internal data class ChatMenuUiState(val selectedId: String?, val selectedChat: Chat?,
    val canCreateThreads: Boolean, val creating: Boolean, val status: SessionStatusUiState,
    val canRenameThreads: Boolean = false)
internal fun ScreenState.chatMenuUi() = ChatMenuUiState(selectedId, selectedChat,
    session?.capabilities?.createThreads == true, chatCreation?.busy == true, sessionStatusUi(),
    session?.capabilities?.renameThreads == true)

internal data class SubagentsUiState(val selectedId: String?, val selectedChat: Chat?,
    val activity: ActivityPage?, val activityCurrent: Boolean, val subagents: SubagentPage?,
    val subagentsVisible: Boolean, val subagentsBusy: Boolean, val subagentsCurrent: Boolean,
    val subagentsError: String?, val supported: Boolean)
internal fun ScreenState.subagentsUi() = SubagentsUiState(selectedId, selectedChat, activity,
    activityCurrent, subagents, subagentsVisible, subagentsBusy, subagentsCurrent,
    subagentsError, session?.capabilities?.subagents == true)

internal interface SessionStatusUiActions {
    fun closeSessionStatus()
    fun refreshSessionStatus()
}
internal class ControllerSessionStatusUiActions(private val controller: MobileController) : SessionStatusUiActions {
    override fun closeSessionStatus() { controller.closeSessionStatus() }
    override fun refreshSessionStatus() { controller.refreshSessionStatus() }
}

internal interface SubagentsUiActions {
    fun closeSubagents()
    fun moreSubagents()
    fun openChild(id: String)
    fun openSubagents()
    fun refreshSubagents()
}
internal class ControllerSubagentsUiActions(private val controller: MobileController) : SubagentsUiActions {
    override fun closeSubagents() { controller.closeSubagents() }
    override fun moreSubagents() { controller.moreSubagents() }
    override fun openChild(id: String) { controller.openChild(id) }
    override fun openSubagents() { controller.openSubagents() }
    override fun refreshSubagents() { controller.refreshSubagents() }
}

internal interface ChatCreationUiActions {
    fun dismissChatCreation(forget: Boolean = false)
    fun openCreatedChat()
    fun retryChatCreation()
}
internal class ControllerChatCreationUiActions(private val controller: MobileController) : ChatCreationUiActions {
    override fun dismissChatCreation(forget: Boolean) { controller.dismissChatCreation(forget) }
    override fun openCreatedChat() { controller.openCreatedChat() }
    override fun retryChatCreation() { controller.retryChatCreation() }
}

internal interface BranchUiActions {
    fun dismissBranch(forget: Boolean = false)
    fun openCreatedBranch()
    fun retryBranch()
}
internal class ControllerBranchUiActions(private val controller: MobileController) : BranchUiActions {
    override fun dismissBranch(forget: Boolean) { controller.dismissBranch(forget) }
    override fun openCreatedBranch() { controller.openCreatedBranch() }
    override fun retryBranch() { controller.retryBranch() }
}
