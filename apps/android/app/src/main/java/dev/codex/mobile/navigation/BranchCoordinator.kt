package dev.codex.mobile

import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Job
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.launch
import java.util.UUID

/** Keeps the reserved branch operation and its draft settings across an unknown result. */
internal class BranchCoordinator(
    private val sessions: AuthorizedSession,
    private val persistence: PrivateStateRepository,
    private val state: MutableStateFlow<ScreenState>,
    private val scope: CoroutineScope,
    private val now: () -> Long,
    private val currentAccount: () -> Int,
    private val persist: suspend () -> Unit,
    private val scheduleSave: () -> Unit,
    private val openBranch: (String, Chat) -> Unit,
    private val loadComposer: () -> Unit
) {
    private var saved by persistence::value
    private val accountGeneration get() = currentAccount()
    private var branchJob: Job? = null

    fun clear(except: Job?) {
        if (branchJob != except) branchJob?.cancel()
        branchJob = null
    }

    fun branchFromMessage(turnId: String, message: Message) {
        val snapshot = state.value; val id = snapshot.selectedId ?: return
        if (!canBranchMessage(snapshot, turnId, message) || branchJob?.isActive == true) return
        val pending = saved.pendingBranch ?: run {
            // Freeze what the user sees at the tap. The fork request itself never changes settings.
            val options = snapshot.composer
            val choice = completeDraftChoice(snapshot.selectedModel, snapshot.selectedEffort)
                ?.takeIf { options == null || !options.queueOnly && options.supportsDraftChoice(it) }
            PendingBranch(id, BranchRequest(UUID.randomUUID().toString(), turnId, message.id), choice)
        }
        if (pending.sourceId != id || pending.request.turnId != turnId || pending.request.messageId != message.id) {
            state.value = state.value.copy(branch = BranchState(pending, uncertain = true)); return
        }
        saved = saved.copy(pendingBranch = pending); runBranch(pending)
    }
    fun retryBranch() { saved.pendingBranch?.let { if (branchJob?.isActive != true) runBranch(it) } }
    fun dismissBranch(forget: Boolean = false) {
        if (branchJob?.isActive == true) return
        if (forget) { saved = saved.copy(pendingBranch = null); scheduleSave() }
        state.value = state.value.copy(branch = null)
    }
    fun openCreatedBranch() {
        val branch = state.value.branch ?: return
        branch.created?.let { openBranch(branch.pending.sourceId, it) }
    }

    private fun runBranch(pending: PendingBranch) {
        if (branchJob?.isActive == true) return
        val generation = accountGeneration; val origin = state.value.selectedId
        state.value = state.value.copy(branch = BranchState(pending, busy = true))
        branchJob = scope.launch {
            try {
                persist()
                val result = sessions.authorized { this.branch(it, pending.sourceId, pending.request) }
                if (generation != accountGeneration || saved.session == null) return@launch
                require(result.operationId == pending.request.operationId && result.action == "branch")
                if (result.status != "accepted") { state.value = state.value.copy(branch = BranchState(pending, uncertain = true)); return@launch }
                val chat = requireNotNull(result.thread)
                require(chat.id != pending.sourceId)
                val catalog = (saved.catalog ?: ChatPage(1, emptyList(), emptyList(), revision = "branch", observedAt = now(), activityCoverage = "observed")).let { it.copy(recent = listOf(chat) + it.recent.filterNot { row -> row.id == chat.id }) }
                saved = saved.copy(pendingBranch = null, catalog = catalog)
                    .rememberCreatedChatChoice(chat.id, pending.choice, pending = true)
                state.value = state.value.copy(catalog = catalog)
                when (state.value.selectedId) {
                    chat.id -> {
                        state.value = state.value.copy(branch = null)
                        loadComposer()
                    }
                    origin -> openBranch(pending.sourceId, chat)
                    else -> state.value = state.value.copy(branch = BranchState(pending, created = chat))
                }
                persist()
            } catch (error: Exception) {
                if (error is CancellationException) throw error
                if (generation != accountGeneration || saved.session == null) return@launch
                val uncertain = error !is ApiFailure || error.status == 0 || error.status >= 500 || error.code == "source_changed"
                if (!uncertain) { saved = saved.copy(pendingBranch = null); scheduleSave() }
                state.value = state.value.copy(branch = BranchState(pending, error = error.message, uncertain = uncertain))
            }
        }
    }
}
