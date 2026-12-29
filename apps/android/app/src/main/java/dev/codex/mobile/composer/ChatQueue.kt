package dev.codex.mobile

import androidx.compose.ui.res.stringResource

import androidx.compose.foundation.combinedClickable
import androidx.compose.foundation.clickable
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.foundation.BorderStroke
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.itemsIndexed
import androidx.compose.foundation.lazy.rememberLazyListState
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.luminance
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.semantics.stateDescription
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.Dp
import androidx.compose.ui.unit.dp

/** Current Codex queue, with explicit recovery for saved messages from older APKs. */
@Composable internal fun ChatQueue(state: QueueUiState, controller: QueueUiActions, maxListHeight: Dp = 220.dp, attached: Boolean = false) {
    val page = state.queue?.takeIf { it.threadId == state.selectedId }
    val items = page?.items.orEmpty()
    val outgoing = state.outgoing
    val legacyItems = page?.legacyItems.orEmpty()
    val completeOrder = page?.hasCompleteOrder == true
    val queueOnly = state.composer?.queueOnly == true
    val queueColor = if (MaterialTheme.colorScheme.background.luminance() < 0.5f) Color(0xFF212121) else MaterialTheme.colorScheme.surfaceContainerLow
    var previewId by rememberSaveable(state.selectedId) { mutableStateOf<String?>(null) }
    var previewOperationId by rememberSaveable(state.selectedId) { mutableStateOf<String?>(null) }
    var menuId by rememberSaveable(state.selectedId) { mutableStateOf<String?>(null) }
    var removeAfterReview by rememberSaveable(state.selectedId) { mutableStateOf<String?>(null) }
    var removeSavedAfterReview by rememberSaveable(state.selectedId) { mutableStateOf<String?>(null) }
    var reviewMutation by rememberSaveable(state.selectedId) { mutableStateOf(false) }
    val hasGoal = attached && state.hasGoalTray()
    if (!hasGoal && items.isEmpty() && outgoing.isEmpty() && legacyItems.isEmpty() && state.queueError == null && state.queueMutationError == null && !state.pendingQueueMutation && removeAfterReview == null && removeSavedAfterReview == null && !reviewMutation) return
    val canChange = state.queueCurrent && !state.queueMutating && !state.pendingQueueMutation && !state.queueMutationUncertain && state.queueEdit == null
    val working = state.working
    val listState = rememberLazyListState()
    LaunchedEffect(outgoing.lastOrNull()?.operationId) {
        if (outgoing.isNotEmpty()) listState.scrollToItem(items.size + outgoing.lastIndex)
    }
    Column(Modifier.fillMaxWidth().padding(horizontal = if (attached) 0.dp else 16.dp, vertical = if (attached) 0.dp else 4.dp).testTag("mobile-queue"), verticalArrangement = Arrangement.spacedBy(4.dp)) {
        if (legacyItems.isNotEmpty()) Row(Modifier.fillMaxWidth().heightIn(min = 48.dp).testTag("queue-recovery-summary"), verticalAlignment = Alignment.CenterVertically) {
            Text(stringResource(R.string.ui_legacy_message_count, legacyItems.size), style = MaterialTheme.typography.labelMedium, color = MaterialTheme.colorScheme.onSurfaceVariant)
        }
        if (page?.truncated == true && !completeOrder) Text(stringResource(R.string.ui_queue_limited), style = MaterialTheme.typography.bodySmall, color = MaterialTheme.colorScheme.onSurfaceVariant)
        state.queueError?.takeUnless { LocalConversationRecovery.current }?.let { message ->
            Surface(shape = RoundedCornerShape(12.dp), color = MaterialTheme.colorScheme.errorContainer) {
                Row(Modifier.fillMaxWidth().padding(start = 12.dp, end = 4.dp), verticalAlignment = Alignment.CenterVertically) {
                    Text(userErrorText(message), modifier = Modifier.weight(1f), style = MaterialTheme.typography.bodySmall, color = MaterialTheme.colorScheme.onErrorContainer)
                    TextButton(onClick = controller::refreshQueue, modifier = Modifier.heightIn(min = 48.dp).testTag("queue-retry")) { Text(stringResource(R.string.ui_retry)) }
                }
            }
        }
        state.queueMutationError?.let { Text(userErrorText(it), style = MaterialTheme.typography.bodySmall, color = MaterialTheme.colorScheme.error, modifier = Modifier.testTag("queue-mutation-error")) }
        when {
            state.queueMutationUncertain -> TextButton(onClick = { reviewMutation = true }, modifier = Modifier.heightIn(min = 48.dp).testTag("queue-mutation-reviewed")) { Text(stringResource(R.string.ui_review_queue_change)) }
            state.pendingQueueMutation -> TextButton(onClick = controller::retryQueueMutation, enabled = !state.queueMutating, modifier = Modifier.heightIn(min = 48.dp).testTag("queue-mutation-retry")) { Text(stringResource(R.string.ui_retry_queue_change)) }
            state.queueMutationError != null -> TextButton(onClick = controller::refreshQueue, modifier = Modifier.heightIn(min = 48.dp).testTag("queue-refresh")) { Text(stringResource(R.string.ui_refresh_queue)) }
        }
        if (hasGoal || items.isNotEmpty() || outgoing.isNotEmpty() || legacyItems.isNotEmpty()) {
            if (!state.queueCurrent && (items.isNotEmpty() || legacyItems.isNotEmpty())) Text(stringResource(R.string.ui_saved_queue), style = MaterialTheme.typography.labelSmall, color = MaterialTheme.colorScheme.onSurfaceVariant)
            Surface(shape = RoundedCornerShape(topStart = 20.dp, topEnd = 20.dp, bottomEnd = if (attached) 0.dp else 20.dp, bottomStart = if (attached) 0.dp else 20.dp), color = queueColor, contentColor = MaterialTheme.colorScheme.onSurface, border = BorderStroke(1.dp, MaterialTheme.colorScheme.outlineVariant)) {
            Column {
            LazyColumn(Modifier.fillMaxWidth().heightIn(max = maxListHeight).testTag("queue-list"), state = listState, verticalArrangement = Arrangement.spacedBy(0.dp), contentPadding = PaddingValues(0.dp)) {
                itemsIndexed(items, key = { _, item -> item.id }) { index, item ->
                    val status = when (item.state) { "queued" -> stringResource(R.string.ui_queued); "dispatching" -> stringResource(R.string.ui_sending); "uncertain" -> stringResource(R.string.ui_delivery_review); "failed" -> stringResource(R.string.ui_failed); else -> stringResource(R.string.ui_status_unavailable) }
                    val edit = item.canMutate && item.state == "queued" && item.editable
                    val immediateState = item.state == "queued" || item.state == "failed"
                    val sendNow = item.canMutate && item.canSendNow && immediateState
                    val move = item.state == "queued" && completeOrder
                    val moveFront = move && index > 0 && items.canMoveQueueItem(index, 0)
                    val moveUp = move && items.canMoveQueueItem(index, index - 1)
                    val moveDown = move && items.canMoveQueueItem(index, index + 1)
                    val remove = item.canMutate && item.state in setOf("queued", "failed", "uncertain")
                    val unavailable = when {
                        !item.canMutate -> stringResource(R.string.ui_queue_manage_in_desktop)
                        queueOnly && immediateState && !item.canSendNow -> stringResource(R.string.ui_queue_immediate_unavailable)
                        !item.canSendNow -> item.sendNowUnavailableReason?.let { userErrorText(it) }
                        else -> null
                    }
                    val description = listOf(protocolStateDescription(item.state), observedDescription(state.queueCurrent),
                        stringResource(R.string.semantic_shared_queue)).joinToString("; ")
                    Surface(color = queueColor, contentColor = MaterialTheme.colorScheme.onSurface, modifier = Modifier.fillMaxWidth().testTag("queue-item-${item.id}").semantics { stateDescription = description }) {
                        Row(Modifier.combinedClickable(onClick = { previewOperationId = null; previewId = item.id }, onLongClick = { menuId = item.id }).padding(start = 12.dp, end = 2.dp, top = 2.dp, bottom = 2.dp), verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(4.dp)) {
                            if (item.state == "dispatching") CircularProgressIndicator(Modifier.size(18.dp), strokeWidth = 1.5.dp, color = MaterialTheme.colorScheme.onSurfaceVariant)
                            else ChatIcon(ChatGlyph.Queue, null, Modifier.size(20.dp), tint = MaterialTheme.colorScheme.onSurfaceVariant)
                            Column(Modifier.weight(1f), verticalArrangement = Arrangement.spacedBy(2.dp)) {
                                Text(inlineMarkdown(item.message.text.ifBlank { stringResource(R.string.ui_message_attachments) }, queueColor, MaterialTheme.colorScheme.onSurface), style = MaterialTheme.typography.bodyMedium, maxLines = 1, overflow = TextOverflow.Ellipsis)
                                Text(
                                    if (state.queueCurrent) status else stringResource(R.string.ui_last_observed, status),
                                    modifier = Modifier.testTag("queue-status-${item.id}"),
                                    style = MaterialTheme.typography.labelSmall,
                                    color = if (item.state in setOf("failed", "uncertain")) MaterialTheme.colorScheme.error else MaterialTheme.colorScheme.onSurfaceVariant,
                                )
                            }
                            Box {
                                IconButton(onClick = { menuId = item.id }, modifier = Modifier.size(48.dp).testTag("queue-more-${item.id}")) { ChatIcon(ChatGlyph.More, stringResource(R.string.ui_queue_actions), modifier = Modifier.size(16.dp)) }
                                DropdownMenu(expanded = menuId == item.id, onDismissRequest = { menuId = null }, modifier = Modifier.testTag("queue-actions-${item.id}"), containerColor = MaterialTheme.colorScheme.surfaceContainerHigh) {
                                    DropdownMenuItem(text = { Text(stringResource(R.string.ui_view_message)) }, onClick = { menuId = null; previewOperationId = null; previewId = item.id }, modifier = Modifier.testTag("queue-view-${item.id}"))
                                    if (edit) DropdownMenuItem(text = { Text(stringResource(R.string.ui_edit_message)) }, onClick = { menuId = null; controller.beginQueueEdit(item.id) }, enabled = canChange && state.recordedDictation == null, modifier = Modifier.testTag("queue-edit-${item.id}"))
                                    if (sendNow) DropdownMenuItem(text = { Text(if (item.state == "failed") stringResource(R.string.ui_retry) else if (working) stringResource(R.string.ui_steer) else stringResource(R.string.ui_send_now)) }, onClick = { menuId = null; controller.sendQueuedNow(item.id) }, enabled = canChange, modifier = Modifier.testTag("queue-send-now-${item.id}"))
                                    if (moveFront) DropdownMenuItem(
                                        text = { Text(stringResource(R.string.ui_move_queue_front)) },
                                        onClick = { menuId = null; controller.moveQueued(item.id, 0) },
                                        enabled = canChange,
                                        modifier = Modifier.testTag("queue-move-front-${item.id}"),
                                    )
                                    if (moveUp) DropdownMenuItem(text = { Text(stringResource(R.string.ui_move_up)) }, onClick = { menuId = null; controller.moveQueued(item.id, index - 1) }, enabled = canChange, modifier = Modifier.testTag("queue-up-${item.id}"))
                                    if (moveDown) DropdownMenuItem(text = { Text(stringResource(R.string.ui_move_down)) }, onClick = { menuId = null; controller.moveQueued(item.id, index + 1) }, enabled = canChange, modifier = Modifier.testTag("queue-down-${item.id}"))
                                    if (remove) DropdownMenuItem(text = { Text(if (item.state == "uncertain") stringResource(R.string.ui_review_cancel) else stringResource(R.string.ui_cancel_message), color = MaterialTheme.colorScheme.error) }, onClick = { menuId = null; if (item.state == "uncertain") removeAfterReview = item.id else controller.removeQueued(item.id) }, enabled = canChange, modifier = Modifier.testTag("queue-remove-${item.id}"))
                                    unavailable?.let {
                                        Text(it, style = MaterialTheme.typography.bodySmall, modifier = Modifier.widthIn(max = 280.dp).padding(16.dp).testTag("queue-unavailable-${item.id}"))
                                    }
                                    item.error?.let { Text(userErrorText(it), style = MaterialTheme.typography.bodySmall, color = MaterialTheme.colorScheme.error, modifier = Modifier.widthIn(max = 280.dp).padding(16.dp)) }
                                }
                            }
                        }
                    }
                    if (index < items.lastIndex || outgoing.isNotEmpty()) HorizontalDivider(color = MaterialTheme.colorScheme.outlineVariant)
                }
                itemsIndexed(outgoing, key = { _, message -> "outgoing:${message.operationId}" }) { index, message ->
                    OutgoingQueueRow(message, queueColor) { previewId = null; previewOperationId = message.operationId }
                    if (index < outgoing.lastIndex) HorizontalDivider(color = MaterialTheme.colorScheme.outlineVariant)
                }
                if (legacyItems.isNotEmpty()) item(key = "saved-messages-heading") {
                    Text(stringResource(R.string.ui_saved_messages_note), style = MaterialTheme.typography.bodySmall, color = MaterialTheme.colorScheme.onSurfaceVariant)
                }
                itemsIndexed(legacyItems, key = { _, item -> "saved:${item.id}" }) { _, item ->
                    val recoverable = item.isRecoverableSavedRow()
                    Surface(shape = RoundedCornerShape(14.dp), color = MaterialTheme.colorScheme.surfaceContainer, modifier = Modifier.fillMaxWidth().testTag("queue-saved-${item.id}")) {
                        Row(Modifier.padding(start = 12.dp, end = 4.dp, top = 4.dp, bottom = 4.dp), verticalAlignment = Alignment.CenterVertically) {
                            Column(Modifier.weight(1f)) {
                                Text(item.message.text.ifBlank { stringResource(R.string.ui_message_attachments) }, style = MaterialTheme.typography.bodyMedium, maxLines = 2, overflow = TextOverflow.Ellipsis)
                                item.error?.let { Text(userErrorText(it), style = MaterialTheme.typography.bodySmall, color = MaterialTheme.colorScheme.error, maxLines = 2, overflow = TextOverflow.Ellipsis) }
                            }
                            if (item.canMutate && item.state != "dispatching") Box {
                                IconButton(onClick = { menuId = "saved:${item.id}" }, modifier = Modifier.size(48.dp).testTag("queue-more-saved-${item.id}")) { ChatIcon(ChatGlyph.More, stringResource(R.string.ui_saved_actions)) }
                                DropdownMenu(expanded = menuId == "saved:${item.id}", onDismissRequest = { menuId = null }, modifier = Modifier.testTag("queue-actions-saved-${item.id}"), containerColor = MaterialTheme.colorScheme.surfaceContainerHigh) {
                                    if (recoverable && (!queueOnly || item.canRestoreToSharedQueue)) {
                                        DropdownMenuItem(text = { Text(stringResource(R.string.ui_move_queue)) }, onClick = { menuId = null; controller.migrateQueued(item.id) }, enabled = canChange, modifier = Modifier.testTag("queue-migrate-${item.id}"))
                                    }
                                    if (recoverable && !queueOnly && item.canSendNow) DropdownMenuItem(text = { Text(stringResource(R.string.ui_send_now)) }, onClick = { menuId = null; controller.sendSavedQueuedNow(item.id) }, enabled = canChange, modifier = Modifier.testTag("queue-send-saved-${item.id}"))
                                    DropdownMenuItem(text = { Text(stringResource(R.string.ui_cancel_message), color = MaterialTheme.colorScheme.error) }, onClick = { menuId = null; if (item.state == "uncertain") removeSavedAfterReview = item.id else controller.removeSavedQueued(item.id) }, enabled = canChange, modifier = Modifier.testTag("queue-remove-saved-${item.id}"))
                                }
                            }
                        }
                    }
                }
            }
            if (hasGoal) {
                if (items.isNotEmpty() || outgoing.isNotEmpty() || legacyItems.isNotEmpty()) HorizontalDivider(color = MaterialTheme.colorScheme.outlineVariant)
                ChatGoal(state.goal, controller.goalActions)
            }
            }
            }
        }
    }
    val item = items.find { it.id == previewId || it.message.operationId == previewOperationId }
    val localPreview = outgoing.find { it.operationId == previewOperationId }
    if (item != null || localPreview != null) {
        fun dismissPreview() { previewId = null; previewOperationId = null }
        val text = item?.message?.text ?: localPreview?.text.orEmpty()
        val files = if (item != null) item.previewAttachments.map { it.name } + item.attachments.map { it.name } else localPreview?.files.orEmpty()
        val tag = if (item != null) "queue-detail-${item.id}" else "queue-outgoing-detail-${localPreview?.operationId}"
        AlertDialog(onDismissRequest = ::dismissPreview, title = { Text(stringResource(R.string.ui_queued_message)) },
            text = { Column(Modifier.heightIn(max = 320.dp).verticalScroll(rememberScrollState()).testTag(tag), verticalArrangement = Arrangement.spacedBy(12.dp)) {
                ChatMarkdown(text.ifBlank { stringResource(R.string.ui_message_attachments) })
                files.distinct().forEach { name -> Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) { ChatIcon(ChatGlyph.File, null, Modifier.size(20.dp)); Text(name.ifBlank { stringResource(R.string.ui_file) }, style = MaterialTheme.typography.bodyMedium) } }
                val model = state.composer?.models?.find { it.id == item?.message?.model }?.label ?: item?.message?.model
                val detail = listOfNotNull(model, item?.message?.effort?.let(::effortLabel)).joinToString(" · ")
                if (detail.isNotBlank()) Text(detail, style = MaterialTheme.typography.labelSmall, color = MaterialTheme.colorScheme.onSurfaceVariant)
            } }, confirmButton = { TextButton(onClick = ::dismissPreview, modifier = Modifier.testTag("queue-preview-close")) { Text(stringResource(R.string.ui_close)) } })
    }
    if (removeAfterReview != null) AlertDialog(onDismissRequest = { removeAfterReview = null }, title = { Text(stringResource(R.string.ui_delivery_remove_title)) }, text = { Text(stringResource(R.string.ui_queue_remove_note)) },
        confirmButton = { TextButton(onClick = { removeAfterReview?.let(controller::removeQueuedAfterReview); removeAfterReview = null }, enabled = canChange && items.any { it.canMutate && it.id == removeAfterReview && it.state == "uncertain" }, modifier = Modifier.heightIn(min = 48.dp).testTag("queue-remove-reviewed-confirm")) { Text(stringResource(R.string.ui_remove_reviewed)) } }, dismissButton = { TextButton(onClick = { removeAfterReview = null }) { Text(stringResource(R.string.ui_cancel)) } })
    if (removeSavedAfterReview != null) AlertDialog(onDismissRequest = { removeSavedAfterReview = null }, title = { Text(stringResource(R.string.ui_delivery_remove_title)) }, text = { Text(stringResource(R.string.ui_saved_remove_note)) },
        confirmButton = { TextButton(onClick = { removeSavedAfterReview?.let { controller.removeSavedQueued(it, reviewed = true) }; removeSavedAfterReview = null }, enabled = canChange && legacyItems.any { it.canMutate && it.id == removeSavedAfterReview && it.state == "uncertain" }, modifier = Modifier.heightIn(min = 48.dp).testTag("queue-remove-saved-reviewed-confirm")) { Text(stringResource(R.string.ui_remove_reviewed)) } }, dismissButton = { TextButton(onClick = { removeSavedAfterReview = null }) { Text(stringResource(R.string.ui_cancel)) } })
    if (reviewMutation) AlertDialog(onDismissRequest = { reviewMutation = false }, title = { Text(stringResource(R.string.ui_queue_check_title)) }, text = { Text(stringResource(R.string.ui_queue_review_note)) },
        confirmButton = { TextButton(onClick = { controller.confirmQueueMutationReviewed(); reviewMutation = false }, modifier = Modifier.heightIn(min = 48.dp).testTag("queue-mutation-reviewed-confirm")) { Text(stringResource(R.string.ui_queue_reviewed)) } }, dismissButton = { TextButton(onClick = { reviewMutation = false }) { Text(stringResource(R.string.ui_cancel)) } })
}

@Composable
private fun OutgoingQueueRow(message: OutgoingMessage, queueColor: Color, onClick: () -> Unit) {
    val status = stringResource(when (message.status) {
        OutgoingStatus.Sending -> R.string.message_queue_sending
        OutgoingStatus.Unconfirmed -> R.string.message_delivery_unconfirmed
        OutgoingStatus.Accepted -> R.string.message_sent_syncing
        OutgoingStatus.Queued -> R.string.message_queued_syncing
    })
    Surface(color = queueColor, contentColor = MaterialTheme.colorScheme.onSurface,
        modifier = Modifier.fillMaxWidth().testTag("queue-outgoing-${message.operationId}").semantics { stateDescription = status }) {
        Row(Modifier.clickable(onClick = onClick).heightIn(min = 48.dp).padding(horizontal = 12.dp, vertical = 4.dp),
            verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(4.dp)) {
            if (message.status == OutgoingStatus.Sending || message.status == OutgoingStatus.Queued)
                CircularProgressIndicator(Modifier.size(18.dp), strokeWidth = 1.5.dp, color = MaterialTheme.colorScheme.onSurfaceVariant)
            else ChatIcon(ChatGlyph.Queue, null, Modifier.size(20.dp), tint = MaterialTheme.colorScheme.onSurfaceVariant)
            Column(Modifier.weight(1f), verticalArrangement = Arrangement.spacedBy(2.dp)) {
                Text(inlineMarkdown(message.text.ifBlank { stringResource(R.string.ui_message_attachments) }, queueColor, MaterialTheme.colorScheme.onSurface),
                    style = MaterialTheme.typography.bodyMedium, maxLines = 1, overflow = TextOverflow.Ellipsis)
                Text(status, modifier = Modifier.testTag("queue-outgoing-status-${message.operationId}"), style = MaterialTheme.typography.labelSmall,
                    color = if (message.status == OutgoingStatus.Unconfirmed) MaterialTheme.colorScheme.error else MaterialTheme.colorScheme.onSurfaceVariant)
            }
        }
    }
}
