package dev.codex.mobile

import android.text.format.DateFormat
import androidx.compose.foundation.Canvas
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.lazy.LazyListScope
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.runtime.*
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.StrokeCap
import androidx.compose.ui.platform.LocalConfiguration
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.*
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.lifecycle.Lifecycle
import androidx.lifecycle.compose.LocalLifecycleOwner
import androidx.lifecycle.repeatOnLifecycle
import java.time.LocalDate
import java.time.ZoneId
import java.time.format.DateTimeFormatter
import kotlinx.coroutines.delay

// One calendar per visible list. Recheck on resume and at the next minute even
// when no catalog revision changes, including while crossing local midnight.
@Composable internal fun rememberChatSections(scope: String?, query: String): ChatSections {
    val lifecycle = LocalLifecycleOwner.current.lifecycle
    fun readCalendar() = ZoneId.systemDefault().let { it to LocalDate.now(it) }
    val calendar by produceState(readCalendar(), lifecycle) {
        lifecycle.repeatOnLifecycle(Lifecycle.State.STARTED) {
            while (true) {
                value = readCalendar()
                delay(60_000L - System.currentTimeMillis() % 60_000L)
            }
        }
    }
    return remember(scope, query, calendar) { ChatSections(calendar.first, calendar.second) }
}

internal class ChatSections(private val zone: ZoneId, val today: LocalDate) {
    // The priority section has no date. Keep disclosure state across catalog refreshes.
    private val collapsed = mutableStateMapOf<ChatDateGroup?, Boolean>()
    fun group(chat: Chat) = chatDateGroup(chat.updatedAt, today, zone)
    fun expanded(group: ChatDateGroup?) = collapsed[group] != true
    fun toggle(group: ChatDateGroup?) { collapsed[group] = expanded(group) }
}

@Composable private fun sectionLabel(group: ChatDateGroup?, today: LocalDate): String = when (group) {
    null -> stringResource(R.string.ui_priority)
    ChatDateGroup.Today -> stringResource(R.string.history_today)
    ChatDateGroup.Yesterday -> stringResource(R.string.quick_yesterday)
    ChatDateGroup.Previous7Days -> stringResource(R.string.quick_previous_week)
    ChatDateGroup.Previous30Days -> stringResource(R.string.quick_previous_month)
    ChatDateGroup.Older -> stringResource(R.string.quick_older)
    is ChatDateGroup.Month -> {
        val locale = LocalConfiguration.current.locales[0]
        remember(group, locale, today.year) {
            val skeleton = if (group.value.year == today.year) "MMMM" else "yMMMM"
            val pattern = DateFormat.getBestDateTimePattern(locale, skeleton)
            group.value.format(DateTimeFormatter.ofPattern(pattern, locale)).replaceFirstChar { it.titlecase(locale) }
        }
    }
}

internal fun <T> LazyListScope.chatSections(
    sections: ChatSections,
    priority: List<T>,
    recent: List<T>,
    chat: (T) -> Chat,
    rowKey: (T) -> String,
    row: @Composable (T) -> Unit
) {
    fun section(group: ChatDateGroup?, key: String, entries: List<T>, first: Boolean) {
        val expanded = sections.expanded(group)
        item(key = key, contentType = "chat-heading") {
            val label = sectionLabel(group, sections.today)
            val action = stringResource(if (expanded) R.string.ui_collapse_named else R.string.ui_expand_named, label)
            Row(Modifier.fillMaxWidth().padding(top = if (first) 10.dp else 20.dp)
                .clickable(onClickLabel = action) { sections.toggle(group) }
                .heightIn(min = 48.dp).padding(horizontal = 16.dp, vertical = 8.dp)
                .semantics { heading() }.testTag(key),
                verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(6.dp)) {
                Text(label, style = MaterialTheme.typography.bodyLarge, fontWeight = FontWeight.Medium,
                    modifier = Modifier.weight(1f, fill = false))
                ChatIcon(if (expanded) ChatGlyph.ChevronDown else ChatGlyph.ChevronRight,
                    modifier = Modifier.size(24.dp), tint = MaterialTheme.colorScheme.secondary)
            }
        }
        if (expanded) items(entries, key = rowKey, contentType = { "chat" }) { row(it) }
    }
    if (priority.isNotEmpty()) section(null, "quick-servers-active", priority, true)
    val groups = recent.groupBy { sections.group(chat(it)) }
    groups.entries.forEachIndexed { index, (group, entries) ->
        val key = if (index == 0) "quick-servers-recent" else "quick-date-$group"
        section(group, key, entries, priority.isEmpty() && index == 0)
    }
}

@Composable internal fun ChatRow(chat: Chat, selected: Boolean, select: (String) -> Unit,
    serverName: String? = null, testTag: String = "chat-${chat.id}", enabled: Boolean = true) {
    val colors = MaterialTheme.colorScheme
    val phase = when (chat.phase) {
        "running" -> stringResource(R.string.ui_working)
        "waiting" -> stringResource(R.string.ui_needs_attention)
        else -> null
    }
    val queued = if (chat.queued) stringResource(R.string.ui_queued) else null
    val status = listOfNotNull(phase, queued).joinToString(", ")
    Surface(shape = RoundedCornerShape(16.dp), color = if (selected) colors.surfaceContainerLow else Color.Transparent,
        modifier = Modifier.fillMaxWidth().padding(horizontal = 6.dp)
            .clickable(enabled = enabled) { select(chat.id) }.semantics {
                this.selected = selected
                if (status.isNotEmpty()) stateDescription = status
            }.testTag(testTag)) {
        Column(Modifier.heightIn(min = 48.dp).padding(horizontal = 10.dp, vertical = 8.dp),
            verticalArrangement = Arrangement.Center) {
            Row(Modifier.fillMaxWidth(), verticalAlignment = Alignment.CenterVertically,
                horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                Text(chat.title, style = MaterialTheme.typography.bodyLarge, letterSpacing = .1.sp,
                    maxLines = 1, overflow = TextOverflow.Ellipsis, modifier = Modifier.weight(1f))
                if (chat.queued) ChatIcon(ChatGlyph.Queue, modifier = Modifier.size(18.dp), tint = colors.secondary)
                ChatStatus(chat)
            }
            val project = chat.project?.takeIf(String::isNotBlank)
            if (serverName != null || project != null) {
                Spacer(Modifier.height(3.dp))
                ChatContextLine(serverName, project)
            }
        }
    }
}

@Composable private fun ChatContextLine(serverName: String?, project: String?) {
    // A short PC takes only its natural width. A long PC must leave room for the folder.
    BoxWithConstraints(Modifier.fillMaxWidth()) {
        val pcLimit = if (project == null) maxWidth else maxWidth * .46f
        Row(horizontalArrangement = Arrangement.spacedBy(12.dp), verticalAlignment = Alignment.CenterVertically) {
            if (serverName != null) ContextLabel(ChatGlyph.Monitor, serverName, Modifier.widthIn(max = pcLimit))
            if (project != null) ContextLabel(ChatGlyph.Folder, project, Modifier.weight(1f))
        }
    }
}

@Composable private fun ContextLabel(icon: ChatGlyph, text: String, modifier: Modifier) {
    val color = MaterialTheme.colorScheme.secondary
    Row(modifier, horizontalArrangement = Arrangement.spacedBy(4.dp), verticalAlignment = Alignment.CenterVertically) {
        ChatIcon(icon, modifier = Modifier.size(16.dp), tint = color, strokeWidth = 2f)
        Text(text, style = MaterialTheme.typography.labelLarge, fontWeight = FontWeight.Normal, letterSpacing = .2.sp, color = color,
            maxLines = 1, overflow = TextOverflow.Ellipsis)
    }
}

@Composable private fun ChatStatus(chat: Chat) {
    val modifier = Modifier.size(18.dp).testTag("chat-status-${chat.id}")
    val colors = MaterialTheme.colorScheme
    when (chat.phase) {
        "running" -> CircularProgressIndicator(modifier, strokeWidth = 2.dp, color = colors.secondary)
        "waiting" -> {
            val accent = if (colors.background.red < .5f) Color(0xFF82AAFF) else Color(0xFF285ACC)
            Canvas(modifier) {
                val r = size.minDimension / 2
                drawCircle(accent, r * .9f)
                drawLine(colors.background, Offset(r, r * .53f), Offset(r, r * 1.09f), r * .2f, StrokeCap.Round)
                drawCircle(colors.background, r * .115f, Offset(r, r * 1.45f))
            }
        }
    }
}
