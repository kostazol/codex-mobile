package dev.codex.mobile

import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.lazy.rememberLazyListState
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.window.Dialog
import androidx.compose.ui.window.DialogProperties
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.flow.first
import kotlinx.coroutines.withContext

/** Leave the chat and composer mounted. Only choosing a row can replace the
 * reading window. Back cancels the private read and discards the previews. */
@Composable internal fun MyMessagesDialog(state: ScreenState, projection: HistoryProjection, controller: MobileController,
    navigation: HistoryNavigation) {
    val owner = state.historyThreadOwner()
    val entries = remember(owner) { mutableStateListOf<MyMessage>() }
    val seen = remember(owner) { mutableSetOf<Triple<String?, String?, String?>>() }
    val keys = remember(owner) { mutableSetOf<String>() }
    var page by remember(owner) { mutableStateOf<MyMessagesPage?>(null) }
    var loading by remember(owner) { mutableStateOf<MyMessagesCursor?>(MyMessagesCursor()) }
    var failure by remember(owner) { mutableStateOf<Int?>(null) }
    var coverage by remember(owner) { mutableStateOf(MyMessagesCoverage.Available) }
    val list = rememberLazyListState()
    LaunchedEffect(owner, loading) {
        val cursor = loading ?: return@LaunchedEffect
        val restart = page != null && cursor.history == null && cursor.historyCursor == null
        try {
            val current = if (page == null && failure == null) withContext(Dispatchers.Default) { state.visibleMyMessages(projection) } else null
            val result = current ?: controller.myMessages(owner, cursor)
            if (restart) {
                entries.clear()
                keys.clear()
                seen.clear()
                coverage = MyMessagesCoverage.Available
                list.requestScrollToItem(0)
            }
            seen += cursor.key
            if (result.earlier != null && result.earlier.key in seen)
                throw ApiFailure(502, "Repeated message page.", code = "latest_prompt_invalid_cursor")
            entries.addAll(result.entries.filter { keys.add(it.target.key) })
            page = result
            coverage = maxOf(coverage, result.coverage)
            failure = null
        } catch (cancelled: CancellationException) {
            throw cancelled
        } catch (error: Exception) {
            failure = when ((error as? ApiFailure)?.code) {
                "group_changed", "latest_prompt_changed" -> R.string.history_prompt_changed
                "latest_prompt_timeout" -> R.string.history_prompt_timeout
                "latest_prompt_incomplete", "latest_prompt_invalid_cursor" -> R.string.history_prompt_incomplete
                else -> R.string.history_search_unavailable
            }
        } finally {
            if (loading === cursor) loading = null
        }
    }

    val earlier = page?.earlier
    val paging = loading != null && loading === earlier
    val blocking = navigation.seeking || loading != null && !paging
    if (earlier != null && loading == null && !navigation.seeking && failure == null && navigation.error == null) {
        LaunchedEffect(owner, earlier) {
            snapshotFlow {
                val lastVisible = list.layoutInfo.visibleItemsInfo.lastOrNull()?.index ?: -1
                entries.isEmpty() || lastVisible >= (entries.size - 2).coerceAtLeast(0)
            }.first { it }
            loading = earlier
        }
    }
    Dialog(onDismissRequest = navigation.closeTool, properties = DialogProperties(usePlatformDefaultWidth = false)) {
        Surface(modifier = Modifier.fillMaxSize().testTag("history-my-messages")) {
            Column(Modifier.fillMaxSize().safeDrawingPadding()) {
                Row(Modifier.fillMaxWidth().padding(8.dp), verticalAlignment = Alignment.CenterVertically) {
                    IconButton(onClick = navigation.closeTool, modifier = Modifier.testTag("history-my-messages-close")) {
                        ChatIcon(ChatGlyph.Back, stringResource(R.string.history_my_messages_close))
                    }
                    Text(stringResource(R.string.history_my_messages), Modifier.weight(1f), style = MaterialTheme.typography.titleLarge)
                    if (blocking) CircularProgressIndicator(Modifier.padding(12.dp).size(20.dp), strokeWidth = 2.dp)
                }
                HorizontalDivider()
                LazyColumn(Modifier.weight(1f).fillMaxWidth().testTag("history-my-messages-list"), state = list) {
                    items(entries, key = { it.target.key }) { entry ->
                        MyMessageRow(entry, enabled = !blocking) {
                            if (paging) loading = null
                            page?.let { navigation.selectMessage(it.selection(entry)) }
                        }
                    }
                    if (paging) item(key = "my-messages-paging") {
                        Box(Modifier.fillMaxWidth().padding(12.dp).testTag("history-my-messages-paging"),
                            contentAlignment = Alignment.Center) {
                            CircularProgressIndicator(Modifier.size(20.dp), strokeWidth = 2.dp)
                        }
                    }
                    if (!blocking && failure == null) {
                        val empty = entries.isEmpty() && page?.earlier == null
                        if (coverage == MyMessagesCoverage.Unavailable || empty && coverage == MyMessagesCoverage.Uncertain) item {
                            Text(stringResource(R.string.history_my_messages_partial),
                                Modifier.padding(20.dp).testTag("history-my-messages-partial"),
                                color = MaterialTheme.colorScheme.onSurfaceVariant)
                        } else if (empty) item {
                            Text(stringResource(R.string.history_my_messages_empty), Modifier.padding(20.dp),
                                color = MaterialTheme.colorScheme.onSurfaceVariant)
                        }
                    }
                }
                val error = navigation.error ?: failure?.let { stringResource(it) }
                if (loading == null && !navigation.seeking && error != null) ErrorCard(error, {
                    navigation.cancel()
                    loading = if (navigation.error != null || failure == R.string.history_prompt_changed ||
                        failure == R.string.history_prompt_incomplete) MyMessagesCursor()
                    else page?.earlier ?: MyMessagesCursor()
                }, Modifier.testTag("history-my-messages-error"))
            }
        }
    }
}

@Composable private fun MyMessageRow(entry: MyMessage, enabled: Boolean, onSelect: () -> Unit) {
    val context = LocalContext.current
    Row(Modifier.fillMaxWidth().heightIn(min = 56.dp).testTag("history-my-message-${entry.target.key}")
        .clickable(enabled = enabled, onClick = onSelect).padding(horizontal = 20.dp, vertical = 14.dp),
        horizontalArrangement = Arrangement.spacedBy(12.dp), verticalAlignment = Alignment.CenterVertically) {
        Column(Modifier.weight(1f), verticalArrangement = Arrangement.spacedBy(4.dp)) {
            entry.startedAt?.let { timestamp ->
                val date = java.util.Date(timestamp)
                val day = android.text.format.DateFormat.getMediumDateFormat(context).format(date)
                val time = android.text.format.DateFormat.getTimeFormat(context).format(date)
                Text("$day $time", style = MaterialTheme.typography.labelMedium, color = MaterialTheme.colorScheme.onSurfaceVariant)
            }
            Text(entry.preview.ifBlank { stringResource(R.string.history_my_messages_attachment) },
                style = MaterialTheme.typography.bodyLarge, maxLines = 4, overflow = TextOverflow.Ellipsis)
        }
        ChatIcon(ChatGlyph.ChevronRight, tint = MaterialTheme.colorScheme.onSurfaceVariant)
    }
    HorizontalDivider(Modifier.padding(start = 20.dp))
}
