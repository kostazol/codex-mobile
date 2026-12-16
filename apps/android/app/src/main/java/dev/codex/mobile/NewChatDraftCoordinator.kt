package dev.codex.mobile

import java.util.UUID
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.CoroutineStart
import kotlinx.coroutines.Job
import kotlinx.coroutines.currentCoroutineContext
import kotlinx.coroutines.ensureActive
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.launch

internal class NewChatDraftCoordinator(
    private val sessions: SessionRepository,
    private val storage: PrivateStateRepository,
    private val scope: CoroutineScope,
    private val now: () -> Long,
    private val files: NewChatFiles?,
    private val scheduleSave: () -> Unit,
    private val open: (String, Chat) -> Unit,
) {
    private val mutable = MutableStateFlow(NewChatDraftState())
    val state = mutable.asStateFlow()
    private var view: NewChatDraftState
        get() = mutable.value
        set(value) { mutable.value = value }
    private var catalogJob: Job? = null
    private var operationJob: Job? = null

    fun restore() {
        val active = view.active
        val retained = storage.value.newChatDrafts
        view = view.copy(drafts = if (active == null || active.id in retained) retained else retained + (active.id to active))
    }

    fun pairingRemoved(origin: String) {
        if (view.active?.destination?.origin != origin) { restore(); return }
        catalogJob?.cancel()
        operationJob?.cancel()
        view = NewChatDraftState(drafts = storage.value.newChatDrafts)
    }

    fun start(target: NewChatDestination) {
        if (view.busy || view.active != null) return
        val draft = withRememberedChoice(NewChatDraft(UUID.randomUUID().toString(), target, now()))
        view = view.copy(activeId = draft.id, drafts = view.drafts + (draft.id to draft), options = null, error = null)
        refresh()
    }

    fun resume(id: String) {
        if (view.busy || id !in storage.value.newChatDrafts) return
        view = view.copy(activeId = id, drafts = storage.value.newChatDrafts, options = null, error = null)
        refresh()
    }

    fun close() {
        if (view.busy) return
        catalogJob?.cancel()
        view = NewChatDraftState(drafts = storage.value.newChatDrafts)
        scope.launch {
            try { storage.persist() }
            catch (error: CancellationException) { throw error }
            catch (_: Exception) { scheduleSave() }
        }
    }

    fun updateText(text: String) = edit { it.copy(text = text.take(16_000)) }
    fun selectModel(model: String) = edit { draft ->
        if (model == draft.selection.model || view.options?.models?.any { it.id == model && it.supportsDraftEffort() } != true)
            draft
        else draft.copy(selection = draft.selection.copy(model = model, effort = null), effortChosen = false)
    }
    fun selectEffort(effort: String) = edit { draft ->
        val model = view.options?.models?.firstOrNull { it.id == draft.selection.model }
        if (effort.isNotBlank() && effort in model?.efforts.orEmpty())
            draft.copy(selection = draft.selection.copy(effort = effort), effortChosen = true)
        else draft
    }
    fun selectPermission(permission: String?) = edit { draft ->
        val allowed = view.options?.permissions?.takeIf { it.known && it.canSelect }?.available.orEmpty()
        if (permission == null || permission in allowed && permission in PERMISSION_PRESETS)
            draft.copy(selection = draft.selection.copy(permission = permission))
        else draft
    }
    fun togglePlugin(id: String) = edit { draft ->
        val ids = draft.selection.pluginIds
        if (id in ids) draft.copy(selection = draft.selection.copy(pluginIds = ids - id))
        else if (ids.size < MAX_COMPOSER_PLUGINS && view.options?.takeIf { it.pluginsAvailable }?.plugins?.any { it.id == id } == true)
            draft.copy(selection = draft.selection.copy(pluginIds = ids + id))
        else draft
    }

    fun selectPc(origin: String) {
        val current = view.active ?: return
        if (current.destinationLocked || current.destination.origin == origin || view.busy || view.recording != null) return
        val saved = storage.value
        val target = saved.lastMobileDestination(origin) ?: saved.newChatDestination(origin) ?: return
        edit { withRememberedChoice(it.copy(destination = target, uploads = emptyMap(), uploadOperations = emptyMap())) }
        view = view.copy(options = null)
        refresh()
    }

    private fun withRememberedChoice(draft: NewChatDraft): NewChatDraft {
        val choice = storage.value.lastMobileSend(draft.destination.origin)?.modelChoice
        return draft.copy(selection = ComposerSelection(model = choice?.model, effort = choice?.effort),
            effortChosen = choice != null)
    }

    fun selectProject(project: Project) = edit {
        if (it.destinationLocked || view.recording != null) it else it.copy(destination = it.destination.withProject(project.id, project.name))
    }

    fun showError(message: String?) { view = view.copy(error = message) }
    fun recorded(recording: RecordedDictationState?) { view = view.copy(recording = recording) }

    private fun edit(change: (NewChatDraft) -> NewChatDraft) {
        val current = view.active ?: return
        if (view.busy || current.message != null || current.creation != null) return
        val next = change(current)
        if (next != current) publishLocal(next.copy(updatedAt = now()))
    }

    private fun publishLocal(draft: NewChatDraft) {
        val current = storage.value
        val retained = if (draft.hasContent) current.newChatDrafts + (draft.id to draft) else current.newChatDrafts - draft.id
        storage.value = current.copy(newChatDrafts = retained)
        view = view.copy(drafts = retained + (draft.id to draft), error = null)
        scheduleSave()
    }

    private fun publishCommitted(draft: NewChatDraft?) {
        val retained = storage.value.newChatDrafts
        view = view.copy(drafts = if (draft == null) retained else retained + (draft.id to draft))
    }

    fun refresh() {
        val draft = view.active ?: return
        if (view.busy) return
        catalogJob?.cancel()
        val target = draft.destination
        val thread = draft.thread
        view = view.copy(optionsBusy = true, error = null)
        val job = scope.launch(start = CoroutineStart.LAZY) {
            try {
                val options = captured(target, requireCreation = thread == null && draft.creation == null).authorized { token ->
                    if (thread == null) newComposer(token) else composer(token, thread.id)
                }
                currentCoroutineContext().ensureActive()
                if (view.activeId == draft.id && view.active?.destination?.origin == target.origin)
                    view = view.copy(options = options.copy(speed = null, canStop = false))
            } catch (error: Exception) {
                currentCoroutineContext().ensureActive()
                if (view.activeId == draft.id && view.active?.destination?.origin == target.origin)
                    view = view.copy(error = error.message ?: "The selected PC is unavailable.")
            } finally {
                if (catalogJob == currentCoroutineContext()[Job]) view = view.copy(optionsBusy = false)
            }
        }
        catalogJob = job
        job.start()
    }

    private fun captured(target: NewChatDestination, requireCreation: Boolean = false): AuthorizedSession {
        verify(target)
        return sessions.captureServer(target.origin) { identity ->
            if (requireCreation && !identity.capabilities.createThreads)
                throw ApiFailure(501, "Update the PC backend to start a new chat.", code = "not_supported")
        }
    }

    private fun verify(target: NewChatDestination) {
        if (storage.value.newChatProfile(target.origin)?.let(target::matches) != true)
            throw IllegalStateException("The selected PC pairing changed. Choose a paired PC.")
    }

    fun stage(sources: List<AttachmentSource>) {
        val draft = view.active ?: return
        val local = files ?: return
        if (view.busy || draft.creation != null || draft.message != null || sources.isEmpty()) return
        run {
            var next = draft
            val options = view.options
            val count = options?.attachmentCount?.takeIf { it > 0 } ?: 8
            for (source in sources.take((count - draft.files.size).coerceAtLeast(0))) {
                val file = local.stage(source, options?.attachmentMaximum)
                val withFile = next.copy(files = next.files + file, updatedAt = now())
                // If a write reports an ambiguous failure, the file can still be
                // referenced by the durable state. Retain its bytes for recovery.
                storage.commitNewChatDraft(next.takeIf { it.hasContent }, withFile)
                publishCommitted(withFile)
                next = withFile
            }
        }
    }

    fun removeFile(id: String) {
        val draft = view.active ?: return
        val file = draft.files.find { it.id == id } ?: return
        if (view.busy || draft.creation != null || draft.message != null) return
        run {
            val next = draft.copy(files = draft.files - file, uploads = draft.uploads - id, uploadOperations = draft.uploadOperations - id)
            storage.commitNewChatDraft(draft, next.takeIf { it.hasContent })
            publishCommitted(next)
            files?.remove(listOf(file))
        }
    }

    fun discard() {
        val draft = view.active ?: return
        if (view.busy || draft.creation != null || draft.message != null) return
        run {
            if (draft.hasContent) storage.commitNewChatDraft(draft, null)
            catalogJob?.cancel()
            view = NewChatDraftState(drafts = storage.value.newChatDrafts)
            files?.remove(draft.files)
        }
    }

    fun submit() {
        val initial = view.active ?: return
        val target = initial.destination
        if (view.busy || view.recording != null || !initial.hasPayload || target.projectFilter == null) return
        if (initial.message == null && initial.creation == null &&
            view.options?.supportsDraftChoice(initial.modelChoice) != true) return
        run {
            val source = captured(target, requireCreation = initial.thread == null && initial.creation == null)
            val verifyOwner = source.captureOwner()
            fun verified() { verify(target); verifyOwner() }
            var draft = initial
            suspend fun save(next: NewChatDraft) {
                storage.commitNewChatDraft(draft, next, ::verified)
                publishCommitted(next)
                draft = next
            }
            suspend fun prepareFiles(options: ComposerOptions) {
                options.validateFiles(draft.files)
                for (file in draft.files) {
                    if ((draft.uploads[file.id]?.expiresAt ?: 0L) > now()) continue
                    val operation = draft.uploadOperations[file.id].takeIf { file.id !in draft.uploads }
                        ?: UUID.randomUUID().toString()
                    save(draft.copy(uploads = draft.uploads - file.id, uploadOperations = draft.uploadOperations + (file.id to operation)))
                    val local = checkNotNull(files).source(file)
                    val uploaded = source.authorized { uploadSource(it, local, operation) { } }
                    require(uploaded.size == file.size && uploaded.id.isNotBlank())
                    save(draft.copy(uploads = draft.uploads + (file.id to uploaded)))
                }
            }

            val pending = draft.message
            if (pending != null) {
                val thread = checkNotNull(draft.thread)
                val receipt = source.authorized { messageReceipt(it, thread.id, pending) }
                if (receipt == null || !receipt.isAcceptedSend(pending)) {
                    showError("Delivery is still unconfirmed. The draft and exact request have been kept.")
                    return@run
                }
                complete(draft, thread, ::verified)
                return@run
            }

            if (draft.creation == null && draft.thread == null) {
                val options = source.authorized { newComposer(it) }
                view = view.copy(options = options.copy(speed = null, canStop = false))
                if (!options.supportsDraftChoice(draft.modelChoice)) return@run
                options.validateSelection(draft.selection)
                prepareFiles(options)
                save(draft.copy(creation = target.request(UUID.randomUUID().toString())))
            }

            if (draft.thread == null) {
                val request = checkNotNull(draft.creation)
                val result = try { source.authorized { createThread(it, request) } }
                catch (error: ApiFailure) {
                    if (error.isProjectCreationRefusal()) save(draft.copy(creation = null))
                    throw error
                }
                require(result.operationId == request.operationId && result.action == "create")
                if (result.status != "accepted") {
                    showError("Chat creation is still unconfirmed. Retry checks the same creation request.")
                    return@run
                }
                val thread = checkNotNull(result.thread)
                require(thread.id.isNotBlank() && thread.projectId == request.projectId && (!request.projectless || thread.project == null))
                // Clearing A and binding its returned thread are one durable change.
                save(draft.copy(creation = null, thread = thread.copy(projectMembershipKnown = true)))
            }

            val thread = checkNotNull(draft.thread)
            val options = source.authorized { composer(it, thread.id) }
            view = view.copy(options = options.copy(speed = null, canStop = false))
            val choice = draft.modelChoice?.takeIf(options::supportsDraftChoice) ?: return@run
            check(!options.queueOnly && options.canSend) { options.unavailableReason ?: "The new chat cannot accept the first message. Refresh and retry." }
            options.validateSelection(draft.selection)
            prepareFiles(options)
            val selection = draft.selection
            val message = MessageRequest(UUID.randomUUID().toString(), draft.text, choice.model, choice.effort,
                pluginIds = selection.pluginIds, attachmentIds = draft.files.map { checkNotNull(draft.uploads[it.id]).id },
                delivery = "now", permission = selection.permission)
            save(draft.copy(message = message))
            val receipt = try { source.authorized { send(it, thread.id, message) } }
            catch (error: ApiFailure) {
                if (error.isMessagePreDispatchRefusal()) save(draft.copy(message = null))
                throw error
            }
            if (!receipt.isAcceptedSend(message)) {
                showError("Delivery is unconfirmed. Retry checks the exact request without sending again.")
                return@run
            }
            complete(draft, thread, ::verified)
        }
    }

    private suspend fun complete(draft: NewChatDraft, thread: Chat, verify: () -> Unit) {
        storage.commitNewChatDraft(draft, null, verify,
            LastMobileDestination(draft.destination.copy(sourceThreadId = null), now(), draft.modelChoice))
        catalogJob?.cancel()
        view = NewChatDraftState(drafts = storage.value.newChatDrafts)
        open(draft.destination.origin, thread)
        files?.remove(draft.files)
    }

    private fun run(block: suspend () -> Unit) {
        if (operationJob?.isActive == true || view.busy) return
        view = view.copy(busy = true, error = null)
        val job = scope.launch(start = CoroutineStart.LAZY) {
            try { block() }
            catch (error: Exception) {
                currentCoroutineContext().ensureActive()
                showError(error.message ?: "The selected PC could not confirm the action. The draft has been kept.")
            } finally {
                view = view.copy(busy = false)
            }
        }
        operationJob = job
        job.start()
    }
}

private fun ComposerOptions.validateSelection(selection: ComposerSelection) {
    if (selection.pluginIds.isNotEmpty())
        check(pluginsAvailable && selection.pluginIds.all { id -> plugins.any { it.id == id } }) {
            "A selected plugin is unavailable. Refresh or remove it."
        }
    if (selection.permission != null)
        check(permissions?.known == true && permissions.canSelect && selection.permission in permissions.available) {
            "The selected permissions are unavailable. Keep the PC permissions or choose another preset."
        }
}

private fun ComposerOptions.validateFiles(files: List<NewChatLocalFile>) {
    if (files.isEmpty()) return
    check(fileUpload?.protocol == "chunks-v1" && files.size <= attachmentCount &&
        attachmentMaximum?.let { maximum -> files.none { it.size > maximum } } != false) {
        "The selected PC cannot accept these attachments. Review the files before sending."
    }
}
