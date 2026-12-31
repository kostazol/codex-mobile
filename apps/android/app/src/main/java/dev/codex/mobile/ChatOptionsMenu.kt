package dev.codex.mobile

import androidx.compose.foundation.layout.*
import androidx.compose.material3.*
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.unit.dp

@Composable internal fun ChatOptionsMenuItems(
    state: ChatMenuUiState,
    onStatus: () -> Unit,
    onNewChat: () -> Unit,
    onSubagents: () -> Unit,
    onRefresh: () -> Unit,
    onRename: () -> Unit = {},
    onCopied: () -> Unit = {},
    readWorkingDirectory: suspend (String) -> String? = { null },
    onHistory: (HistoryTool) -> Unit = {},
    isMenuOpen: () -> Boolean = { true },
) {
    val threadId = state.selectedId
    var copyingSession by remember(threadId, isMenuOpen()) { mutableStateOf(false) }
    if (threadId != null && copyingSession) {
        ChatSessionCopyMenu(threadId, onBack = { copyingSession = false },
            onCopied = onCopied, readWorkingDirectory = readWorkingDirectory,
            isOpen = { copyingSession && isMenuOpen() })
        return
    }
    if (threadId != null) {
        SessionStatusMenuItem(state.status, onStatus)
        ChatOptionsMenuItem(stringResource(R.string.history_search_input), "history-search-open", { onHistory(HistoryTool.Search) },
            icon = { ChatIcon(ChatGlyph.Search) })
        ChatOptionsMenuItem(stringResource(R.string.history_my_messages), "history-my-messages-open", { onHistory(HistoryTool.MyMessages) },
            icon = { ChatIcon(ChatGlyph.Queue) })
        ChatOptionsMenuItem(stringResource(R.string.chat_rename), "menu-rename-chat", onRename,
            enabled = state.canRenameThreads && state.selectedChat != null,
            icon = { ChatIcon(ChatGlyph.Edit, modifier = Modifier.testTag("menu-rename-chat-icon")) })
        ChatOptionsMenuItem(stringResource(R.string.new_chat), "menu-new-chat", onNewChat,
            enabled = state.canCreateThreads && state.selectedChat?.let { it.projectId != null || it.project == null } == true && !state.creating,
            icon = { ChatIcon(ChatGlyph.NewChat, modifier = Modifier.testTag("menu-new-chat-icon")) })
        ChatOptionsMenuItem(stringResource(R.string.menu_subagents), "subagents-open", onSubagents,
            icon = { ChatIcon(ChatGlyph.Robot, modifier = Modifier.testTag("menu-subagents-icon")) })
    }
    ChatOptionsMenuItem(stringResource(R.string.menu_refresh), "refresh-current-view", onRefresh,
        icon = { ChatIcon(ChatGlyph.Retry, modifier = Modifier.testTag("menu-refresh-icon")) })
    if (threadId != null) {
        ChatOptionsMenuItem(stringResource(R.string.chat_copy_menu), "menu-copy-session", { copyingSession = true },
            icon = { ChatIcon(ChatGlyph.Copy) })
    }
}

/** All chat options share the same icon slot, text style, padding and touch target. */
@Composable internal fun ChatOptionsMenuItem(
    title: String,
    tag: String,
    onClick: () -> Unit,
    enabled: Boolean = true,
    icon: @Composable () -> Unit,
    supportingText: (@Composable () -> Unit)? = null,
) {
    DropdownMenuItem(onClick = onClick, enabled = enabled,
        modifier = Modifier.widthIn(max = 320.dp).heightIn(min = 64.dp).testTag(tag),
        contentPadding = PaddingValues(horizontal = 16.dp, vertical = 8.dp),
        leadingIcon = { Box(Modifier.size(24.dp), contentAlignment = Alignment.Center) { icon() } },
        text = {
            Column(verticalArrangement = Arrangement.spacedBy(4.dp)) {
                Text(title, style = MaterialTheme.typography.bodyLarge)
                supportingText?.invoke()
            }
        })
}
