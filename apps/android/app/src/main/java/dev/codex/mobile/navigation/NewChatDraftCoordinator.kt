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
import kotlinx.coroutines.withTimeoutOrNull

internal class NewChatDraftCoordinator(
    private val sessions: SessionRepository,
    private val storage: PrivateStateRepository,
    private val scope: CoroutineScope,
    private val now: () -> Long,
    private val files: NewChatFiles?,
    private val scheduleSave: () -> Unit,
    private val open: (String, Chat) -> Unit,
    private val accepted: (NewChatDraft, Chat) -> Unit = { _, _ -> },
) {
    private val mutable = MutableStateFlow(NewChatDraftState())
    val state = mutable.asStateFlow()
    private var view: NewChatDraftState
        get() = mutable.value
        set(value) { mutable.value = value }
    private var catalogJob: Job? = null
    private var operationJob: Job? = null
    private val submissions = mutableMapOf<String, Job>()

    fun restore() {
        val active = view.active
        val retained = storage.value.newChatDrafts
        val shortcuts = storage.value.newChatShortcuts.filterValues { shortcut ->
            storage.value.newChatProfile(shortcut.destination.origin)?.let(shortcut.destination::matches) == true
        }
        view = view.copy(drafts = if (active == null || active.id in retained) retained else retained + (active.id to active), shortcuts = shortcuts)
    }

    fun pairingRemoved(origin: String) {
        val removed = view.drafts.values.filter { it.destination.origin == origin }.map { it.id }.toSet()
        removed.forEach { submissions.remove(it)?.cancel() }
        view = view.copy(submittingIds = view.submittingIds - removed, submissionErrors = view.submissionErrors - removed)
        if (view.active?.destination?.origin == origin) {
            catalogJob?.cancel()
            operationJob?.cancel()
            clearEditor()
        } else restore()
    }

    fun start(target: NewChatDestination) {
        if (view.editorBusy || view.active != null) return
        val draft = NewChatDraft(UUID.randomUUID().toString(), target, now())
        view = view.copy(activeId = draft.id, drafts = view.drafts + (draft.id to draft), options = null, editorError = null, unsavedText = null)
        refresh()
    }

    fun resume(id: String): Boolean {
        if (view.activeId == id) return true
        if (view.editorBusy || id !in storage.value.newChatDrafts) return false
        catalogJob?.cancel()
        view = view.copy(activeId = id, drafts = storage.value.newChatDrafts, options = null, optionsBusy = false,
            editorError = null, recording = null, unsavedText = null)
        if (!view.submitting) refresh()
        return true
    }

    fun close(): Boolean {
        if (view.editorBusy) return false
        clearEditor()
        scope.launch {
            try { storage.persist() }
            catch (error: CancellationException) { throw error }
            catch (_: Exception) { scheduleSave() }
        }
        return true
    }

    private fun clearEditor() {
        catalogJob?.cancel()
        view = view.copy(activeId = null, options = null, optionsBusy = false, editorBusy = false,
            editorError = null, unsavedText = null, recording = null)
        restore()
    }

    fun boundDraft(origin: String, threadId: String): NewChatDraft? = view.drafts.values.firstOrNull { draft ->
        draft.destination.origin == origin && draft.thread?.id == threadId &&
            storage.value.newChatProfile(origin)?.let(draft.destination::matches) == true
    }

    fun catalogObserved(connection: FeedConnection, ids: Set<String>) {
        val previous = storage.value.newChatShortcuts
        val remaining = previous.filterValues { shortcut ->
            val destination = shortcut.destination
            !(destination.origin == connection.origin && destination.serverId == connection.serverId &&
                destination.accountEpoch == connection.accountEpoch && destination.deviceId == connection.deviceId && shortcut.chat.id in ids)
        }
        if (remaining == previous) return
        storage.value = storage.value.copy(newChatShortcuts = remaining)
        restore()
        scheduleSave()
    }

    fun updateText(text: String) {
        val current = view.active ?: return
        if (view.busy || current.message != null || current.creation != null) return
        if (text.draftProblem() != null) {
            view = view.copy(unsavedText = text)
            return
        }
        if (view.unsavedText != null) view = view.copy(unsavedText = null)
        edit { it.copy(text = text) }
    }
    fun selectModel(model: String) = edit { draft ->
        if (model == draft.selection.model) draft
        else view.options?.models?.find { it.id == model }?.effortForModelChange(draft.modelChoice?.effort)
            ?.let { draft.withModelChoice(NewChatModelChoice(model, it)) } ?: draft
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
        edit {
            it.copy(destination = target, selection = ComposerSelection(), effortChosen = false,
                uploads = emptyMap(), uploadOperations = emptyMap())
        }
        view = view.copy(options = null)
        refresh()
    }

    fun selectProject(project: Project) {
        val current = view.active ?: return
        if (view.busy || view.recording != null || current.destinationLocked) return
        val target = current.destination.withProject(project.id, project.name)
        if (target == current.destination) return
        val changedScope = target.projectFilter != current.destination.projectFilter
        edit {
            val next = it.copy(destination = target)
            if (changedScope) next.withModelChoice(null) else next
        }
        if (changedScope) view = view.copy(options = null)
        refresh()
    }

    fun showError(message: String?) { view = view.copy(editorError = message) }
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
        view = view.copy(drafts = retained + (draft.id to draft), editorError = null,
            submissionErrors = view.submissionErrors - draft.id)
        scheduleSave()
    }

    private fun publishCommitted(draft: NewChatDraft?) {
        val retained = storage.value.newChatDrafts
        val active = if (draft?.id == view.activeId) draft else view.active
        view = view.copy(drafts = if (active == null || active.id in retained) retained else retained + (active.id to active))
    }

    fun refresh() {
        val draft = view.active ?: return
        if (view.busy) return
        catalogJob?.cancel()
        val target = draft.destination
        val thread = draft.thread
        view = view.copy(optionsBusy = true, editorError = null)
        val job = scope.launch(start = CoroutineStart.LAZY) {
            try {
                val source = captured(target, requireCreation = thread == null && draft.creation == null)
                val options = source.authorized { token ->
                    if (thread == null) newComposer(token) else composer(token, thread.id)
                }
                val recent = if (!draft.destinationLocked && !options.supportsDraftChoice(draft.modelChoice))
                    source.recentProjectChoice(target) else null
                currentCoroutineContext().ensureActive()
                val current = view.active?.takeIf { it.id == draft.id && it.destination == target && it.thread == thread }
                    ?: return@launch
                verify(target)
                if (!view.busy && current.creation == null && current.message == null) {
                    val next = resolveChoice(current, options, recent)
                    if (next != current) publishLocal(next)
                }
                view = view.copy(options = options.copy(speed = null, canStop = false))
            } catch (error: Exception) {
                currentCoroutineContext().ensureActive()
                if (view.activeId == draft.id && view.active?.destination == target)
                    view = view.copy(editorError = error.message ?: "The selected PC is unavailable.")
            } finally {
                if (catalogJob == currentCoroutineContext()[Job]) view = view.copy(optionsBusy = false)
            }
        }
        catalogJob = job
        job.start()
    }

    private suspend fun AuthorizedSession.recentProjectChoice(target: NewChatDestination): NewChatModelChoice? {
        val project = target.projectFilter ?: return null
        return withTimeoutOrNull(2_500) {
            try {
                authorized { token ->
                    val projectless = project == PROJECTLESS_FILTER
                    val page = projectChats(token, project.takeUnless { projectless }, projectless).body ?: return@authorized null
                    val candidate = (page.priority + page.recent).asSequence().filter { chat ->
                        if (projectless) chat.projectId == null && chat.project == null else chat.projectId == project
                    }.maxByOrNull(Chat::updatedAt) ?: return@authorized null
                    composer(token, candidate.id).observedDraftChoice()
                }
            } catch (error: CancellationException) {
                throw error
            } catch (_: Exception) {
                null
            }
        }
    }

    private fun resolveChoice(draft: NewChatDraft, options: ComposerOptions, recent: NewChatModelChoice? = null): NewChatDraft {
        if (options.supportsDraftChoice(draft.modelChoice)) return draft
        val target = draft.destination
        val saved = storage.value
        val remembered = saved.lastMobileSend(target.origin)?.takeIf {
            recent == null && it.modelChoiceProject != null && it.modelChoiceProject == target.projectFilter
        }?.modelChoice
        val choice = listOf(recent, saved.newChatDefaultChoice(target.origin), remembered, options.observedDraftChoice())
            .firstOrNull(options::supportsDraftChoice)
            ?: options.models.firstNotNullOfOrNull(ComposerModel::defaultDraftChoice)
        return choice?.let(draft::withModelChoice) ?: draft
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

    suspend fun previewFile(draftId: String, id: String): DraftPreviewContent? {
        val draft = view.active?.takeIf { it.id == draftId } ?: return null
        val file = draft.files.find { it.id == id } ?: return null
        fun isCurrent() = view.active?.let { it.id == draftId && it.destination == draft.destination && file in it.files } == true
        val body = files?.preview(file) ?: return null
        return DraftPreviewContent(body, ::isCurrent).takeIf { isCurrent() }
    }

    fun discard() {
        val draft = view.active ?: return
        if (view.busy || draft.creation != null || draft.message != null) return
        run {
            if (draft.hasContent) storage.commitNewChatDraft(draft, null)
            view = view.copy(submissionErrors = view.submissionErrors - draft.id)
            clearEditor()
            files?.remove(draft.files)
        }
    }

    fun submit() {
        val initial = view.active ?: return
        val target = initial.destination
        if (view.busy || view.recording != null || view.unsavedText != null || !initial.hasPayload || target.projectFilter == null) return
        if (initial.message == null && initial.creation == null &&
            view.options?.supportsDraftChoice(initial.modelChoice) != true) return
        catalogJob?.cancel()
        runSubmission(initial.id) {
            val marked = initial.copy(submittedAt = initial.submittedAt ?: now(), updatedAt = now())
            storage.commitNewChatDraft(initial, marked, { verify(target) })
            publishCommitted(marked)
            val source = captured(target, requireCreation = initial.thread == null && initial.creation == null)
            val verifyOwner = source.captureOwner()
            fun verified() { verify(target); verifyOwner() }
            var draft = marked
            fun showOptions(options: ComposerOptions) {
                if (view.activeId == initial.id) view = view.copy(options = options.copy(speed = null, canStop = false))
            }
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
                    submissionError(initial.id, "Delivery is still unconfirmed. The draft and exact request have been kept.")
                    return@runSubmission
                }
                complete(draft, thread, ::verified)
                return@runSubmission
            }

            if (draft.creation == null && draft.thread == null) {
                val options = source.authorized { newComposer(it) }
                showOptions(options)
                if (!options.supportsDraftChoice(draft.modelChoice)) {
                    val next = resolveChoice(draft, options)
                    if (next != draft) save(next)
                    return@runSubmission
                }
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
                    submissionError(initial.id, "Chat creation is still unconfirmed. Retry checks the same creation request.")
                    return@runSubmission
                }
                val thread = checkNotNull(result.thread)
                require(thread.id.isNotBlank() && thread.projectId == request.projectId && (!request.projectless || thread.project == null))
                // Clearing A and binding its returned thread are one durable change.
                save(draft.copy(creation = null, thread = thread.copy(projectMembershipKnown = true)))
            }

            val thread = checkNotNull(draft.thread)
            val options = source.authorized { composer(it, thread.id) }
            showOptions(options)
            val choice = draft.modelChoice?.takeIf(options::supportsDraftChoice)
            if (choice == null) {
                val next = resolveChoice(draft, options)
                if (next != draft) save(next)
                return@runSubmission
            }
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
                submissionError(initial.id, "Delivery is unconfirmed. Retry checks the exact request without sending again.")
                return@runSubmission
            }
            complete(draft, thread, ::verified)
        }
    }

    private suspend fun complete(draft: NewChatDraft, thread: Chat, verify: () -> Unit) {
        storage.commitNewChatDraft(draft, null, verify,
            acceptedDestination = LastMobileDestination(draft.destination.copy(sourceThreadId = null), now(), draft.modelChoice,
                draft.destination.projectFilter.takeIf { draft.modelChoice != null }))
        accepted(draft, thread)
        view = view.copy(submissionErrors = view.submissionErrors - draft.id)
        if (view.activeId == draft.id) {
            clearEditor()
            open(draft.destination.origin, thread)
        } else restore()
        files?.remove(draft.files)
    }

    private fun submissionError(id: String, message: String) {
        if (id in view.drafts) view = view.copy(submissionErrors = view.submissionErrors + (id to message))
    }

    private fun runSubmission(id: String, block: suspend () -> Unit) {
        if (id in submissions || view.busy) return
        view = view.copy(submittingIds = view.submittingIds + id, editorError = null,
            submissionErrors = view.submissionErrors - id, optionsBusy = false)
        val job = scope.launch(start = CoroutineStart.LAZY) {
            try { block() }
            catch (error: Exception) {
                currentCoroutineContext().ensureActive()
                submissionError(id, error.message ?: "The selected PC could not confirm the action. The draft has been kept.")
            } finally {
                if (submissions[id] == currentCoroutineContext()[Job]) {
                    submissions.remove(id)
                    view = view.copy(submittingIds = view.submittingIds - id)
                    if (view.activeId == id && view.options == null) refresh()
                }
            }
        }
        submissions[id] = job
        job.start()
    }

    private fun run(block: suspend () -> Unit) {
        if (operationJob?.isActive == true || view.busy) return
        view = view.copy(editorBusy = true, editorError = null)
        val job = scope.launch(start = CoroutineStart.LAZY) {
            try { block() }
            catch (error: Exception) {
                currentCoroutineContext().ensureActive()
                showError(error.message ?: "The selected PC could not confirm the action. The draft has been kept.")
            } finally {
                if (operationJob == currentCoroutineContext()[Job]) view = view.copy(editorBusy = false)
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
