package dev.codex.mobile

import android.text.format.DateFormat
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.*
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalConfiguration
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.clearAndSetSemantics
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.semantics.stateDescription
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import java.time.Instant
import java.time.ZoneId
import java.time.format.DateTimeFormatter

internal val OverviewRecentRowMinHeight = 58.dp
internal val OverviewRecentDividerHeight = 1.dp

@Composable internal fun OverviewStatus(chat: Chat) {
    val accent = overviewColors().accent
    val description = chatStatusDescription(chat)
    val symbol = Modifier.size(16.dp).clearAndSetSemantics { contentDescription = description }
    when {
        chat.phase == "waiting" -> ChatIcon(ChatGlyph.Question, modifier = symbol, tint = accent)
        chat.phase == "running" -> CircularProgressIndicator(symbol, strokeWidth = 1.6.dp, color = accent)
        chat.queued -> ChatIcon(ChatGlyph.Queue, modifier = symbol, tint = accent)
    }
}

@Composable internal fun OverviewRows(
    rows: List<GroupedChatRow>, sections: ChatSections, compact: Boolean, current: Boolean,
    select: (String) -> Unit, showTasks: (String, String) -> Unit
) {
    rows.forEachIndexed { index, entry ->
        if (index > 0 && !compact) HorizontalDivider(Modifier.padding(start = 14.dp),
            thickness = OverviewRecentDividerHeight, color = overviewColors().border)
        val id = entry.automationId
        if (id == null) OverviewChat(entry.chat, sections, compact, current, select)
        else {
            val key = "${if (compact) "project" else "recent"}:${entry.origin}:$id"
            val expanded = sections.taskExpanded(key)
            ScheduledGroupHeader(entry, null, expanded) { sections.toggleTask(key) }
            if (expanded) {
                TextButton(onClick = { showTasks(entry.origin, id) },
                    modifier = Modifier.padding(start = 18.dp).heightIn(min = 48.dp)) {
                    Text(stringResource(R.string.scheduled_details_link), color = overviewColors().accent)
                }
                Column(Modifier.padding(start = 18.dp)) {
                    for (run in entry.runs) OverviewChat(run, sections, compact, current, select)
                }
            }
        }
    }
}

@Composable private fun OverviewChat(
    chat: Chat, sections: ChatSections, compact: Boolean, current: Boolean, select: (String) -> Unit
) {
    val colors = overviewColors()
    val status = if (current) chatStatusDescription(chat) else ""
    val tag = if (compact) "overview-project-chat-${chat.id}" else "chat-${chat.id}"
    Row(Modifier.fillMaxWidth().clickable { select(chat.id) }.heightIn(min = if (compact) 48.dp else OverviewRecentRowMinHeight)
        .padding(horizontal = 14.dp, vertical = 7.dp).testTag(tag)
        .semantics { if (status.isNotEmpty()) stateDescription = status },
        verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(10.dp)) {
        Column(Modifier.weight(1f), verticalArrangement = Arrangement.spacedBy(2.dp)) {
            Text(chat.title, color = colors.text, style = MaterialTheme.typography.bodyMedium,
                fontSize = if (compact) 14.sp else 15.sp, maxLines = 1, overflow = TextOverflow.Ellipsis)
            if (!compact && !chat.project.isNullOrBlank()) {
                Text(chat.project, style = MaterialTheme.typography.bodySmall, color = colors.muted,
                    maxLines = 1, overflow = TextOverflow.Ellipsis)
            }
        }
        if (status.isNotEmpty()) Box(Modifier.clearAndSetSemantics { }) { OverviewStatus(chat) }
        else if (chat.updatedAt > 0) Text(overviewDate(chat, sections), style = MaterialTheme.typography.labelSmall,
            color = colors.muted, maxLines = 1)
    }
}

@Composable private fun overviewDate(chat: Chat, sections: ChatSections): String {
    val group = sections.group(chat)
    if (group == ChatDateGroup.Yesterday) return stringResource(R.string.quick_yesterday)
    val locale = LocalConfiguration.current.locales[0]
    val clock24 = DateFormat.is24HourFormat(LocalContext.current)
    return remember(chat.updatedAt, sections, locale, clock24) {
        val time = Instant.ofEpochMilli(chat.updatedAt).atZone(ZoneId.systemDefault())
        val skeleton = when {
            group == ChatDateGroup.Today -> if (clock24) "Hm" else "hm"
            time.year == sections.today.year -> "MMMd"
            else -> "yMd"
        }
        time.format(DateTimeFormatter.ofPattern(DateFormat.getBestDateTimePattern(locale, skeleton), locale))
    }
}
