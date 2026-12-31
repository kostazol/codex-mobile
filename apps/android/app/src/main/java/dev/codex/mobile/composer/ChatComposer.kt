package dev.codex.mobile

import android.view.ViewTreeObserver
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.compose.BackHandler
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.foundation.background
import androidx.compose.foundation.BorderStroke
import androidx.compose.foundation.clickable
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.LazyRow
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.text.BasicTextField
import androidx.compose.foundation.text.selection.LocalTextSelectionColors
import androidx.compose.foundation.text.selection.TextSelectionColors
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.focus.onFocusChanged
import androidx.compose.ui.focus.FocusRequester
import androidx.compose.ui.focus.focusRequester
import androidx.compose.ui.graphics.SolidColor
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.platform.LocalFocusManager
import androidx.compose.ui.platform.LocalResources
import androidx.compose.ui.platform.LocalSoftwareKeyboardController
import androidx.compose.ui.platform.LocalView
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.clearAndSetSemantics
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.semantics.stateDescription
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.TextRange
import androidx.compose.ui.text.input.TextFieldValue
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.core.view.ViewCompat
import androidx.core.view.WindowInsetsCompat

private enum class DeliveryChoice { Review, Retry }

@OptIn(ExperimentalMaterial3Api::class)
@Composable internal fun ChatComposer(
    state: ComposerUiState,
    controller: ComposerUiActions,
    showPrediction: Boolean = true,
    onPredictionRequest: () -> Unit = {},
    onSend: () -> Unit = {},
) {
    val context = LocalContext.current
    val uiResources = LocalResources.current
    val keyboard = LocalSoftwareKeyboardController.current
    val focusManager = LocalFocusManager.current
    var sheet by rememberSaveable { mutableStateOf<String?>(null) }
    val reviewable = state.pendingCommand?.takeIf { !state.sending && it.canReviewDelivery }
    var deliveryChoice by remember(state.connection.origin, state.connection.accountEpoch, state.selectedId, reviewable) {
        mutableStateOf<DeliveryChoice?>(null)
    }
    var focused by remember { mutableStateOf(false) }
    val editorFocus = remember { FocusRequester() }
    val queueEdit = state.queueUi.queueEdit
    val goalEditor = state.goal.goalEditor.takeIf { queueEdit == null }
    val imeVisible = rememberImeVisibility()
    var focusedOffer by remember { mutableStateOf<ComposerPredictionOffer?>(null) }
    var predictionDraft by rememberSaveable(state.connection.origin, state.connection.accountEpoch, state.selectedId) { mutableStateOf(false) }
    val prediction = state.prediction?.takeIf { showPrediction && (!focused || focusedOffer === it) }
    val showPredictionClear = prediction != null ||
        predictionDraft && state.draft.isNotEmpty() && queueEdit == null && goalEditor == null &&
            state.recordedDictation == null && (showPrediction || (focused && imeVisible))
    val editorText = queueEdit?.text ?: goalEditor?.text ?: prediction?.text ?: state.draft
    val draftProblem = remember(editorText, goalEditor != null, prediction != null) {
        if (goalEditor == null && prediction == null) editorText.draftProblem() else null
    }
    var confirmClear by remember(state.connection, state.selectedId, state.draft, queueEdit?.contextId, goalEditor?.contextId) { mutableStateOf(false) }
    // Keep one mounted field and two bounded editing values. Opening a queued
    // message starts at its end; closing it restores the independent draft caret.
    var draftValue by remember(state.connection.origin, state.connection.accountEpoch, state.selectedId) { mutableStateOf(TextFieldValue(state.draft)) }
    var queueValue by remember(queueEdit?.contextId) { mutableStateOf(TextFieldValue(queueEdit?.text.orEmpty(), TextRange(queueEdit?.text?.length ?: 0))) }
    var goalValue by remember(goalEditor?.contextId) { mutableStateOf(TextFieldValue(goalEditor?.text.orEmpty(), TextRange(goalEditor?.text?.length ?: 0))) }
    var predictionValue by remember(state.prediction) {
        mutableStateOf(TextFieldValue(state.prediction?.text.orEmpty()))
    }
    val retainedValue = when {
        queueEdit != null -> queueValue
        goalEditor != null -> goalValue
        prediction != null -> predictionValue
        else -> draftValue
    }
    val editorValue = retainedValue.copy(text = editorText)
    SideEffect {
        // Match the String overload's external-text synchronization while retaining
        // selection and ongoing IME composition during ordinary input/dictation.
        if (editorValue.selection != retainedValue.selection || editorValue.composition != retainedValue.composition) {
            when {
                queueEdit != null -> queueValue = editorValue
                goalEditor != null -> goalValue = editorValue
                prediction != null -> predictionValue = editorValue
                else -> draftValue = editorValue
            }
        }
    }
    var pluginQuery by rememberSaveable { mutableStateOf("") }
    val expanded = state.settings.newDraft || (focused && imeVisible) || queueEdit != null || goalEditor != null || showPredictionClear
    val predictionPreview = state.prediction?.takeIf { !showPrediction && !expanded && (!focused || focusedOffer === it) }
    val placeholder = when {
        queueEdit != null -> R.string.composer_edit
        goalEditor != null -> R.string.goal_objective
        state.settings.newDraft -> R.string.new_chat_placeholder
        else -> R.string.composer_placeholder
    }
    val layoutDescription = editorLayoutDescription(expanded)
    val target = "${state.connection.origin}|${state.connection.accountEpoch}|${state.selectedId}|${queueEdit?.contextId}|${goalEditor?.contextId}"
    var previewId by remember(state.connection, target) { mutableStateOf<String?>(null) }
    val previewAttachments = state.attachments.filter { !it.uploading && it.error == null }
    val preview = previewAttachments.find { it.id == previewId }
    val threadId = state.selectedId
    if (preview != null && threadId != null && queueEdit == null && goalEditor == null) {
        key(state.connection, threadId, preview.id) {
            DraftAttachmentPreview(previewAttachments, preview.id, load = { controller.previewAttachment(threadId, it) },
                stillOpen = { previewId == preview.id }, close = { previewId = null })
        }
    } else if (previewId != null) {
        LaunchedEffect(previewId) { previewId = null }
    }
    val options = state.settings.composer
    val queueOnly = options?.queueOnly == true
    val showStop = state.pendingStop || !queueOnly && options?.canStop == true
    val stop: () -> Unit = {
        if (state.pendingStop) controller.retryCommand(state.selectedId, state.pendingCommand) else controller.stop()
    }
    val attachmentOptions = options?.takeIf { it.fileUpload?.protocol == "chunks-v1" }
    var fileTarget by remember { mutableStateOf<String?>(null) }
    val filePicker = rememberLauncherForActivityResult(ActivityResultContracts.OpenMultipleDocuments()) { uris ->
        if (uris.isNotEmpty() && fileTarget == target && queueEdit == null && goalEditor == null) {
            if (attachmentOptions == null) {
                fileTarget = null
                controller.composerError(uiResources.getString(R.string.ui_uploads_unavailable))
                return@rememberLauncherForActivityResult
            }
            var available = (attachmentOptions.attachmentCount - state.attachments.size).coerceAtLeast(0)
            val maximum = attachmentOptions.attachmentMaximum
            var rejected = false
            var unreadable = false
            var oversized = false
            val selected = mutableListOf<AttachmentSource>()
            uris.distinct().forEach { uri ->
                if (available == 0) rejected = true
                else try {
                    val source = DocumentInput.source(context, uri)
                    if (maximum != null && (maximum == 0L || (source.size ?: 0) > maximum)) oversized = true
                    else { selected += source; available-- }
                }
                catch (_: Exception) { unreadable = true }
            }
            controller.attachAll(selected)
            if (rejected || unreadable || oversized) controller.composerError(listOfNotNull(
                if (rejected) attachmentOptions.attachmentCount.let { uiResources.getQuantityString(R.plurals.ui_file_count_limit, it, it) } else null,
                if (oversized) if (maximum == null || maximum == 0L) uiResources.getString(R.string.ui_uploads_unavailable) else uiResources.getString(R.string.ui_file_size_limit, maximum / 1024) else null,
                if (unreadable) uiResources.getString(R.string.ui_file_unreadable) else null
            ).joinToString(" "))
        }
        fileTarget = null
    }
    val locked = state.sending || state.continuingInterruptedTurn || state.settings.settingsBusy || state.pendingSend || state.pendingStop || state.commandUncertain || goalEditor != null && (state.goal.goalBusy || state.goal.goalPending)
    val editLocked = queueEdit != null && (state.queueUi.queueMutating || state.queueUi.pendingQueueMutation || state.queueUi.queueMutationUncertain)
    val editable = !locked && state.recordedDictation == null && queueEdit == null
    val dictationEnabled = draftProblem == null && !locked && !editLocked && state.recordedDictation == null && (queueEdit == null || state.queueUi.queueEditError == null)
    val dictation = rememberRecordedDictationActions(state.dictation, controller.dictationUiActions, dictationEnabled)
    val recordingTarget = DictationTarget(state.selectedId.orEmpty(), queueItemId = queueEdit?.itemId, queueEditContextId = queueEdit?.contextId)
    val recording = state.recordedDictation?.takeIf { it.target == recordingTarget }
    val replacingEditor = recording != null && recording.phase != "error"
    val editorEditable = !locked && !editLocked && (state.recordedDictation == null || recording?.canEditDraft == true)
    val unavailableSelectedPlugins = queueEdit == null && goalEditor == null && options?.pluginsAvailable == false && state.selectedPluginIds.isNotEmpty()
    val hasPayload = if (goalEditor != null) goalEditor.text.isNotBlank() else state.draft.isNotBlank() || state.attachments.isNotEmpty()
    val canSend = draftProblem == null && !state.continuingInterruptedTurn && when {
        queueEdit != null -> state.queueUi.queueEditCanSave
        goalEditor != null -> state.goal.goalComposerCanSubmit && !locked
        prediction != null -> state.predictionCanSend && !locked
        else -> (options?.canSend == true || state.pendingSend) &&
            (state.pendingSend || (hasPayload && !unavailableSelectedPlugins && state.attachments.none { it.uploading || it.error != null })) &&
            !state.sending && !state.settings.settingsBusy && !state.commandUncertain && !state.pendingStop && state.recordedDictation == null
    }
    val canStop = showStop && !state.sending && !state.continuingInterruptedTurn && !state.settings.settingsBusy && !state.commandUncertain && !state.pendingSend && state.recordedDictation == null
    val continuation = state.continueAction
    val predictionTarget = state.predictionTarget
    val composing = focused && imeVisible
    fun rememberAcceptedPrediction(value: TextFieldValue) {
        draftValue = value
        predictionDraft = value.text.isNotEmpty()
    }
    fun editPrediction(offer: ComposerPredictionOffer, value: TextFieldValue) {
        if (controller.acceptPrediction(offer, value.text)) rememberAcceptedPrediction(value)
    }
    LaunchedEffect(state.draft) {
        if (state.draft.isEmpty()) predictionDraft = false
    }
    LaunchedEffect(composing, predictionTarget, state.prediction) {
        if (composing && predictionTarget != null && (state.prediction == null || state.prediction !== focusedOffer))
            controller.dismissPrediction(predictionTarget)
    }
    val openSheet: (String) -> Unit = { keyboard?.hide(); sheet = it }
    val hasQueue = state.queueUi.outgoing.isNotEmpty() || state.queueUi.queue?.takeIf { it.threadId == state.selectedId }?.let { it.items.isNotEmpty() || it.legacyItems.isNotEmpty() } == true || !LocalConversationRecovery.current && state.queueUi.queueError != null || state.queueUi.queueMutationError != null || state.queueUi.pendingQueueMutation
    val hasTray = hasQueue || state.goal.hasGoalTray()
    ChatGoalDialog(state.goal, controller.goalActions)
    val compactShell = !hasTray && queueEdit == null && !expanded && state.selectedPluginIds.isEmpty() && state.attachments.isEmpty() && recording == null
    LaunchedEffect(state.selectedId) {
        if (state.settings.newDraft && !locked) {
            editorFocus.requestFocus()
            keyboard?.show()
        }
    }
    LaunchedEffect(queueEdit?.contextId) {
        sheet = null
        if (queueEdit != null) { draftValue = draftValue.copy(composition = null); editorFocus.requestFocus(); keyboard?.show() }
    }
    LaunchedEffect(goalEditor?.contextId) {
        if (goalEditor != null) {
            sheet = null
            draftValue = draftValue.copy(composition = null)
            editorFocus.requestFocus()
            keyboard?.show()
        }
    }
    LaunchedEffect(goalEditor?.contextId, state.goal.activityCurrent) {
        if (goalEditor != null && state.goal.activityCurrent && state.goal.goalPage == null && !state.goal.goalBusy) controller.goalActions.refreshGoal()
    }
    LaunchedEffect(sheet, state.selectedId, queueOnly) {
        if (sheet == "context" && !state.settings.newDraft && (queueOnly || !state.goal.canBeginGoalComposer) && !state.isSubagent && goalEditor == null) {
            controller.goalActions.refreshGoal()
        }
    }
    Column(Modifier.fillMaxWidth().padding(horizontal = if (compactShell) 32.dp else 12.dp).padding(bottom = 12.dp), verticalArrangement = Arrangement.spacedBy(if (hasTray) 0.dp else 8.dp)) {
        val message = state.settings.composerError
            ?.takeIf { queueEdit == null && (!LocalConversationRecovery.current || !state.settings.composerErrorIsLoad || state.pendingSend || state.pendingStop || state.commandUncertain) }
            ?.let { if (state.settings.composerHandoffWaiting) stringResource(R.string.ui_composer_desktop_handoff_waiting) else it }
        if (reviewable != null && queueEdit == null) {
            Surface(shape = RoundedCornerShape(14.dp), color = MaterialTheme.colorScheme.errorContainer) {
                Column(Modifier.fillMaxWidth().padding(horizontal = 12.dp).padding(top = 12.dp)) {
                    Text(userErrorText(message ?: uncertainCommandMessage(reviewable)),
                        style = MaterialTheme.typography.bodySmall, color = MaterialTheme.colorScheme.onErrorContainer)
                    TextButton(onClick = { deliveryChoice = DeliveryChoice.Review }, modifier = Modifier.testTag("delivery-reviewed")) {
                        Text(stringResource(R.string.ui_conversation_reviewed))
                    }
                }
            }
        } else if (message != null) {
            ErrorCard(message, {
                when {
                    state.pendingStop -> controller.retryCommand(state.selectedId, state.pendingCommand)
                    state.settings.composerErrorIsLoad -> controller.refreshComposer()
                    else -> controller.composerError(null)
                }
            }, actionLabel = stringResource(when {
                state.settings.composerHandoffWaiting -> R.string.ui_refresh
                state.pendingStop || state.settings.composerErrorIsLoad -> R.string.ui_retry
                else -> R.string.ui_dismiss
            }))
        } else if (queueOnly && options?.canSend == false && hasPayload && editable && goalEditor == null && !state.isSubagent && !state.settings.composerBusy) {
            ErrorCard(
                stringResource(R.string.ui_composer_queue_send_unavailable),
                controller::refreshComposer,
                modifier = Modifier.testTag("composer-queue-send-unavailable"),
                actionLabel = stringResource(R.string.ui_refresh),
            )
        }
        val continuationFeedback = when {
            state.continuation?.attempt?.uncertain == true -> R.string.ui_continue_response_uncertain
            state.continuation?.attempt?.failed == true -> R.string.ui_continue_response_failed
            else -> null
        }
        continuationFeedback?.let {
            Text(stringResource(it), modifier = Modifier.testTag("continue-response-feedback"),
                style = MaterialTheme.typography.bodySmall, color = MaterialTheme.colorScheme.error)
        }
        if (hasTray) {
            ChatQueue(state.queueUi, controller.queueActions, maxListHeight = if (imeVisible) 120.dp else 180.dp, attached = true)
        }
        Surface(shape = if (hasTray) RoundedCornerShape(bottomStart = 28.dp, bottomEnd = 28.dp) else RoundedCornerShape(28.dp), color = MaterialTheme.colorScheme.surfaceContainer, border = BorderStroke(1.dp, MaterialTheme.colorScheme.outlineVariant), modifier = Modifier.fillMaxWidth().testTag("composer-shell")) {
            Column {
                if (goalEditor != null) GoalComposerFeedback(state.goal, controller.goalActions)
                if (queueEdit != null) {
                    Row(Modifier.fillMaxWidth().padding(start = 16.dp, end = 6.dp).testTag("queue-edit-context"), verticalAlignment = Alignment.CenterVertically) {
                        Text(stringResource(R.string.ui_editing_queue), style = MaterialTheme.typography.labelMedium, color = MaterialTheme.colorScheme.onSurfaceVariant, modifier = Modifier.weight(1f))
                        TextButton(onClick = controller.queueActions::cancelQueueEdit, modifier = Modifier.heightIn(min = 48.dp).testTag("queue-edit-cancel")) { Text(stringResource(R.string.ui_cancel)) }
                    }
                    val editError = state.queueUi.queueEditError
                    if (editError != null) {
                        Text(userErrorText(editError), style = MaterialTheme.typography.bodySmall, color = MaterialTheme.colorScheme.error,
                            modifier = Modifier.padding(horizontal = 16.dp).testTag("queue-edit-error"))
                    } else if (queueEdit.saveConflict && state.queueUi.queueEditCanSave) {
                        Text(stringResource(R.string.queue_edit_retry), style = MaterialTheme.typography.bodySmall,
                            modifier = Modifier.padding(horizontal = 16.dp).testTag("queue-edit-retry"))
                    }
                    if (queueEdit.item.attachments.isNotEmpty() || queueEdit.item.message.pluginIds.isNotEmpty()) LazyRow(contentPadding = PaddingValues(horizontal = 12.dp), horizontalArrangement = Arrangement.spacedBy(6.dp)) {
                        items(queueEdit.item.attachments, key = { "file-${it.id}" }) { file ->
                            Surface(shape = RoundedCornerShape(12.dp), color = MaterialTheme.colorScheme.surfaceContainerHigh, modifier = Modifier.widthIn(max = 240.dp).testTag("queue-edit-attachment-${file.id}").semantics(mergeDescendants = true) {}) {
                                Row(Modifier.padding(horizontal = 10.dp, vertical = 8.dp), verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(6.dp)) {
                                    ChatIcon(ChatGlyph.File, modifier = Modifier.size(16.dp))
                                    Text(file.name, maxLines = 1, overflow = TextOverflow.Ellipsis, style = MaterialTheme.typography.labelMedium)
                                }
                            }
                        }
                        items(queueEdit.item.message.pluginIds, key = { "plugin-$it" }) { id ->
                            val label = options?.plugins?.find { it.id == id }?.label ?: id.substringBefore('@')
                            Text(label, maxLines = 1, overflow = TextOverflow.Ellipsis, style = MaterialTheme.typography.labelMedium, color = MaterialTheme.colorScheme.onSurfaceVariant, modifier = Modifier.widthIn(max = 240.dp).padding(8.dp).testTag("queue-edit-plugin-$id"))
                        }
                    }
                }
                if (queueEdit == null && goalEditor == null && state.selectedPluginIds.isNotEmpty()) LazyRow(contentPadding = PaddingValues(horizontal = 12.dp, vertical = 6.dp), horizontalArrangement = Arrangement.spacedBy(6.dp)) {
                    items(state.selectedPluginIds, key = { it }) { id ->
                        val label = options?.plugins?.find { it.id == id }?.label ?: id.substringBefore('@')
                        InputChip(selected = true, onClick = { openSheet("plugins") }, enabled = editable,
                            label = { Text(label, maxLines = 1, overflow = TextOverflow.Ellipsis) },
                            trailingIcon = { IconButton(onClick = { controller.togglePlugin(id) }, enabled = editable, modifier = Modifier.size(44.dp).testTag("remove-plugin-$id")) { ChatIcon(ChatGlyph.Close, stringResource(R.string.ui_remove_named, label), modifier = Modifier.size(14.dp)) } },
                            modifier = Modifier.widthIn(max = 240.dp).testTag("plugin-selected-$id"))
                    }
                }
                if (unavailableSelectedPlugins) {
                    Text(options?.pluginsUnavailableReason?.let { userErrorText(it) } ?: stringResource(R.string.ui_plugins_send_note),
                        style = MaterialTheme.typography.bodySmall, color = MaterialTheme.colorScheme.error, modifier = Modifier.padding(horizontal = 16.dp).testTag("selected-plugins-unavailable"))
                    TextButton(onClick = controller::refreshComposer, enabled = !state.settings.composerBusy, modifier = Modifier.testTag("composer-plugins-retry")) { Text(stringResource(R.string.ui_retry_plugins)) }
                }
                if (queueEdit == null && goalEditor == null && state.attachments.isNotEmpty()) LazyRow(contentPadding = PaddingValues(start = 12.dp, end = 12.dp, top = 12.dp), horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                    items(state.attachments, key = { it.id }) { attachment ->
                        Surface(shape = RoundedCornerShape(14.dp), color = MaterialTheme.colorScheme.surfaceContainerHigh, modifier = Modifier.widthIn(max = 250.dp).testTag("attachment-${attachment.id}")) {
                            Row(verticalAlignment = Alignment.CenterVertically) {
                                val previewLabel = stringResource(R.string.draft_attachment_preview_named, attachment.name)
                                Row(Modifier.weight(1f, false).testTag("preview-attachment-${attachment.id}")
                                    .clickable(enabled = !attachment.uploading && attachment.error == null, onClickLabel = previewLabel, role = Role.Button) {
                                        keyboard?.hide(); previewId = attachment.id
                                    }.padding(start = 12.dp, top = 8.dp, bottom = 8.dp),
                                    verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                                    if (attachment.uploading) CircularProgressIndicator(Modifier.size(18.dp), strokeWidth = 2.dp) else ChatIcon(ChatGlyph.File, modifier = Modifier.size(18.dp), tint = if (attachment.error != null) MaterialTheme.colorScheme.error else MaterialTheme.colorScheme.onSurfaceVariant)
                                    Column(Modifier.weight(1f, false)) {
                                        Text(attachment.name, maxLines = 1, overflow = TextOverflow.Ellipsis, style = MaterialTheme.typography.labelMedium)
                                        Text(if (attachment.uploading) stringResource(R.string.ui_uploading_size, attachmentSize(attachment.uploadedBytes)) else attachment.error?.let { userErrorText(it) } ?: attachmentSize(attachment.size), maxLines = 2, overflow = TextOverflow.Ellipsis, style = MaterialTheme.typography.labelSmall, color = if (attachment.error != null) MaterialTheme.colorScheme.error else MaterialTheme.colorScheme.onSurfaceVariant)
                                    }
                                }
                                if (attachment.error != null && attachment.expiresAt == null) TextButton(onClick = { controller.retryAttachment(attachment.id) }, enabled = editable, modifier = Modifier.testTag("retry-attachment-${attachment.id}")) { Text(stringResource(R.string.ui_retry)) }
                                IconButton(onClick = { controller.removeAttachment(attachment.id) }, enabled = editable, modifier = Modifier.testTag("remove-attachment-${attachment.id}")) { ChatIcon(ChatGlyph.Close, stringResource(R.string.ui_remove_named, attachment.name), modifier = Modifier.size(16.dp)) }
                            }
                        }
                    }
                }
                if (draftProblem != null) DraftLimitNotice(editorText, draftProblem)
                if (recording?.phase == "error") RecordedDictationControls(recording, controller.dictationUiActions, goal = goalEditor != null)
                ComposerControlLayout(expanded = expanded, leading = {
                    Row(Modifier.fillMaxWidth(), verticalAlignment = Alignment.CenterVertically) {
                        IconButton(onClick = { openSheet("context") }, enabled = editable, modifier = Modifier.size(48.dp).testTag("composer-add")) { ComposerIcon(ChatGlyph.Plus, stringResource(R.string.ui_add_files_plugins)) }
                        if (expanded && (!queueOnly || queueEdit != null)) Box(Modifier.size(48.dp), contentAlignment = Alignment.Center) {
                            ComposerPermissionControl(state.settings, controller, editable)
                        }
                    }
                    }, editor = {
                    val selectionColors = LocalTextSelectionColors.current
                    CompositionLocalProvider(LocalTextSelectionColors provides if (replacingEditor) TextSelectionColors(Color.Transparent, Color.Transparent) else selectionColors) {
                    Box(Modifier.fillMaxWidth()) {
                        val horizontal = if (expanded) 16.dp else 2.dp
                        BasicTextField(value = editorValue, onValueChange = { value ->
                            if (editorEditable) {
                                if (prediction != null) {
                                    if (value.text == editorText) predictionValue = value
                                    else editPrediction(prediction, value)
                                } else {
                                    if (queueEdit != null) queueValue = value else if (goalEditor != null) goalValue = value else draftValue = value
                                    if (value.text != editorText) {
                                        if (queueEdit != null) controller.queueActions.queueEditText(value.text)
                                        else controller.draft(value.text)
                                    }
                                }
                            }
                        }, enabled = (editorEditable && predictionPreview == null) || replacingEditor,
                            readOnly = queueEdit?.recoveryRequired == true,
                            maxLines = if (!expanded) 1 else if (draftProblem != null) 3 else 6,
                            textStyle = MaterialTheme.typography.bodyLarge.copy(color = MaterialTheme.colorScheme.onSurface),
                            cursorBrush = SolidColor(MaterialTheme.colorScheme.onSurface),
                            modifier = Modifier.fillMaxWidth().heightIn(min = 48.dp, max = 180.dp)
                                .padding(start = horizontal, end = if (showPredictionClear) 52.dp else horizontal, top = 12.dp, bottom = 12.dp)
                                .focusRequester(editorFocus).onFocusChanged {
                                    val gained = it.isFocused && !focused
                                    focused = it.isFocused
                                    if (!focused) focusedOffer = null
                                    if (gained) {
                                        focusedOffer = prediction
                                        if (prediction != null && state.predictionSendBlock != null)
                                            editPrediction(prediction, editorValue)
                                        if (prediction == null && predictionTarget != null)
                                            controller.dismissPrediction(predictionTarget)
                                    }
                                }
                                .then(if (replacingEditor || predictionPreview != null) Modifier.clearAndSetSemantics {}
                                    else Modifier.testTag("draft-input").semantics { stateDescription = layoutDescription }),
                            decorationBox = { input -> Box {
                                if (editorText.isEmpty() && predictionPreview == null)
                                    Text(stringResource(placeholder), style = MaterialTheme.typography.bodyLarge,
                                        color = MaterialTheme.colorScheme.onSurfaceVariant, maxLines = 1, overflow = TextOverflow.Ellipsis)
                                input()
                            } })
                        if (predictionPreview != null) Box(
                            Modifier.matchParentSize().clickable(role = Role.Button,
                                onClickLabel = stringResource(R.string.ui_expand_composer_prediction), onClick = onPredictionRequest)
                                .testTag("composer-prediction-preview").padding(horizontal = horizontal),
                            contentAlignment = Alignment.CenterStart,
                        ) {
                            Text(predictionPreview.text, style = MaterialTheme.typography.bodyLarge,
                                color = MaterialTheme.colorScheme.onSurface, maxLines = 1, overflow = TextOverflow.Ellipsis)
                        }
                        if (showPredictionClear) Box(Modifier.align(Alignment.TopEnd).testTag("composer-prediction")) {
                            IconButton(enabled = editorEditable, modifier = Modifier.testTag("composer-prediction-dismiss"), onClick = {
                                if (prediction != null) {
                                    controller.dismissPrediction(prediction)
                                    keyboard?.hide()
                                    focusManager.clearFocus()
                                } else {
                                    confirmClear = true
                                }
                            }) {
                                ChatIcon(ChatGlyph.Close, stringResource(if (prediction == null) R.string.draft_clear else R.string.ui_dismiss_composer_prediction), modifier = Modifier.size(18.dp))
                            }
                        }
                    }
                    }
                    }, trailing = {
                    Row(Modifier.fillMaxWidth(), verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.End) {
                        IconButton(onClick = dictation.start, enabled = dictationEnabled, modifier = Modifier.size(48.dp).testTag("voice-input")) { ComposerIcon(ChatGlyph.Mic, if (queueEdit != null) stringResource(R.string.ui_dictate_edit) else if (goalEditor != null) stringResource(R.string.goal_dictate) else stringResource(R.string.ui_dictate_message)) }
                        if (continuation != null) ComposerPrimaryAction(onClick = {
                            keyboard?.hide()
                            if (controller.continueInterruptedTurn(continuation.owner, continuation.turnId)) onSend()
                        }, enabled = continuation.enabled, modifier = Modifier.testTag("continue-response")) {
                            if (continuation.attempt?.busy == true) {
                                val label = stringResource(R.string.ui_continuing_response)
                                CircularProgressIndicator(Modifier.size(18.dp).semantics { contentDescription = label },
                                    color = MaterialTheme.colorScheme.onSurfaceVariant, strokeWidth = 2.dp)
                            } else ComposerIcon(ChatGlyph.Play, stringResource(R.string.ui_continue_response))
                        }
                        else if (queueEdit == null && goalEditor == null && showStop && (!hasPayload || state.pendingStop) && !state.pendingSend) ComposerPrimaryAction(onClick = stop, enabled = canStop, modifier = Modifier.testTag("stop-message")) { ChatIcon(ChatGlyph.Stop, if (state.pendingStop) stringResource(R.string.ui_retry_stop) else stringResource(R.string.ui_stop)) }
                        else ComposerPrimaryAction(onClick = {
                            keyboard?.hide()
                            when {
                                queueEdit != null -> controller.queueActions.saveQueueEdit()
                                state.pendingSend -> deliveryChoice = DeliveryChoice.Retry
                                prediction != null -> {
                                    if (controller.sendPrediction(prediction)) {
                                        focusManager.clearFocus()
                                        onSend()
                                    }
                                }
                                else -> {
                                    if (!state.settings.newDraft && goalEditor == null) focusManager.clearFocus()
                                    onSend()
                                    controller.send()
                                }
                            }
                        }, enabled = canSend, modifier = Modifier.testTag("send-message")) {
                            if (state.sending || (queueEdit != null && state.queueUi.queueMutating) || goalEditor != null && state.goal.goalBusy) CircularProgressIndicator(Modifier.size(18.dp), color = MaterialTheme.colorScheme.onPrimary, strokeWidth = 2.dp)
                            else ComposerIcon(when {
                                queueEdit != null -> ChatGlyph.Check
                                state.pendingSend && !state.commandUncertain -> ChatGlyph.Retry
                                else -> ChatGlyph.Send
                            }, stringResource(when {
                                queueEdit != null -> R.string.ui_save_queue
                                goalEditor != null -> if (goalEditor.action == "edit") R.string.goal_save else R.string.goal_create_action
                                state.pendingSend && !state.commandUncertain -> R.string.ui_retry_send
                                prediction != null -> R.string.ui_send_composer_prediction
                                else -> R.string.ui_send_message
                            }), tint = if (canSend) MaterialTheme.colorScheme.onPrimary else MaterialTheme.colorScheme.onSurfaceVariant)
                        }
                    }
                }, settings = { Row(verticalAlignment = Alignment.CenterVertically) {
                    if (goalEditor != null) GoalModeControl(state.goal, controller.goalActions)
                    if (prediction != null || !queueOnly || queueEdit != null) {
                        val displayed = prediction?.displaySettings(state.settings.selectedModel, state.settings.selectedEffort)
                        val settings = displayed?.let { state.settings.copy(selectedModel = it.model, selectedEffort = it.effort) } ?: state.settings
                        val modifier = Modifier.weight(1f).then(if (prediction != null) Modifier.testTag("composer-prediction-settings") else Modifier)
                        Box(modifier) {
                            ComposerModelControl(settings, controller, editable, allowSpeed = prediction == null,
                                onModel = { id ->
                                    if (prediction == null) controller.model(id)
                                    else if (controller.choosePredictionModel(prediction, id)) rememberAcceptedPrediction(editorValue)
                                }, onEffort = { value ->
                                    if (prediction == null) controller.effort(value)
                                    else if (controller.choosePredictionEffort(prediction, value)) rememberAcceptedPrediction(editorValue)
                                })
                        }
                    }
                } }, replacement = if (replacingEditor) ({ RecordedDictationControls(recording!!, controller.dictationUiActions, goal = goalEditor != null) }) else null)
                if (prediction != null) state.predictionSendBlock?.let { ComposerPredictionSendReason(it) }
                if (state.settings.composerBusy || goalEditor != null && state.goal.goalBusy) LinearProgressIndicator(Modifier.fillMaxWidth().height(2.dp), color = MaterialTheme.colorScheme.onSurfaceVariant)
            }
        }
    }
    if (sheet != null) ModalBottomSheet(onDismissRequest = { sheet = null }, containerColor = MaterialTheme.colorScheme.surfaceContainerLow) {
        Row(Modifier.fillMaxWidth().padding(start = 22.dp, end = 8.dp), verticalAlignment = Alignment.CenterVertically) {
            Text(stringResource(if (sheet == "context") R.string.ui_add_title else R.string.ui_plugins), style = MaterialTheme.typography.titleLarge, modifier = Modifier.weight(1f))
            IconButton(onClick = { sheet = null }) { ChatIcon(ChatGlyph.Close, stringResource(R.string.ui_close_options)) }
        }
        if (sheet == "plugins" && options?.pluginsAvailable != false) OutlinedTextField(pluginQuery, { pluginQuery = it }, placeholder = { Text(stringResource(R.string.ui_search_plugins)) }, leadingIcon = { ChatIcon(ChatGlyph.Search) }, singleLine = true, shape = RoundedCornerShape(20.dp), modifier = Modifier.fillMaxWidth().padding(horizontal = 20.dp, vertical = 8.dp).testTag("plugin-search"))
        LazyColumn(Modifier.fillMaxWidth().heightIn(max = 440.dp).navigationBarsPadding(), contentPadding = PaddingValues(start = 12.dp, end = 12.dp, bottom = 20.dp)) {
            when (sheet) {
                "context" -> {
                    item {
                        OptionRow(stringResource(R.string.ui_attach_files), stringResource(if (attachmentOptions != null) R.string.ui_attach_note else R.string.ui_attach_unavailable), false, "attach-file",
                            enabled = editable && goalEditor == null && state.attachments.size < (attachmentOptions?.attachmentCount ?: 0)) {
                            sheet = null; fileTarget = target; filePicker.launch(arrayOf("*/*"))
                        }
                    }
                    item {
                        val unavailableGoal = goalCapabilityMessage(state.goal.currentPage?.unavailableCode)
                        if (state.goal.canBeginGoalComposer || goalEditor != null || unavailableGoal != null) {
                            OptionRow(stringResource(R.string.chat_goal), unavailableGoal ?: stringResource(R.string.goal_mode_description),
                                goalEditor != null, "composer-goal", enabled = draftProblem == null && editable && !state.isSubagent && !state.goal.goalPending &&
                                    !state.goal.goalBusy && (goalEditor != null || state.goal.canBeginGoalComposer)) {
                                sheet = null
                                if (goalEditor != null) controller.goalActions.cancelGoalComposer() else controller.goalActions.beginGoalComposer()
                            }
                        }
                    }
                    item { OptionRow(stringResource(R.string.ui_plugins), stringResource(if (options?.pluginsAvailable == false) R.string.ui_plugins_unavailable_note else R.string.ui_plugins_note), false, "plugin-picker", enabled = editable && goalEditor == null && options != null) { pluginQuery = ""; sheet = "plugins" } }
                    if (predictionTarget != null) item {
                        OptionRow(
                            stringResource(R.string.ui_request_composer_prediction), null, false, "composer-prediction-request",
                            enabled = editable && !state.predictionBusy,
                        ) {
                            sheet = null
                            focusManager.clearFocus()
                            keyboard?.hide()
                            controller.requestPrediction(predictionTarget)
                            onPredictionRequest()
                        }
                    }
                    if (!state.settings.newDraft && !queueOnly && hasPayload && goalEditor == null) item { OptionRow(stringResource(R.string.ui_send_now), stringResource(R.string.ui_send_now_note), false, "send-message-now", enabled = canSend && editable) { sheet = null; keyboard?.hide(); onSend(); controller.sendNow() } }
                    if ((hasPayload || goalEditor != null) && showStop) item { OptionRow(stringResource(if (state.pendingStop) R.string.ui_retry_stop else R.string.ui_stop), null, false, "stop-message", enabled = canStop) { sheet = null; stop() } }
                    if (state.settings.offersDesktopHandoff && !state.isSubagent && goalEditor == null) item {
                        OptionRow(stringResource(R.string.ui_composer_desktop_handoff), stringResource(R.string.ui_composer_desktop_handoff_note), false,
                            "composer-desktop-handoff", enabled = editable && !state.settings.composerBusy && !state.queueUi.queueMutating && !state.queueUi.pendingQueueMutation) {
                            sheet = null
                            controller.connectDesktopHandoff()
                        }
                    }
                    if (queueOnly && goalEditor == null) item {
                        val saved = options?.lastSavedDesktopSettings
                        val model = saved?.model?.takeIf { it.isNotBlank() }
                        val effort = saved?.effort?.takeIf { it.isNotBlank() }?.let { composerEffortLabel(it) }
                        if (model != null || effort != null) {
                            Column(Modifier.padding(horizontal = 12.dp, vertical = 8.dp).testTag("desktop-saved-composer-settings")) {
                                Text(stringResource(R.string.ui_composer_desktop_saved), style = MaterialTheme.typography.bodySmall, color = MaterialTheme.colorScheme.onSurfaceVariant)
                                Text(listOfNotNull(model, effort).joinToString(" · "), style = MaterialTheme.typography.bodyMedium)
                            }
                        }
                        if (!state.settings.offersDesktopHandoff) Text(
                            stringResource(R.string.ui_composer_desktop_actions),
                            modifier = Modifier.padding(horizontal = 12.dp, vertical = 8.dp).testTag("composer-queue-only"),
                            style = MaterialTheme.typography.bodySmall,
                            color = MaterialTheme.colorScheme.onSurfaceVariant,
                        )
                    }
                }
                else -> {
                    if (options?.pluginsAvailable == false) {
                        item { Text(options.pluginsUnavailableReason?.let { userErrorText(it) } ?: stringResource(R.string.ui_plugins_load_failed), modifier = Modifier.padding(12.dp), style = MaterialTheme.typography.bodyMedium, color = MaterialTheme.colorScheme.error) }
                        item { TextButton(onClick = controller::refreshComposer, enabled = !state.settings.composerBusy, modifier = Modifier.testTag("plugins-retry")) { Text(stringResource(R.string.ui_retry_plugins)) } }
                        items(state.selectedPluginIds, key = { "unavailable-$it" }) { id ->
                            OptionRow(id.substringBefore('@'), stringResource(R.string.ui_plugins_selected_remove), true, "plugin-$id", multiple = true, enabled = editable) { controller.togglePlugin(id) }
                        }
                    } else if (options?.plugins.isNullOrEmpty()) item { Text(stringResource(R.string.ui_plugins_empty), modifier = Modifier.padding(12.dp), style = MaterialTheme.typography.bodyMedium, color = MaterialTheme.colorScheme.onSurfaceVariant) }
                    val matching = options?.plugins.orEmpty().filter { pluginQuery.isBlank() || it.label.contains(pluginQuery, true) || it.description.contains(pluginQuery, true) }
                    if (!options?.plugins.isNullOrEmpty() && matching.isEmpty()) item { Text(stringResource(R.string.ui_plugins_no_matches), modifier = Modifier.padding(12.dp), color = MaterialTheme.colorScheme.onSurfaceVariant) }
                    items(matching, key = { it.id }) { option -> OptionRow(option.label, option.description, option.id in state.selectedPluginIds, "plugin-${option.id}", multiple = true, enabled = editable) { controller.togglePlugin(option.id) } }
                    if (!options?.plugins.isNullOrEmpty()) item { TextButton(onClick = { sheet = null }, modifier = Modifier.fillMaxWidth().testTag("plugins-done")) { Text(stringResource(R.string.ui_done)) } }
                }
            }
        }
    }
    if (confirmClear && predictionDraft && editorEditable) AlertDialog(
        onDismissRequest = { confirmClear = false },
        title = { Text(stringResource(R.string.draft_clear_title)) },
        text = { Text(stringResource(R.string.draft_clear_body)) },
        confirmButton = {
            TextButton(onClick = {
                confirmClear = false
                predictionDraft = false
                draftValue = TextFieldValue()
                controller.draft("")
                keyboard?.hide()
                focusManager.clearFocus()
            }, modifier = Modifier.testTag("draft-clear-confirm")) { Text(stringResource(R.string.draft_clear)) }
        },
        dismissButton = {
            TextButton(onClick = { confirmClear = false }, modifier = Modifier.testTag("draft-clear-cancel")) {
                Text(stringResource(R.string.draft_keep_editing))
            }
        },
    )
    if (reviewable != null) deliveryChoice?.let { choice ->
        DeliveryConfirmation(choice, reviewable, dismiss = { deliveryChoice = null }) {
            deliveryChoice = null
            when (choice) {
                DeliveryChoice.Review -> controller.confirmDeliveryReviewed(state.selectedId, reviewable)
                DeliveryChoice.Retry -> if (controller.retryCommand(state.selectedId, reviewable)) onSend()
            }
        }
    }
}

@Composable private fun DeliveryConfirmation(
    choice: DeliveryChoice, pending: PendingCommand, dismiss: () -> Unit, confirm: () -> Unit,
) {
    val retry = choice == DeliveryChoice.Retry
    val send = pending.action == "send"
    if (retry && (!send || pending.uncertain)) return
    val title = when {
        retry -> R.string.ui_retry_send
        send -> R.string.ui_unlock_draft_title
        else -> R.string.ui_command_check_title
    }
    val note = when {
        retry -> R.string.ui_retry_send_note
        send -> R.string.ui_unlock_draft_note
        else -> R.string.ui_command_review_note
    }
    val action = when {
        retry -> R.string.ui_retry_send
        send -> R.string.ui_unlock_draft
        else -> R.string.ui_conversation_reviewed
    }
    AlertDialog(
        onDismissRequest = dismiss,
        title = { Text(stringResource(title)) },
        text = { Text(stringResource(note)) },
        confirmButton = {
            TextButton(onClick = confirm, modifier = Modifier.testTag(if (retry) "delivery-retry-confirm" else "delivery-reviewed-confirm")) {
                Text(stringResource(action))
            }
        },
        dismissButton = { TextButton(onClick = dismiss) { Text(stringResource(R.string.ui_cancel)) } },
    )
}

/** A 36dp visual circle inside a full 48dp accessible touch target. */
@Composable internal fun ComposerPrimaryAction(onClick: () -> Unit, enabled: Boolean, modifier: Modifier = Modifier, content: @Composable () -> Unit) {
    IconButton(onClick = onClick, enabled = enabled, modifier = modifier.size(48.dp)) {
        Surface(shape = CircleShape, color = if (enabled) MaterialTheme.colorScheme.primary else MaterialTheme.colorScheme.surfaceContainerHigh,
            contentColor = if (enabled) MaterialTheme.colorScheme.onPrimary else MaterialTheme.colorScheme.onSurfaceVariant, modifier = Modifier.size(36.dp)) {
            Box(contentAlignment = Alignment.Center) { content() }
        }
    }
}

/** Shows the current model and effort and opens their shared settings menu. */
@Composable private fun ComposerModelControl(
    state: ComposerSettingsUiState, controller: ComposerSettingsUiActions, editable: Boolean,
    onModel: (String) -> Unit = controller::model, onEffort: (String) -> Unit = controller::effort, allowSpeed: Boolean = true,
) {
    val uiResources = LocalResources.current
    var menu by rememberSaveable(state.selectedId, state.queueEdit?.contextId) { mutableStateOf<String?>(null) }
    val options = state.composer
    val queued = state.queueEdit?.item?.message
    val modelId = state.selectedModel
    val effortId = state.selectedEffort
    val models = options?.models.orEmpty().let { if (state.newDraft) it.filter(ComposerModel::supportsDraftEffort) else it }
    val model = models.find { it.id == modelId }
    val fast = model?.serviceTiers?.firstOrNull { it.id.lowercase() in setOf("fast", "priority") || it.label.lowercase() in setOf("fast", "priority") }
    val ultra = model?.serviceTiers?.firstOrNull { it.id.lowercase() == "ultrafast" || it.label.lowercase() == "ultrafast" }
    val observedTier = options?.speed?.selectedTier
    val currentTier = if (model != null && model.id != options?.selectedModel && options?.speed?.known == true)
        model.speedTierForModelChange(observedTier) else observedTier
    val observed = options?.speed?.known == true
    val currentFast = observed && currentTier != null && (currentTier == fast?.id || currentTier in setOf("fast", "priority"))
    val currentUltra = observed && currentTier != null && (currentTier == ultra?.id || currentTier == "ultrafast")
    val currentNormal = observed && (currentTier == null || currentTier == "default")
    val knownSpeed = currentNormal || currentFast || currentUltra || (observed && currentTier == "flex")
    val showSpeed = options?.speed != null && (fast != null || ultra != null || currentFast || currentUltra ||
        observed && observedTier in setOf("priority", "fast", "ultrafast"))
    val speedEditable = allowSpeed && editable && model != null && (fast != null || ultra != null) &&
        (knownSpeed || !observed) && options?.speedExpectation(model, effortId) != null
    val selectedSpeedLabel = stringResource(when {
        !observed && speedEditable -> R.string.composer_speed_unconfirmed
        !knownSpeed -> R.string.composer_speed_unknown
        currentFast -> R.string.composer_speed_fast
        currentUltra -> R.string.composer_speed_ultra
        currentTier == "flex" -> R.string.composer_speed_flex
        else -> R.string.composer_speed_normal
    })
    val speedLabel = if (observed && canonicalSpeedTier(observedTier ?: "default") != canonicalSpeedTier(currentTier ?: "default"))
        stringResource(R.string.composer_speed_next_turn, selectedSpeedLabel) else selectedSpeedLabel
    val modelLabel = model?.label ?: modelId.takeUnless { state.newDraft } ?: stringResource(when {
        queued != null -> R.string.ui_original_model
        state.composerBusy -> R.string.ui_loading_model
        else -> R.string.ui_choose_model
    })
    val effort = effortId?.takeIf { !state.newDraft || it in model?.efforts.orEmpty() }?.let { composerEffortLabel(it) }
    val effortCaption = if (state.newDraft && model != null && effort == null)
        stringResource(R.string.new_chat_choose_effort) else effort
    val label = listOfNotNull(modelLabel, effortCaption).joinToString(" · ")
    val scroll = rememberScrollState()
    LaunchedEffect(menu) { scroll.scrollTo(0) }
    BackHandler(menu != null) { menu = null }
    Box(Modifier.fillMaxWidth()) {
        Column(
            Modifier.fillMaxWidth().heightIn(min = 48.dp)
                .clickable(role = Role.Button) {
                    menu = if (state.newDraft && model == null && models.isNotEmpty()) "models" else "settings"
                    if (state.sessionConnect) controller.connectComposer()
                }
                .testTag("model-picker").semantics(mergeDescendants = true) {
                    contentDescription = uiResources.getString(R.string.ui_model_settings_label, label)
                }
                .padding(horizontal = 4.dp, vertical = 4.dp),
            verticalArrangement = Arrangement.Center,
            horizontalAlignment = Alignment.CenterHorizontally,
        ) {
            Text(modelLabel, style = MaterialTheme.typography.bodyMedium, fontWeight = FontWeight.Medium, textAlign = TextAlign.Center,
                maxLines = 1, overflow = TextOverflow.Ellipsis)
            if (effortCaption != null) Text(effortCaption, style = MaterialTheme.typography.bodySmall, textAlign = TextAlign.Center,
                color = MaterialTheme.colorScheme.onSurfaceVariant, maxLines = 1, overflow = TextOverflow.Ellipsis)
        }
        if (menu != null) ComposerSettingsPopup(onDismiss = { menu = null }, scroll = scroll) {
            if (queued != null) Text(stringResource(R.string.ui_queue_edit_note),
                style = MaterialTheme.typography.bodySmall, color = MaterialTheme.colorScheme.onSurfaceVariant, modifier = Modifier.widthIn(max = 280.dp).padding(16.dp).testTag("queue-edit-settings"))
            else if (!editable) Text(if (state.recording) stringResource(R.string.ui_settings_dictation_note) else stringResource(R.string.ui_settings_pending_note),
                style = MaterialTheme.typography.bodySmall, color = MaterialTheme.colorScheme.onSurfaceVariant, modifier = Modifier.padding(16.dp))
            if (queued != null) {
                Text(label, style = MaterialTheme.typography.bodyMedium, modifier = Modifier.padding(horizontal = 16.dp, vertical = 8.dp))
            } else if (menu == "speed" && allowSpeed) {
                DropdownMenuItem(text = { Text(stringResource(R.string.composer_speed)) }, leadingIcon = { ChatIcon(ChatGlyph.Back) }, onClick = { menu = "settings" }, modifier = Modifier.testTag("speed-menu-back"))
                DropdownMenuItem(text = { Text(stringResource(R.string.composer_speed_normal), style = MaterialTheme.typography.bodyLarge) }, contentPadding = PaddingValues(horizontal = 24.dp, vertical = 8.dp),
                    onClick = { controller.changeSpeed(null); menu = null }, enabled = speedEditable,
                    trailingIcon = if (currentNormal) ({ ChatIcon(ChatGlyph.Check, stringResource(R.string.ui_selected)) }) else null, modifier = Modifier.testTag("speed-normal"))
                listOfNotNull(fast?.let { it to R.string.composer_speed_fast }, ultra?.let { it to R.string.composer_speed_ultra }).forEach { (tier, labelResource) ->
                    DropdownMenuItem(text = { Column { Text(stringResource(labelResource), style = MaterialTheme.typography.bodyLarge); if (tier.description.isNotBlank()) Text(tier.description, style = MaterialTheme.typography.bodySmall, color = MaterialTheme.colorScheme.onSurfaceVariant) } }, contentPadding = PaddingValues(horizontal = 24.dp, vertical = 8.dp),
                        onClick = { controller.changeSpeed(tier.id); menu = null }, enabled = speedEditable,
                        trailingIcon = if ((tier == fast && currentFast) || (tier == ultra && currentUltra)) ({ ChatIcon(ChatGlyph.Check, stringResource(R.string.ui_selected)) }) else null, modifier = Modifier.testTag("speed-${tier.id}"))
                }
            } else if (menu == "models") {
                DropdownMenuItem(text = { Text(stringResource(R.string.composer_model)) }, leadingIcon = { ChatIcon(ChatGlyph.Back) }, onClick = { menu = "settings" }, modifier = Modifier.testTag("model-menu-back"))
                models.forEach { option ->
                    DropdownMenuItem(text = { Text(option.label) }, onClick = {
                        onModel(option.id)
                        menu = if (state.newDraft) "settings" else null
                    }, enabled = editable,
                        trailingIcon = if (option.id == state.selectedModel) ({ ChatIcon(ChatGlyph.Check, stringResource(R.string.ui_selected)) }) else null,
                        modifier = Modifier.testTag("model-${option.id}"))
                }
            } else {
                if (model?.efforts?.isNotEmpty() == true) {
                    Text(stringResource(R.string.composer_intelligence), style = MaterialTheme.typography.bodyLarge, color = MaterialTheme.colorScheme.onSurfaceVariant, modifier = Modifier.padding(horizontal = 24.dp, vertical = 10.dp))
                    model.efforts.filter { !state.newDraft || it.isNotBlank() }.forEach { effort ->
                        DropdownMenuItem(text = { Text(composerEffortLabel(effort), style = MaterialTheme.typography.bodyLarge) }, contentPadding = PaddingValues(horizontal = 24.dp, vertical = 8.dp), onClick = { onEffort(effort); menu = null }, enabled = editable,
                            trailingIcon = if (effort == state.selectedEffort) ({ ChatIcon(ChatGlyph.Check, stringResource(R.string.ui_selected)) }) else null,
                            modifier = Modifier.testTag("effort-$effort"))
                    }
                    HorizontalDivider(Modifier.padding(horizontal = 24.dp, vertical = 8.dp))
                } else if (model != null) Text(stringResource(R.string.ui_effort_unavailable), style = MaterialTheme.typography.bodySmall,
                    color = MaterialTheme.colorScheme.onSurfaceVariant, modifier = Modifier.padding(16.dp).testTag("effort-unavailable"))
                DropdownMenuItem(text = { Column { Text(stringResource(R.string.composer_model), style = MaterialTheme.typography.bodyLarge); Text(modelLabel, style = MaterialTheme.typography.bodyMedium, color = MaterialTheme.colorScheme.onSurfaceVariant) } }, contentPadding = PaddingValues(horizontal = 24.dp, vertical = 8.dp), onClick = { menu = "models" }, enabled = models.isNotEmpty(),
                    trailingIcon = { ChatIcon(ChatGlyph.ChevronRight) }, modifier = Modifier.testTag("model-menu"))
                if (allowSpeed && showSpeed) {
                    DropdownMenuItem(text = { Column { Text(stringResource(R.string.composer_speed), style = MaterialTheme.typography.bodyLarge); Text(speedLabel, style = MaterialTheme.typography.bodyMedium, color = MaterialTheme.colorScheme.onSurfaceVariant) } }, contentPadding = PaddingValues(horizontal = 24.dp, vertical = 8.dp),
                        onClick = { menu = "speed" }, enabled = speedEditable, trailingIcon = { ChatIcon(ChatGlyph.ChevronRight) }, modifier = Modifier.testTag("speed-menu"))
                    if (!knownSpeed) DropdownMenuItem(text = { Text(stringResource(R.string.composer_settings_refresh)) }, onClick = controller::connectComposer, enabled = !state.composerBusy && !state.settingsBusy, modifier = Modifier.testTag("speed-refresh"))
                }
                if (models.isEmpty()) {
                    Text(if (state.composerBusy) stringResource(R.string.ui_models_loading) else if (state.composerErrorIsLoad) state.composerError?.let { userErrorText(it) } ?: stringResource(R.string.ui_models_failed) else stringResource(R.string.ui_models_empty),
                        style = MaterialTheme.typography.bodySmall, modifier = Modifier.padding(16.dp))
                    DropdownMenuItem(text = { Text(stringResource(R.string.ui_retry)) }, onClick = controller::refreshComposer, enabled = !state.composerBusy, modifier = Modifier.testTag("model-retry"))
                }
            }
        }
    }
}

/** Observe actual window visibility without taking over Compose's inset listener. */
@Composable internal fun rememberImeVisibility(): Boolean {
    val view = LocalView.current
    var visible by remember(view) { mutableStateOf(false) }
    DisposableEffect(view) {
        fun update() { visible = ViewCompat.getRootWindowInsets(view)?.isVisible(WindowInsetsCompat.Type.ime()) == true }
        val tree = view.viewTreeObserver
        val listener = ViewTreeObserver.OnGlobalLayoutListener { update() }
        tree.addOnGlobalLayoutListener(listener)
        update()
        onDispose { if (tree.isAlive) tree.removeOnGlobalLayoutListener(listener) }
    }
    return visible
}

internal fun effortLabel(value: String) = if (value == "xhigh") "Extra high" else value.replaceFirstChar(Char::uppercase)

@Composable internal fun composerEffortLabel(value: String): String = when (value) {
    "low" -> stringResource(R.string.composer_effort_low)
    "medium" -> stringResource(R.string.composer_effort_medium)
    "high" -> stringResource(R.string.composer_effort_high)
    "xhigh" -> stringResource(R.string.composer_effort_xhigh)
    else -> effortLabel(value)
}

@Composable internal fun OptionRow(title: String, description: String?, selected: Boolean, tag: String, multiple: Boolean = false, enabled: Boolean = true, choose: () -> Unit) {
    Row(Modifier.fillMaxWidth().clickable(enabled = enabled, onClick = choose).padding(horizontal = 12.dp, vertical = 14.dp).testTag(tag), verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(12.dp)) {
        Column(Modifier.weight(1f), verticalArrangement = Arrangement.spacedBy(4.dp)) {
            Text(title, style = MaterialTheme.typography.bodyLarge, color = if (enabled) MaterialTheme.colorScheme.onSurface else MaterialTheme.colorScheme.onSurfaceVariant, fontWeight = if (selected) FontWeight.Medium else FontWeight.Normal)
            description?.takeIf { it.isNotBlank() }?.let { Text(it, style = MaterialTheme.typography.bodySmall, color = MaterialTheme.colorScheme.onSurfaceVariant) }
        }
        if (multiple) Checkbox(checked = selected, onCheckedChange = null, enabled = enabled) else if (selected) ChatIcon(ChatGlyph.Check, stringResource(R.string.ui_selected), modifier = Modifier.size(20.dp))
    }
}

private fun attachmentSize(bytes: Long): String = when {
    bytes >= 1024 * 1024 -> "${(bytes * 10 / (1024 * 1024)) / 10.0} MB"
    bytes >= 1024 -> "${(bytes + 1023) / 1024} KB"
    else -> "$bytes bytes"
}
