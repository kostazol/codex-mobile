package dev.codex.mobile

import androidx.compose.foundation.Canvas
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.LazyListState
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.lazy.rememberLazyListState
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.StrokeCap
import androidx.compose.ui.graphics.drawscope.Stroke
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.heading
import androidx.compose.ui.semantics.paneTitle
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.window.Dialog
import androidx.compose.ui.window.DialogProperties
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.withTimeoutOrNull

internal data class ScheduledTasksRoute(val origin: String, val taskId: String?)

@Composable internal fun ScheduledClock(
    modifier: Modifier = Modifier, tint: Color = MaterialTheme.colorScheme.secondary
) {
    Canvas(modifier) {
        val unit = size.minDimension / 24f
        val stroke = unit * 1.8f
        drawCircle(tint, radius = unit * 9f, style = Stroke(width = stroke))
        drawLine(tint, center, center - Offset(0f, unit * 5), stroke, StrokeCap.Round)
        drawLine(tint, center, center + Offset(unit * 3.5f, unit * 2), stroke, StrokeCap.Round)
    }
}

@Composable internal fun ScheduledTasksBrowser(
    state: ScreenState,
    controller: MobileController,
    route: ScheduledTasksRoute,
    close: () -> Unit,
    openChat: (String, Chat) -> Unit
) {
    var origin by remember(route) { mutableStateOf(route.origin) }
    if (origin != state.serverUrl && origin !in state.savedServers) {
        LaunchedEffect(origin) { close() }
        return
    }
    val servers = rememberLazyListState()
    // Keep the underlying chat, search, scroll and draft intact until a run is opened.
    Dialog(onDismissRequest = close, properties = DialogProperties(
        usePlatformDefaultWidth = false, decorFitsSystemWindows = false, dismissOnClickOutside = false
    )) {
        val title = stringResource(R.string.scheduled_tasks_title)
        Surface(Modifier.fillMaxSize().semantics { paneTitle = title }, color = MaterialTheme.colorScheme.background) {
            Column(Modifier.fillMaxSize().safeDrawingPadding()) {
                if (state.serverSwitchBusy) LinearProgressIndicator(Modifier.fillMaxWidth())
                if (state.serverSwitchError != null) Text(stringResource(R.string.servers_switch_failed),
                    color = MaterialTheme.colorScheme.error, modifier = Modifier.padding(12.dp))
                key(origin) {
                    val list = rememberLazyListState()
                    var taskId by remember { mutableStateOf(route.taskId) }
                    var detail by remember { mutableStateOf(taskId != null) }
                    if (detail) {
                        ScheduledTaskDetail(origin, taskId, controller, back = {
                            if (route.taskId != null) close() else detail = false
                        }, openChat = openChat, modifier = Modifier.fillMaxSize())
                    } else {
                        ScheduledTasksList(state, controller, origin, servers, list, close,
                            choose = { origin = it }, select = { taskId = it; detail = true })
                    }
                }
            }
        }
    }
}

@Composable private fun ScheduledTasksList(
    state: ScreenState,
    controller: MobileController,
    origin: String,
    servers: LazyListState,
    list: LazyListState,
    close: () -> Unit,
    choose: (String) -> Unit,
    select: (String?) -> Unit
) {
    var page by remember { mutableStateOf<ScheduledTaskList?>(null) }
    var failure by remember { mutableStateOf<Int?>(null) }
    var attempt by remember { mutableIntStateOf(0) }
    LaunchedEffect(origin, attempt) {
        failure = null
        try {
            page = checkNotNull(withTimeoutOrNull(12_000) { controller.scheduledTasks(origin) })
        } catch (cancel: CancellationException) {
            throw cancel
        } catch (error: Exception) {
            failure = when ((error as? ApiFailure)?.status) {
                404, 501 -> R.string.scheduled_pc_update
                503 -> R.string.scheduled_unavailable
                else -> R.string.scheduled_load_failed
            }
        }
    }
    val result = page
    val colors = MaterialTheme.colorScheme
    Column(Modifier.fillMaxSize().testTag("scheduled-tasks")) {
        Row(Modifier.fillMaxWidth().padding(horizontal = 14.dp, vertical = 12.dp),
            horizontalArrangement = Arrangement.spacedBy(12.dp), verticalAlignment = Alignment.CenterVertically) {
            Surface(shape = CircleShape, color = colors.surfaceContainer) {
                IconButton(onClick = close, modifier = Modifier.testTag("scheduled-back")) {
                    ChatIcon(ChatGlyph.Back, stringResource(R.string.ui_back_chats), Modifier.size(26.dp))
                }
            }
            Text(stringResource(R.string.scheduled_tasks_short), style = MaterialTheme.typography.titleMedium,
                modifier = Modifier.weight(1f).semantics { heading() }, maxLines = 1, overflow = TextOverflow.Ellipsis)
            if (result?.canCreate == true) {
                FilledTonalButton(onClick = { select(null) }, modifier = Modifier.testTag("scheduled-create"),
                    contentPadding = PaddingValues(horizontal = 14.dp, vertical = 8.dp)) {
                    ChatIcon(ChatGlyph.Plus, modifier = Modifier.size(18.dp))
                    Spacer(Modifier.width(6.dp))
                    Text(stringResource(R.string.scheduled_create))
                }
            }
        }
        if (state.savedServers.size > 1) {
            ServerFilterRow(state, origin, servers, showAll = false, choose = { if (it != null) choose(it) },
                tagPrefix = "scheduled")
        }
        val error = failure
        when {
            error != null -> ErrorCard(stringResource(error, state.serverLabel(origin)), { attempt++ },
                Modifier.padding(16.dp).testTag("scheduled-list-error"))
            result == null -> Box(Modifier.fillMaxSize(), contentAlignment = Alignment.Center) {
                FloatingReadLoading(stringResource(R.string.scheduled_loading))
            }
            else -> LazyColumn(Modifier.fillMaxSize().testTag("scheduled-list"), state = list,
                contentPadding = PaddingValues(vertical = 8.dp)) {
                item {
                    Text(stringResource(R.string.scheduled_zone, result.timeZone), style = MaterialTheme.typography.bodySmall,
                        color = colors.secondary, modifier = Modifier.padding(horizontal = 16.dp, vertical = 8.dp))
                }
                if (result.tasks.isEmpty()) item {
                    Text(stringResource(R.string.scheduled_empty), modifier = Modifier.padding(16.dp),
                        color = colors.onSurfaceVariant)
                }
                if (!result.canCreate) item {
                    Text(stringResource(R.string.scheduled_no_create), modifier = Modifier.padding(16.dp),
                        style = MaterialTheme.typography.bodyMedium, color = colors.onSurfaceVariant)
                }
                items(result.tasks, key = { it.id }) { task ->
                    Row(Modifier.fillMaxWidth().clickable { select(task.id) }.heightIn(min = 60.dp)
                        .padding(horizontal = 16.dp, vertical = 10.dp).testTag("scheduled-task-${task.id}"),
                        verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(12.dp)) {
                        ScheduledClock(Modifier.size(21.dp))
                        Column(Modifier.weight(1f), verticalArrangement = Arrangement.spacedBy(3.dp)) {
                            Text(task.name, style = MaterialTheme.typography.bodyLarge,
                                maxLines = 1, overflow = TextOverflow.Ellipsis)
                            Text(scheduledTaskStatusLabel(task.status) + " · " + scheduledTaskScheduleLabel(task.rrule),
                                color = colors.secondary, style = MaterialTheme.typography.bodyMedium,
                                maxLines = 1, overflow = TextOverflow.Ellipsis)
                        }
                        ChatIcon(ChatGlyph.ChevronRight, tint = colors.secondary)
                    }
                }
            }
        }
    }
}
