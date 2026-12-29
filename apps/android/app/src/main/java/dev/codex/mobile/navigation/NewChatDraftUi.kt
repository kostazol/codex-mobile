package dev.codex.mobile

import androidx.activity.compose.BackHandler
import androidx.compose.foundation.BorderStroke
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxHeight
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.imePadding
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.safeDrawingPadding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.LazyListScope
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.IconButton
import androidx.compose.material3.LinearProgressIndicator
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.ModalBottomSheet
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.key
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalSoftwareKeyboardController
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.heading
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.semantics.stateDescription
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp

@OptIn(ExperimentalMaterial3Api::class)
@Composable
internal fun NewChatDraftScreen(newChats: NewChatDraftState, state: ScreenState, controller: MobileController,
    onClosed: (NewChatDestination?) -> Unit = {}) {
    val draft = newChats.active ?: return
    val target = draft.destination
    val coordinator = controller.newChatCoordinator
    val keyboard = LocalSoftwareKeyboardController.current
    var picker by rememberSaveable(draft.id) { mutableStateOf<String?>(null) }
    var discard by rememberSaveable(draft.id) { mutableStateOf(false) }
    val canChangeDestination = !draft.destinationLocked && !newChats.busy && newChats.recording == null
    val hasPendingRequest = draft.creation != null || draft.message != null
    val outgoing = if (newChats.submitting || hasPendingRequest) OutgoingMessage(
        draft.message?.operationId ?: draft.id, draft.message?.text ?: draft.text, draft.files.map { it.name },
        if (newChats.submitting) OutgoingStatus.Sending else OutgoingStatus.Unconfirmed) else null
    val canDiscard = !newChats.busy && !hasPendingRequest && draft.hasContent
    val error = newChats.error
    val composerActions = remember(controller) { NewChatComposerActions(controller) }

    fun close() {
        keyboard?.hide()
        if (controller.closeNewChatDraft()) onClosed(target.takeIf { draft.hasSubmission || newChats.submitting })
    }

    BackHandler { close() }
    val synthesized = ScreenState(
        selectedId = draft.id,
        serverUrl = target.origin,
        draft = newChats.editorText.takeUnless { outgoing != null }.orEmpty(),
        attachments = if (outgoing != null) emptyList() else draft.files.map { DraftAttachment(it.id, it.name, it.mimeType, it.size) },
        composer = (newChats.options ?: ComposerOptions()).copy(
            fileUpload = newChats.options?.fileUpload?.takeIf { it.protocol == "chunks-v1" }
                ?: FileUploadPolicy("chunks-v1", 0),
            canSend = newChats.options?.supportsDraftChoice(draft.modelChoice) == true && target.projectFilter != null,
            canStop = false,
            queueOnly = false,
            speed = null,
        ),
        composerBusy = newChats.optionsBusy,
        settingsBusy = hasPendingRequest,
        sending = newChats.busy,
        selectedModel = draft.selection.model,
        selectedEffort = draft.modelChoice?.effort,
        selectedPluginIds = draft.selection.pluginIds,
        selectedPermission = draft.selection.permission,
        recordedDictation = newChats.recording,
    ).composerUi()
    val colors = MaterialTheme.colorScheme
    Surface(Modifier.fillMaxSize().testTag("new-chat-draft"), color = colors.background, contentColor = colors.onBackground) {
        Column(Modifier.fillMaxSize().safeDrawingPadding().imePadding()) {
            Box(Modifier.fillMaxWidth().padding(horizontal = 12.dp, vertical = 6.dp).heightIn(min = 48.dp)) {
                Text(stringResource(R.string.new_chat), style = MaterialTheme.typography.titleMedium,
                    textAlign = TextAlign.Center, maxLines = 2, overflow = TextOverflow.Ellipsis,
                    modifier = Modifier.align(Alignment.Center).padding(horizontal = 54.dp)
                        .semantics { heading() }.testTag("new-chat-title"))
                Surface(Modifier.align(Alignment.CenterStart), shape = CircleShape, color = colors.surfaceContainer,
                    border = BorderStroke(1.dp, colors.outlineVariant)) {
                    IconButton(onClick = ::close, enabled = !newChats.editorBusy,
                        modifier = Modifier.size(48.dp).testTag("new-chat-back")) {
                        ChatIcon(ChatGlyph.Back, stringResource(R.string.new_chat_close))
                    }
                }
                if (canDiscard) IconButton(onClick = { keyboard?.hide(); discard = true },
                    modifier = Modifier.align(Alignment.CenterEnd).testTag("new-chat-discard")) {
                    ChatIcon(ChatGlyph.Trash, stringResource(R.string.new_chat_discard))
                }
            }
            Box(Modifier.fillMaxWidth().weight(1f).padding(horizontal = 12.dp), contentAlignment = Alignment.BottomStart) {
                Column(Modifier.fillMaxWidth().verticalScroll(rememberScrollState()).padding(bottom = 12.dp)) {
                    when {
                        newChats.busy && outgoing == null -> LinearProgressIndicator(Modifier.fillMaxWidth().padding(8.dp))
                        error != null -> ErrorCard(error,
                            { if (hasPendingRequest) coordinator.submit() else coordinator.refresh() },
                            actionLabel = stringResource(if (hasPendingRequest) R.string.new_chat_retry else R.string.ui_retry))
                        hasPendingRequest && !newChats.busy -> ErrorCard(
                            stringResource(if (draft.message == null) R.string.new_chat_uncertain else R.string.new_chat_message_unconfirmed),
                            coordinator::submit, actionLabel = stringResource(R.string.new_chat_retry))
                    }
                    DestinationRow(ChatGlyph.Monitor, state.serverLabel(target.origin), "new-chat-pc",
                        canChangeDestination && state.savedServers.isNotEmpty()) { keyboard?.hide(); picker = "pc" }
                    DestinationRow(ChatGlyph.Folder, draftProjectName(target), "new-chat-project", canChangeDestination) {
                        keyboard?.hide()
                        picker = "project"
                    }
                    outgoing?.let { OutgoingMessageCard(it) }
                }
            }
            key(draft.id) {
                ChatComposer(synthesized.copy(settings = synthesized.settings.copy(newDraft = true),
                    dictation = composerActions.dictationUiActions.currentDictationUi()), composerActions)
            }
        }
    }

    if (picker == "pc") ModalBottomSheet(onDismissRequest = { picker = null }) {
        Text(stringResource(R.string.new_chat_select_pc), Modifier.padding(horizontal = 20.dp), style = MaterialTheme.typography.titleLarge)
        LazyColumn(contentPadding = PaddingValues(12.dp)) {
            items(state.savedServers, key = { it }) { origin ->
                OptionRow(state.serverLabel(origin), null, target.origin == origin, "draft-pc-option-$origin") {
                    coordinator.selectPc(origin)
                    picker = null
                }
            }
        }
    }
    if (picker == "project") ModalBottomSheet(onDismissRequest = { picker = null }) {
        DraftProjectChooser(target, state, controller) {
            coordinator.selectProject(it)
            picker = null
        }
    }
    if (discard) AlertDialog(
        onDismissRequest = { discard = false },
        title = { Text(stringResource(R.string.new_chat_discard_confirm)) },
        confirmButton = { TextButton(onClick = { discard = false; controller.cancelNewChatDictation(); coordinator.discard() }) {
            Text(stringResource(R.string.new_chat_discard))
        } },
        dismissButton = { TextButton(onClick = { discard = false }) { Text(stringResource(R.string.ui_cancel)) } },
    )
}

@Composable
private fun DestinationRow(glyph: ChatGlyph, value: String, tag: String, editable: Boolean, click: () -> Unit) {
    Row(Modifier.fillMaxWidth().heightIn(min = 48.dp).clickable(enabled = editable, onClick = click)
        .padding(horizontal = 8.dp).testTag(tag), verticalAlignment = Alignment.CenterVertically,
        horizontalArrangement = Arrangement.spacedBy(12.dp)) {
        ChatIcon(glyph, modifier = Modifier.size(20.dp))
        Text(value, Modifier.weight(1f, fill = false), maxLines = 2, overflow = TextOverflow.Ellipsis)
        if (editable) ChatIcon(ChatGlyph.ChevronDown, modifier = Modifier.size(16.dp))
    }
}

@Composable
private fun DraftProjectChooser(target: NewChatDestination, state: ScreenState, controller: MobileController, choose: (Project) -> Unit) {
    val connection = remember(target) { FeedConnection(target.origin, target.serverId, target.deviceId, target.accountEpoch) }
    val projects = remember(connection) { FeedProjects(target.origin, "") }
    val pcName = state.serverLabel(target.origin)
    Column(Modifier.fillMaxWidth().fillMaxHeight(.78f).padding(horizontal = 12.dp)) {
        Text(stringResource(R.string.new_chat_choose_project_on_pc, pcName),
            style = MaterialTheme.typography.titleLarge, modifier = Modifier.padding(8.dp))
        ProjectFeed(state, controller, projects, connection, openFolder = choose)
    }
}

@Composable
private fun draftProjectName(target: NewChatDestination) = when (target.projectFilter) {
    PROJECTLESS_FILTER -> stringResource(R.string.ui_no_project)
    null -> stringResource(R.string.new_chat_choose_project)
    else -> target.projectName ?: target.projectFilter
}

internal fun LazyListScope.newChatDraftRows(state: NewChatDraftState, matching: List<NewChatDraft>,
    shortcuts: List<Map.Entry<String, NewChatShortcut>>, origin: String?, projectFilter: String?,
    onOpen: (String) -> Unit, serverNames: Map<String, String> = emptyMap()) {
    items(matching, key = { "new-chat-draft-${it.id}" }) { draft ->
        val target = draft.destination
        val pc = serverNames[target.origin] ?: target.origin.removePrefix("https://").removePrefix("http://")
        val snippet = draft.text.trim().ifBlank { draft.files.firstOrNull()?.name.orEmpty() }
        val project = draftProjectName(target)
        val context = listOfNotNull(pc.takeIf { origin == null }, project.takeIf { projectFilter == null })
        val sending = draft.id in state.submittingIds
        if (sending || draft.hasSubmission) {
            val status = stringResource(when {
                sending && draft.thread == null -> R.string.new_chat_creating
                sending -> R.string.message_sending
                draft.creation != null || draft.message != null -> R.string.new_chat_submission_unconfirmed
                else -> R.string.new_chat_submission_retry
            })
            LocalNewChatRow(draft.previewTitle.ifBlank { stringResource(R.string.new_chat) }, status, context,
                "resume-new-chat-${draft.id}", sending) { onOpen(draft.id) }
        } else {
            val details = (listOfNotNull(snippet.takeIf { it.isNotBlank() }) + context).joinToString(" · ")
            OptionRow(stringResource(R.string.new_chat_draft_label), details.takeIf { it.isNotEmpty() }, false,
                "resume-new-chat-${draft.id}") { onOpen(draft.id) }
        }
    }
    items(shortcuts, key = { "new-chat-draft-${it.key}" }) { (id, shortcut) ->
        val target = shortcut.destination
        val pc = serverNames[target.origin] ?: target.origin.removePrefix("https://").removePrefix("http://")
        val context = listOfNotNull(pc.takeIf { origin == null }, draftProjectName(target).takeIf { projectFilter == null })
        LocalNewChatRow(shortcut.chat.title, stringResource(R.string.new_chat_sent_syncing), context,
            "resume-new-chat-$id", false) { onOpen(id) }
    }
}

@Composable
private fun LocalNewChatRow(title: String, status: String, context: List<String>, tag: String, sending: Boolean, click: () -> Unit) {
    Surface(shape = RoundedCornerShape(16.dp), color = MaterialTheme.colorScheme.background,
        modifier = Modifier.fillMaxWidth().padding(horizontal = 6.dp).clickable(onClick = click)
            .semantics { stateDescription = status }.testTag(tag)) {
        Column(Modifier.heightIn(min = 48.dp).padding(horizontal = 10.dp, vertical = 8.dp),
            verticalArrangement = Arrangement.spacedBy(3.dp)) {
            Row(verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                Text(title, style = MaterialTheme.typography.bodyLarge, modifier = Modifier.weight(1f),
                    maxLines = 1, overflow = TextOverflow.Ellipsis)
                if (sending) CircularProgressIndicator(Modifier.size(18.dp), strokeWidth = 2.dp)
            }
            Text((listOf(status) + context).joinToString(" · "), style = MaterialTheme.typography.labelMedium,
                color = MaterialTheme.colorScheme.onSurfaceVariant, maxLines = 2, overflow = TextOverflow.Ellipsis)
        }
    }
}

private class NewChatComposerActions(private val controller: MobileController) :
    ComposerUiActions by controller.composerUiActions {
    private val drafts get() = controller.newChatCoordinator
    override val dictationUiActions = object : DictationUiActions {
        override fun currentDictationUi(): DictationUiState {
            val state = drafts.state.value
            val draft = state.active ?: return DictationUiState(UiConnection("", null, null), null, null, null, false)
            val target = draft.destination
            return DictationUiState(UiConnection(target.origin, target.serverId, target.accountEpoch), draft.id,
                null, state.recording?.target, true)
        }
        override fun startMainDictation() = controller.startNewChatDictation()
        override fun startQuestionDictation(questionId: String, turnId: String) = Unit
        override fun cancelRecordedDictation() = controller.cancelNewChatDictation()
        override fun finishRecordedDictation() = controller.finishNewChatDictation()
        override fun sendRecordedDictation() = controller.sendNewChatDictation()
        override fun retryRecordedDictation() = controller.retryNewChatDictation()
        override fun recordedDictationError(message: String, questionId: String?, turnId: String?,
            queueItemId: String?, queueEditContextId: String?) = drafts.showError(message)
    }
    override fun model(id: String) = drafts.selectModel(id)
    override fun effort(value: String) = drafts.selectEffort(value)
    override fun permission(value: String?) = drafts.selectPermission(value)
    override fun changeSpeed(tier: String?) = Unit
    override fun connectComposer() = drafts.refresh()
    override fun refreshComposer() = drafts.refresh()
    override fun draft(value: String) = drafts.updateText(value)
    override fun attach(source: AttachmentSource) = drafts.stage(listOf(source))
    override suspend fun previewAttachment(threadId: String, attachmentId: String) = drafts.previewFile(threadId, attachmentId)
    override fun attachAll(sources: List<AttachmentSource>) = drafts.stage(sources)
    override fun composerError(message: String?) = drafts.showError(message)
    override fun togglePlugin(id: String) = drafts.togglePlugin(id)
    override fun removeAttachment(attachmentId: String) = drafts.removeFile(attachmentId)
    override fun send() = drafts.submit()
    override fun sendNow() = drafts.submit()
}
