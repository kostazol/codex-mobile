package dev.codex.mobile

import androidx.compose.foundation.layout.*
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.semantics.stateDescription
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp

internal data class HistoryActivityLabel(val glyph: ChatGlyph, val text: String)

@Composable private fun integrationLabel(kind: String?, title: String?): HistoryActivityLabel? = when (kind) {
    "computerUse" -> HistoryActivityLabel(ChatGlyph.Monitor,
        title?.takeIf { it.isNotBlank() } ?: stringResource(R.string.history_computer_use))
    "github" -> HistoryActivityLabel(ChatGlyph.Branch, stringResource(R.string.history_github))
    else -> null
}

@Composable internal fun historyActionLabel(row: ConversationRow, running: Boolean): HistoryActivityLabel {
    val group = row.remoteGroup
    val integration = integrationLabel(group?.actionKind, group?.actionTitle?.takeUnless { row.expanded })
    val kinds = (group?.categories?.mapNotNull {
        when (it) {
            "files" -> HistoryWorkKind.Files
            "commands" -> HistoryWorkKind.Commands
            "web" -> HistoryWorkKind.Web
            "tools" -> if (integration == null) HistoryWorkKind.Tools else null
            else -> null
        }
    } ?: row.work.mapNotNull(::historyWorkKind)).distinct().sortedBy { it.ordinal }
    if (!running && integration == null && kinds == listOf(HistoryWorkKind.Files, HistoryWorkKind.Commands))
        return HistoryActivityLabel(ChatGlyph.Edit, stringResource(R.string.history_file_and_command))
    val categories = kinds.map { kind -> stringResource(when (kind) {
        HistoryWorkKind.Files -> if (running) R.string.history_work_files_running else R.string.history_work_files
        HistoryWorkKind.Commands -> if (running) R.string.history_work_commands_running else R.string.history_work_commands
        HistoryWorkKind.Web -> if (running) R.string.history_work_web_running else R.string.history_work_web
        HistoryWorkKind.Tools -> if (running) R.string.history_work_tools_running else R.string.history_work_tools
    }) }
    // Keep the source title's case even when the descriptor has no categories.
    if (integration != null) return integration.copy(text = (listOf(integration.text) + categories).joinToString(", "))
    val glyph = when (kinds.firstOrNull()) {
        HistoryWorkKind.Files -> ChatGlyph.Edit
        HistoryWorkKind.Commands -> ChatGlyph.Terminal
        HistoryWorkKind.Web -> ChatGlyph.Web
        else -> ChatGlyph.Plugin
    }
    val text = categories.joinToString(", ").replaceFirstChar { it.titlecase() }.ifEmpty { stringResource(R.string.history_work_actions) }
    return HistoryActivityLabel(glyph, text)
}

@Composable internal fun historyItemLabel(item: ActivityItem): HistoryActivityLabel {
    // Older catalogs expose only the adapter's exact MCP label. Never parse tool input.
    val kind = item.actionKind ?: "computerUse".takeIf { item.kind == "tool" && item.title == "cua_repl / js" }
    val integration = integrationLabel(kind, item.actionTitle)
    if (integration != null) return integration
    val preview = item.text.lineSequence().firstOrNull { it.isNotBlank() }.orEmpty()
    val glyph = integration?.glyph ?: when (item.title) {
        "File changes" -> ChatGlyph.Edit
        "Terminal" -> ChatGlyph.Terminal
        "Web search" -> ChatGlyph.Web
        "Plan" -> ChatGlyph.File
        else -> ChatGlyph.Plugin
    }
    val title = when {
        item.title == "Terminal" && preview.isNotBlank() -> ""
        item.kind == "plan" -> stringResource(R.string.ui_plan)
        else -> item.title
    }
    val text = listOf(title, preview).filter(String::isNotBlank).joinToString(" · ").ifEmpty { stringResource(R.string.ui_tool) }
    return HistoryActivityLabel(glyph, text)
}

@Composable internal fun RowScope.HistoryActivityText(label: HistoryActivityLabel, running: Boolean = false) {
    val color = MaterialTheme.colorScheme.onSurfaceVariant
    ChatIcon(label.glyph, modifier = Modifier.size(18.dp), tint = color, strokeWidth = 1.65f)
    Text(label.text, Modifier.weight(1f), style = MaterialTheme.typography.bodyMedium, color = color,
        maxLines = 1, overflow = TextOverflow.Ellipsis)
    if (running) CircularProgressIndicator(Modifier.size(14.dp), strokeWidth = 1.5.dp, color = color)
}

@Composable internal fun HistoryContextCompaction(item: ActivityItem, current: Boolean, active: Boolean) {
    val running = item.status == "running" && current && active
    val label = stringResource(when {
        running -> R.string.history_context_compacting
        item.status == "completed" -> R.string.history_context_compacted
        else -> R.string.history_context_compaction
    })
    val observed = observedDescription(current)
    Row(Modifier.fillMaxWidth().heightIn(min = 32.dp).testTag("timeline-compaction-${item.id}")
        .semantics(mergeDescendants = true) { stateDescription = observed },
        verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(8.dp)) {
        HistoryActivityText(HistoryActivityLabel(ChatGlyph.Compact, label), running)
    }
}
