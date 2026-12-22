package dev.codex.mobile

import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Job
import kotlinx.coroutines.launch
import java.util.UUID

internal interface ChatRenameStorage {
    fun pendingRename(id: String): RenameThreadRequest?
    fun setPendingRename(id: String, request: RenameThreadRequest?)
    fun acceptRename(id: String, name: String)
}

internal fun validChatName(name: String) = name.isNotBlank() && name.toByteArray(Charsets.UTF_8).size <= 160 &&
    name.none { it <= '\u001f' || it in '\u007f'..'\u009f' || it == '\u2028' || it == '\u2029' }
internal fun Chat.renamed(id: String, name: String) = if (this.id == id) copy(title = name) else this
internal fun ChatPage.renamed(id: String, name: String) = copy(priority = priority.map { it.renamed(id, name) },
    recent = recent.map { it.renamed(id, name) })

data class ChatRenameState(val threadId: String, val name: String, val busy: Boolean = false,
    val uncertain: Boolean = false, val error: String? = null)

internal class ChatRenameCoordinator(
    private val sessions: AuthorizedSession,
    private val storage: ChatRenameStorage,
    private val scope: CoroutineScope,
    private val persist: suspend () -> Unit,
    private val renamed: (String, String) -> Unit,
    private val changed: (ChatRenameState?) -> Unit
) {
    private var owner = 0
    private var job: Job? = null
    private var view: ChatRenameState? = null
        set(value) { field = value; changed(value) }

    fun open(chat: Chat) {
        if (job?.isActive == true) return
        val pending = storage.pendingRename(chat.id)
        view = ChatRenameState(chat.id, pending?.name ?: chat.title, uncertain = pending != null)
    }

    fun edit(name: String) {
        val current = view ?: return
        if (!current.busy && !current.uncertain) view = current.copy(name = name, error = null)
    }

    fun dismiss() { if (view?.busy != true) view = null }
    fun editUnconfirmed() {
        val current = view ?: return
        if (current.busy) return
        storage.setPendingRename(current.threadId, null)
        view = current.copy(uncertain = false, error = null)
    }
    fun selectionChanged() { view = null }
    fun clear(except: Job? = null) {
        owner++
        if (job != except) job?.cancel()
        job = null
        view = null
    }

    fun save() {
        val current = view ?: return
        if (job?.isActive == true || !validChatName(current.name.trim())) return
        val request = storage.pendingRename(current.threadId) ?: RenameThreadRequest(UUID.randomUUID().toString(), current.name.trim())
        val generation = owner
        view = current.copy(name = request.name, busy = true, error = null)
        job = scope.launch {
            var reserved = false
            try {
                storage.setPendingRename(current.threadId, request)
                reserved = true
                persist()
                if (generation != owner) return@launch
                val result = sessions.authorized { renameThread(it, current.threadId, request) }
                if (generation != owner) return@launch
                require(result.operationId == request.operationId && result.action == "settings")
                if (result.status != "accepted") {
                    if (view?.threadId == current.threadId) view = view?.copy(busy = false, uncertain = true)
                    return@launch
                }
                storage.acceptRename(current.threadId, request.name)
                renamed(current.threadId, request.name)
                persist()
                if (generation != owner) return@launch
                storage.setPendingRename(current.threadId, null)
                persist()
                if (generation != owner) return@launch
                if (view?.threadId == current.threadId) view = null
            } catch (error: Exception) {
                if (error is CancellationException) throw error
                if (generation != owner) return@launch
                val uncertain = error !is ApiFailure || error.status == 0 || error.status >= 500 || error.code == "source_changed"
                if (uncertain && reserved) storage.setPendingRename(current.threadId, request)
                if (!uncertain) storage.setPendingRename(current.threadId, null)
                if (view?.threadId == current.threadId) view = view?.copy(busy = false, uncertain = uncertain,
                    error = error.localizedMessage)
            }
        }
    }
}
