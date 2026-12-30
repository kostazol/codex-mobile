package dev.codex.mobile

import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Job
import kotlinx.coroutines.currentCoroutineContext
import kotlinx.coroutines.ensureActive
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.update
import kotlinx.coroutines.launch
import kotlinx.coroutines.withTimeoutOrNull

/** Owns head reads, older pages and optional metadata lookup for the selected chat. */
internal class ChatCatalogCoordinator(
    private val sessions: AuthorizedSession,
    private val persistence: PrivateStateRepository,
    private val state: MutableStateFlow<ScreenState>,
    private val scope: CoroutineScope,
    private val now: () -> Long,
    private val currentSelection: () -> Int,
    private val currentAccount: () -> Int,
    private val isVisible: () -> Boolean,
    private val quickServerActivity: CrossServerActiveCatalog,
    private val browseConnection: (String) -> FeedConnection?,
    private val loadComposer: () -> Unit,
    private val scheduleSave: () -> Unit,
    private val persistReadSnapshot: suspend () -> Unit,
    private val reportFailure: suspend (Exception, Boolean) -> Unit
) {
    private var saved by persistence::value
    private val selectionGeneration get() = currentSelection()
    private val accountGeneration get() = currentAccount()
    private var listPageJob: Job? = null
    private var selectedLookup: Job? = null
    private var nextSelectedLookupAt = 0L

    fun cancelLookup() { selectedLookup?.cancel() }

    fun stop(except: Job? = null) {
        if (selectedLookup != except) selectedLookup?.cancel()
        if (listPageJob != except) listPageJob?.cancel()
    }

    fun rememberSelectedChat(page: ChatPage) {
        if (page.refreshing) return
        val summary = (page.priority + page.recent).find { it.id == state.value.selectedId } ?: return
        selectedLookup?.cancel()
        saved = saved.copy(selectedChatSummary = summary)
        state.value = state.value.copy(selectedChatSummary = summary)
    }
    fun updateSelectedMetadata(row: Chat?) {
        val previous = state.value.selectedChat
        val next = if (row != null) previous?.withCatalogMetadata(row) ?: row
            else previous?.copy(projectId = null, project = null, projectMembershipKnown = false)
        if (next != previous) {
            saved = saved.copy(selectedChatSummary = next)
            state.update { it.copy(selectedChatSummary = next) }
            scheduleSave()
        }
    }
    private fun refreshOlderSelection(first: ChatPage, reset: Boolean) {
        val id = state.value.selectedId ?: return
        if (state.value.isSubagent || !first.refreshing && (first.priority.any { it.id == id } || first.recent.any { it.id == id })) return
        if (!reset && (selectedLookup?.isActive == true || now() < nextSelectedLookupAt)) return
        val owner = selectionGeneration
        nextSelectedLookupAt = now() + 10_000
        selectedLookup?.cancel()
        selectedLookup = scope.launch {
            try {
                val page = withTimeoutOrNull(8_000) {
                    sessions.authorized { token -> (this as? ChatLookupApi)?.lookupChats(token, listOf(id)) }
                } ?: return@launch
                currentCoroutineContext().ensureActive()
                if (!page.refreshing && isVisible() && owner == selectionGeneration && state.value.selectedId == id)
                    updateSelectedMetadata(page.recent.singleOrNull { it.id == id })
            } catch (cancelled: CancellationException) {
                throw cancelled
            } catch (_: Exception) {
                // This optional read must not undo the authenticated catalog or the open history.
            }
        }
    }
    suspend fun refreshList(reset: Boolean, force: Boolean = false) {
        val epoch = accountGeneration; val current = saved.catalog
        val request = quickServerActivity.beginRead()
        state.value = state.value.copy(listBusy = true)
        try {
            val response = sessions.authorized { this.chats(it, revision = if (force) null else current?.revision) }
            currentCoroutineContext().ensureActive()
            if (epoch != accountGeneration) return
            if (!response.notModified) {
                val next = response.body!!; saved = saved.copy(catalog = next)
                val visiblePage = state.value.catalog
                val displayed = if (reset || visiblePage == null ||
                    next.catalogState != null && next.nextCursor != current?.nextCursor) next
                    else visiblePage.refreshHead(next, visiblePage.recent.size > 10)
                val previousPhase = state.value.selectedChat?.phase
                state.value = state.value.copy(catalog = displayed)
                rememberSelectedChat(next)
                browseConnection(saved.serverUrl)?.let { quickServerActivity.publish(it, request, next) }
                if (previousPhase != null && previousPhase != state.value.selectedChat?.phase) loadComposer()
            } else if (reset) {
                state.value = state.value.copy(catalog = current)
                if (current != null && !current.refreshing)
                    (current.priority + current.recent).find { it.id == state.value.selectedId }?.let(::updateSelectedMetadata)
            }
            saved.catalog?.let { refreshOlderSelection(it, reset) }
            val retryLocalSave = state.value.historyError == LOCAL_STATE_SAVE_ERROR || state.value.listError == LOCAL_STATE_SAVE_ERROR
            state.value = state.value.copy(listBusy = false, catalogCurrent = saved.catalog?.refreshing == false, listError = null,
                backgroundReadErrors = state.value.backgroundReadErrorsWith(ConversationReadArea.Catalog, null))
            if (!response.notModified || retryLocalSave) persistReadSnapshot()
        } catch (error: Exception) { reportFailure(error, true); throw error }
    }

    fun moreChats() {
        if (listPageJob?.isActive == true || state.value.listBusy) return
        val current = state.value.catalog ?: return; val cursor = current.nextCursor ?: return
        val epoch = accountGeneration
        listPageJob = scope.launch {
            state.value = state.value.copy(listBusy = true)
            try {
                val next = try {
                    sessions.authorized { this.chats(it, cursor) }.body!!
                } catch (expired: ApiFailure) {
                    if (!expired.isCatalogExpired()) throw expired
                    if (epoch == accountGeneration && state.value.catalog === current) refreshList(reset = true, force = true)
                    return@launch
                }
                if (epoch != accountGeneration || state.value.catalog !== current) return@launch
                val priorityIds = next.priority.map { it.id }.toSet()
                state.value = state.value.copy(catalog = next.copy(recent = (current.recent + next.recent).distinctBy { it.id }.filter { it.id !in priorityIds },
                    revision = current.revision), catalogCurrent = state.value.catalogCurrent && !next.refreshing, listBusy = false, listError = null,
                    backgroundReadErrors = state.value.backgroundReadErrorsWith(ConversationReadArea.Catalog, null))
            } catch (error: Exception) { if (epoch == accountGeneration) reportFailure(error, false) }
        }
    }
}
