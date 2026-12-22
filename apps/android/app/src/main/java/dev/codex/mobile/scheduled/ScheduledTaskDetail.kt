package dev.codex.mobile

import androidx.activity.compose.BackHandler
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.foundation.text.selection.SelectionContainer
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalConfiguration
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import java.time.Instant
import java.time.ZoneId
import java.time.format.DateTimeFormatter
import java.time.format.FormatStyle
import java.util.UUID
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.launch

@Composable internal fun scheduledTaskStatusLabel(status: String) = stringResource(when (status) {
    "ACTIVE" -> R.string.task_active
    "PAUSED" -> R.string.task_paused
    "RUNNING", "IN_PROGRESS" -> R.string.task_running
    "PENDING" -> R.string.task_pending
    "ACCEPTED" -> R.string.task_accepted
    "FAILED" -> R.string.task_failed
    "COMPLETED" -> R.string.task_completed
    "IN_REVIEW" -> R.string.task_in_review
    "ARCHIVED" -> R.string.task_archived
    "DISMISSED" -> R.string.task_dismissed
    "MANUAL" -> R.string.task_manual
    else -> R.string.task_unknown
})

internal fun scheduledTaskError(error: Exception, mutation: Boolean = false): Int {
    val fallback = if (mutation) R.string.task_uncertain else R.string.task_unavailable
    val failure = error as? ApiFailure ?: return fallback
    return when (failure.status) {
        409 -> R.string.task_stale
        404 -> R.string.task_missing
        501 -> R.string.task_unsupported
        // Saving a receipt can fail after Desktop has already acted. Only explicit
        // pre-dispatch refusals let the user submit another operation immediately.
        503 -> when (failure.code) {
            "source_busy", "pairing_unavailable", "automations_unavailable" -> R.string.task_unavailable
            else -> fallback
        }
        400, 403, 422 -> R.string.task_refused
        else -> fallback
    }
}

private data class TaskConfirmation(val request: ScheduledTaskRequest, val project: String? = null)

@Composable internal fun ScheduledTaskDetail(origin: String, taskId: String?, controller: MobileController,
    back: () -> Unit, openChat: (String, Chat) -> Unit, modifier: Modifier = Modifier) {
    key(origin, taskId) {
        val scope = rememberCoroutineScope()
        val state by controller.state.collectAsState()
        val pc = state.serverLabel(origin)
        var page by remember { mutableStateOf<ScheduledTaskDetailPage?>(null) }
        var loading by remember { mutableStateOf(taskId != null) }
        var editing by remember { mutableStateOf(taskId == null) }
        var confirmation by remember { mutableStateOf<TaskConfirmation?>(null) }
        var sending by remember { mutableStateOf(false) }
        var error by remember { mutableStateOf<Int?>(null) }
        var cursor by remember { mutableStateOf<String?>(null) }
        var generation by remember { mutableIntStateOf(0) }

        fun read(next: String? = null) {
            cursor = next
            loading = true
            if (error != R.string.task_uncertain) error = null
            generation++
        }
        LaunchedEffect(generation) {
            if (taskId == null) return@LaunchedEffect
            try {
                val latest = controller.scheduledTask(origin, taskId, cursor)
                require(latest.task.id == taskId)
                val previous = page
                if (previous != null && cursor != null) {
                    if (latest.task.revision != previous.task.revision || latest.nextCursor == cursor) {
                        error = R.string.task_stale
                    } else {
                        page = previous.copy(runs = (previous.runs + latest.runs).distinctBy { it.chat.id to it.createdAt },
                            nextCursor = latest.nextCursor)
                    }
                } else {
                    page = latest.copy(runs = latest.runs.distinctBy { it.chat.id to it.createdAt })
                    error = null
                }
            } catch (cancelled: CancellationException) {
                throw cancelled
            } catch (failure: Exception) {
                // A failed refresh cannot establish the outcome of an earlier write.
                if (error != R.string.task_uncertain) error = scheduledTaskError(failure)
            } finally { loading = false }
        }

        val busy = loading || sending || state.serverSwitchBusy
        val blocked = error == R.string.task_stale || error == R.string.task_uncertain ||
            error == R.string.task_unsupported || error == R.string.task_missing
        fun goBack() {
            if (sending) return
            if (editing && taskId != null) {
                editing = false
                if (!blocked) error = null
            } else back()
        }
        BackHandler(onBack = ::goBack)
        Column(modifier.fillMaxSize().testTag("task-detail")) {
            val current = page
            val canEdit = current?.task?.canEdit == true
            Row(Modifier.fillMaxWidth().padding(horizontal = 14.dp, vertical = 10.dp), verticalAlignment = Alignment.CenterVertically) {
                Surface(shape = CircleShape, color = MaterialTheme.colorScheme.surfaceContainer) {
                    IconButton(onClick = ::goBack, enabled = !sending, modifier = Modifier.testTag("task-back")) {
                        ChatIcon(ChatGlyph.Back, stringResource(R.string.task_back), Modifier.size(26.dp))
                    }
                }
                Text(stringResource(when {
                    taskId == null -> R.string.task_new
                    editing -> R.string.task_edit_title
                    else -> R.string.task_title
                }), modifier = Modifier.weight(1f).padding(horizontal = 10.dp), style = MaterialTheme.typography.titleMedium,
                    maxLines = 1, overflow = TextOverflow.Ellipsis)
                if (!editing && canEdit) {
                    FilledTonalIconButton(onClick = { error = null; editing = true }, enabled = !busy && !blocked,
                        modifier = Modifier.testTag("task-edit")) {
                        ChatIcon(ChatGlyph.Edit, stringResource(R.string.task_edit_title))
                    }
                }
            }
            if (busy) LinearProgressIndicator(Modifier.fillMaxWidth())
            error?.let { problem ->
                Column(Modifier.fillMaxWidth().padding(horizontal = 18.dp, vertical = 6.dp)) {
                    Text(stringResource(problem), color = MaterialTheme.colorScheme.error,
                        style = MaterialTheme.typography.bodyMedium, modifier = Modifier.testTag("task-error"))
                    if (!editing) {
                        TextButton(onClick = { read(if (blocked) null else cursor) }, enabled = !busy,
                            modifier = Modifier.testTag("task-retry")) { Text(stringResource(R.string.task_refresh)) }
                    }
                }
            }
            if (editing) {
                ScheduledTaskEditor(origin, pc, controller, current, busy || blocked) { request, project ->
                    confirmation = TaskConfirmation(request, project)
                }
            } else if (current != null) {
                TaskContents(current, pc, enabled = !busy && !blocked, more = { read(current.nextCursor) },
                    openChat = { openChat(origin, it) }, action = { action ->
                        val task = current.task
                        confirmation = TaskConfirmation(ScheduledTaskRequest(UUID.randomUUID().toString(), action, task.id, task.revision))
                    })
            }
        }

        confirmation?.let { pending ->
            val request = pending.request
            ConfirmTaskAction(pc, page?.task, pending, dismiss = { confirmation = null }) {
                // A composition or lifecycle restart must never dispatch a mutation.
                if (confirmation === pending && !busy && !sending && !blocked) {
                    confirmation = null
                    sending = true
                    error = null
                    scope.launch {
                        try {
                            val result = controller.changeScheduledTask(origin, request)
                            val thread = result.thread
                            when {
                                result.status != "accepted" || result.operationId != request.operationId -> error = R.string.task_uncertain
                                request.action == "create" -> back()
                                request.action == "run" && thread != null -> {
                                    // If switching PCs fails, the task remains open with the new run.
                                    read()
                                    openChat(origin, thread)
                                }
                                request.action == "run" -> error = R.string.task_uncertain
                                else -> { editing = false; read() }
                            }
                        } catch (cancelled: CancellationException) {
                            throw cancelled
                        } catch (failure: Exception) {
                            error = scheduledTaskError(failure, mutation = true)
                        } finally { sending = false }
                    }
                }
            }
        }
    }
}

@Composable private fun ConfirmTaskAction(pc: String, task: ScheduledTask?, pending: TaskConfirmation,
    dismiss: () -> Unit, confirm: () -> Unit) {
    val request = pending.request
    val (label, message) = when (request.action) {
        "create" -> R.string.task_create to R.string.task_confirm_create
        "update" -> R.string.task_save to R.string.task_confirm_edit
        "pause" -> R.string.task_pause to R.string.task_confirm_pause
        "resume" -> R.string.task_resume to R.string.task_confirm_resume
        "run" -> R.string.task_run to R.string.task_confirm_run
        else -> return
    }
    AlertDialog(onDismissRequest = dismiss, title = { Text(stringResource(label)) },
        text = {
            Column(Modifier.verticalScroll(rememberScrollState()), verticalArrangement = Arrangement.spacedBy(10.dp)) {
                Text(request.name ?: task?.name.orEmpty(), style = MaterialTheme.typography.titleMedium, maxLines = 3, overflow = TextOverflow.Ellipsis)
                Text(pc, style = MaterialTheme.typography.bodyMedium)
                if (request.action == "create") {
                    Text(pending.project ?: stringResource(R.string.ui_no_project))
                    Text(scheduledTaskStatusLabel(request.status.orEmpty()))
                }
                if (request.action != "run") Text(scheduledTaskScheduleLabel(request.rrule ?: task?.rrule.orEmpty()))
                Text(stringResource(message))
            }
        },
        confirmButton = { TextButton(onClick = confirm, modifier = Modifier.testTag("task-confirm")) { Text(stringResource(label)) } },
        dismissButton = { TextButton(onClick = dismiss, modifier = Modifier.testTag("task-cancel")) { Text(stringResource(R.string.ui_cancel)) } })
}

@Composable private fun TaskContents(page: ScheduledTaskDetailPage, pc: String, enabled: Boolean, more: () -> Unit,
    openChat: (Chat) -> Unit, action: (String) -> Unit) {
    val task = page.task
    val colors = MaterialTheme.colorScheme
    val zone = remember(page.timeZone) { runCatching { ZoneId.of(page.timeZone) }.getOrNull() }
    val locale = LocalConfiguration.current.locales[0]
    val clock = remember(zone, locale) {
        DateTimeFormatter.ofLocalizedDateTime(FormatStyle.MEDIUM, FormatStyle.SHORT).withLocale(locale).withZone(zone ?: ZoneId.systemDefault())
    }
    fun time(epoch: Long) = clock.format(Instant.ofEpochMilli(epoch))
    var expanded by remember(page.prompt) { mutableStateOf(false) }
    var clipped by remember(page.prompt) { mutableStateOf(false) }
    LazyColumn(Modifier.fillMaxSize().testTag("task-runs"), contentPadding = PaddingValues(start = 18.dp, end = 18.dp, bottom = 24.dp)) {
        item {
            Column(Modifier.padding(vertical = 8.dp), verticalArrangement = Arrangement.spacedBy(12.dp)) {
                Row(verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                    ChatIcon(ChatGlyph.Monitor, modifier = Modifier.size(17.dp), tint = colors.secondary)
                    Text(pc, style = MaterialTheme.typography.bodyMedium, modifier = Modifier.weight(1f), color = colors.secondary,
                        maxLines = 1, overflow = TextOverflow.Ellipsis)
                    Surface(shape = CircleShape, color = colors.surfaceContainerHigh) {
                        Text(scheduledTaskStatusLabel(task.status), style = MaterialTheme.typography.labelLarge,
                            modifier = Modifier.padding(vertical = 5.dp, horizontal = 12.dp).testTag("task-status"))
                    }
                }
                Text(task.name, style = MaterialTheme.typography.headlineSmall)
                Row(verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                    ScheduledClock(Modifier.size(18.dp))
                    Text(scheduledTaskScheduleLabel(task.rrule), style = MaterialTheme.typography.bodyLarge, modifier = Modifier.testTag("task-schedule"))
                }
                Text(listOfNotNull(
                    stringResource(R.string.task_pc_time), page.timeZone.takeIf { it.isNotBlank() },
                    task.model, task.reasoningEffort?.let { composerEffortLabel(it) }
                ).joinToString(" · "), style = MaterialTheme.typography.bodyMedium, color = colors.onSurfaceVariant)
                if (zone == null) Text(stringResource(R.string.task_phone_time), style = MaterialTheme.typography.bodySmall, color = colors.onSurfaceVariant)
                if (task.status == "ACTIVE") task.nextRunAt?.let {
                    Text(stringResource(R.string.task_next_run, time(it)), style = MaterialTheme.typography.bodyMedium)
                }
                if (task.canRun || task.canEdit && task.status in setOf("ACTIVE", "PAUSED")) {
                    Row(Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.spacedBy(10.dp)) {
                        if (task.canRun) Button(onClick = { action("run") }, enabled = enabled,
                            contentPadding = PaddingValues(horizontal = 12.dp, vertical = 10.dp),
                            modifier = Modifier.weight(1f).heightIn(min = 48.dp).testTag("task-run")) {
                            ChatIcon(ChatGlyph.Play, modifier = Modifier.size(16.dp))
                            Spacer(Modifier.width(6.dp))
                            Text(stringResource(R.string.task_run))
                        }
                        if (task.canEdit && task.status in setOf("ACTIVE", "PAUSED")) {
                            val pause = task.status == "ACTIVE"
                            OutlinedButton(onClick = { action(if (pause) "pause" else "resume") }, enabled = enabled,
                                contentPadding = PaddingValues(horizontal = 10.dp, vertical = 10.dp),
                                modifier = Modifier.weight(1f).heightIn(min = 48.dp).testTag(if (pause) "task-pause" else "task-resume")) {
                                if (pause) {
                                    ChatIcon(ChatGlyph.Pause, modifier = Modifier.size(16.dp))
                                    Spacer(Modifier.width(6.dp))
                                }
                                Text(stringResource(if (pause) R.string.task_pause else R.string.task_resume))
                            }
                        }
                    }
                }
                Text(stringResource(R.string.task_instructions), style = MaterialTheme.typography.titleMedium, modifier = Modifier.padding(top = 12.dp))
                SelectionContainer {
                    Text(page.prompt, style = MaterialTheme.typography.bodyLarge, maxLines = if (expanded) Int.MAX_VALUE else 5,
                        overflow = TextOverflow.Ellipsis, onTextLayout = { if (!expanded) clipped = it.hasVisualOverflow },
                        modifier = Modifier.testTag("task-instructions"))
                }
                if (expanded || clipped) {
                    TextButton(onClick = { expanded = !expanded }, modifier = Modifier.testTag("task-instructions-toggle")) {
                        Text(stringResource(if (expanded) R.string.task_less else R.string.task_more))
                    }
                }
                HorizontalDivider(color = colors.outlineVariant)
                Text(stringResource(R.string.task_runs), style = MaterialTheme.typography.titleMedium, modifier = Modifier.padding(top = 4.dp))
            }
        }
        items(page.runs, key = { "${it.chat.id}\u0000${it.createdAt}" }) { run ->
            Row(Modifier.fillMaxWidth().clickable(enabled = enabled) { openChat(run.chat) }
                .heightIn(min = 64.dp).padding(vertical = 10.dp).testTag("task-chat-${run.chat.id}"),
                verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(10.dp)) {
                Column(Modifier.weight(1f), verticalArrangement = Arrangement.spacedBy(3.dp)) {
                    Text(run.chat.title, style = MaterialTheme.typography.bodyLarge, maxLines = 1, overflow = TextOverflow.Ellipsis)
                    val manual = run.manual && run.status != "MANUAL"
                    Text(listOfNotNull(time(run.createdAt), if (manual) stringResource(R.string.task_manual) else null,
                        scheduledTaskStatusLabel(run.status)).joinToString(" · "), style = MaterialTheme.typography.bodySmall,
                        color = if (run.status == "FAILED") colors.error else colors.onSurfaceVariant)
                }
                ChatIcon(ChatGlyph.ChevronRight, modifier = Modifier.size(16.dp), tint = colors.onSurfaceVariant)
            }
        }
        if (page.nextCursor != null) item {
            TextButton(onClick = more, enabled = enabled, modifier = Modifier.fillMaxWidth().testTag("task-runs-more")) {
                Text(stringResource(R.string.task_more_runs))
            }
        } else if (page.runs.isEmpty()) item {
            Text(stringResource(R.string.task_no_runs), style = MaterialTheme.typography.bodyMedium, color = colors.onSurfaceVariant)
        }
    }
}
