package dev.codex.mobile

import androidx.compose.foundation.layout.*
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.rememberLazyListState
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.heading
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.semantics.stateDescription
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import kotlinx.coroutines.flow.distinctUntilChanged
import kotlinx.coroutines.flow.filter

@Composable internal fun SettingsHeader(
    page: SettingsPage, computerName: String?, onBack: () -> Unit, searching: Boolean, search: () -> Unit
) {
    val overview = page == SettingsPage.Overview
    val colors = overviewColors()
    Box(Modifier.fillMaxWidth().padding(horizontal = 8.dp, vertical = 6.dp)
        .heightIn(min = 48.dp).testTag("remote-header")) {
        Text(
            computerName ?: stringResource(if (searching) R.string.settings_search_title else page.title),
            modifier = Modifier.align(Alignment.Center).padding(horizontal = 54.dp).semantics { heading() }
                .then(if (computerName != null) Modifier.testTag("settings-notification-pc") else Modifier),
            textAlign = TextAlign.Center,
            maxLines = 2,
            overflow = TextOverflow.Ellipsis,
            style = MaterialTheme.typography.titleMedium,
            color = if (overview) colors.text else MaterialTheme.colorScheme.onSurface
        )
        IconButton(onClick = onBack, modifier = Modifier.align(Alignment.CenterStart)
            .then(if (overview && !searching) Modifier else Modifier.testTag("settings-back"))) {
            ChatIcon(ChatGlyph.Back, stringResource(if (overview && !searching) R.string.ui_back_chats else R.string.settings_back),
                tint = if (overview) colors.text else MaterialTheme.colorScheme.onBackground)
        }
        if (overview && !searching) IconButton(onClick = search,
            modifier = Modifier.align(Alignment.CenterEnd).testTag("settings-search-open")) {
            ChatIcon(ChatGlyph.Search, stringResource(R.string.settings_search), tint = colors.text)
        }
    }
}

@Composable internal fun PairScreen(state: ScreenState, controller: MobileController) {
    Surface(Modifier.fillMaxSize()) {
        Column(Modifier.safeDrawingPadding().imePadding().verticalScroll(rememberScrollState()).padding(24.dp), verticalArrangement = Arrangement.spacedBy(18.dp)) {
            Spacer(Modifier.height(48.dp))
            Text("Codex", style = MaterialTheme.typography.headlineMedium)
            Text(stringResource(R.string.ui_welcome), style = MaterialTheme.typography.headlineMedium, fontWeight = FontWeight.Medium)
            if (state.savedServers.isNotEmpty()) {
                Text(stringResource(R.string.servers_title), style = MaterialTheme.typography.titleMedium)
                ServerConnections(state, controller::switchServer)
            }
            Text(stringResource(R.string.ui_pair_intro), style = MaterialTheme.typography.bodyLarge, color = MaterialTheme.colorScheme.onSurfaceVariant)
            Spacer(Modifier.height(12.dp))
            PairServerForm(state, state.serverUrl, controller::pair) {
                if (state.remoteLogoutPending) Text(stringResource(R.string.remote_logout_failed), color = MaterialTheme.colorScheme.error, modifier = Modifier.testTag("remote-logout-error"))
                if (state.privateClearPending || state.remoteLogoutPending) OutlinedButton(onClick = controller::logout,
                    enabled = !state.privateClearBusy && !state.pairing && !state.serverSwitchBusy,
                    modifier = Modifier.testTag("logout-cleanup-retry")) { Text(stringResource(R.string.logout_retry)) }
            }
        }
    }
}

@Composable internal fun ChatList(
    state: ScreenState, select: (String) -> Unit, more: () -> Unit, retry: () -> Unit,
    modifier: Modifier = Modifier, origin: String = state.serverUrl, openTask: ((String, String) -> Unit)? = null
) {
    val list = rememberLazyListState()
    var query by rememberSaveable { mutableStateOf("") }
    val sections = rememberChatSections(origin, query)
    val listDescription = semanticCount(R.plurals.semantic_chats, state.catalog?.let { it.priority.size + it.recent.size } ?: 0)
    val rows = remember(origin, state.catalog, query, state.selectedId, state.activityCurrent, state.activity?.threadId, state.activity?.phase) {
        groupChatRows(origin, state.catalog?.priority.orEmpty().map { displayChatSummary(state, it) },
            state.catalog?.recent.orEmpty().map { displayChatSummary(state, it) }, query)
    }
    LaunchedEffect(list, state.catalog?.nextCursor, query) {
        snapshotFlow { query.isBlank() && list.isScrollInProgress && (list.layoutInfo.visibleItemsInfo.lastOrNull()?.index ?: -1) >= list.layoutInfo.totalItemsCount - 2 }
            .distinctUntilChanged().filter { it }.collect { more() }
    }
    Box(modifier.fillMaxSize()) {
    LazyColumn(Modifier.fillMaxSize().testTag("chat-list").semantics { stateDescription = listDescription }, state = list, contentPadding = PaddingValues(vertical = 8.dp)) {
        item {
            TextField(query, { query = it }, placeholder = { Text(stringResource(R.string.ui_search_chats)) }, leadingIcon = { ChatIcon(ChatGlyph.Search, tint = MaterialTheme.colorScheme.onSurfaceVariant) }, singleLine = true,
                shape = RoundedCornerShape(28.dp), colors = TextFieldDefaults.colors(focusedIndicatorColor = Color.Transparent, unfocusedIndicatorColor = Color.Transparent, focusedContainerColor = MaterialTheme.colorScheme.surfaceContainer, unfocusedContainerColor = MaterialTheme.colorScheme.surfaceContainer), modifier = Modifier.fillMaxWidth().padding(horizontal = 16.dp, vertical = 4.dp).testTag("chat-search"))
        }
        if (query.isNotBlank()) item { Text(stringResource(R.string.ui_search_chats_note), style = MaterialTheme.typography.bodySmall, color = MaterialTheme.colorScheme.onSurfaceVariant, modifier = Modifier.padding(8.dp)) }
        if (state.catalog != null && !state.catalogCurrent) item { Text(if (state.listError != null || state.freshness == "Offline · saved view") stringResource(R.string.ui_chats_offline) else stringResource(R.string.ui_chats_checking), style = MaterialTheme.typography.labelMedium, color = MaterialTheme.colorScheme.onSurfaceVariant, modifier = Modifier.padding(8.dp)) }
        state.listError?.let { item { ErrorCard(it, retry) } }
        chatSections(sections, rows, openTask) { _, chat ->
            ChatRow(chat, chat.id == state.selectedId, select)
        }
        if (state.catalog?.nextCursor != null) item { TextButton(onClick = more, enabled = !state.listBusy, modifier = Modifier.fillMaxWidth().testTag("load-more-chats")) { Text(stringResource(R.string.ui_more_chats)) } }
        if (state.catalog != null && !state.catalog.refreshing && rows.priority.isEmpty() && rows.recent.isEmpty()) item { Text(if (query.isBlank()) stringResource(R.string.ui_chats_empty) else stringResource(R.string.ui_chats_no_matches), color = MaterialTheme.colorScheme.onSurfaceVariant, modifier = Modifier.padding(12.dp)) }
        if (state.catalog?.activityCoverage == "observed") item { Text(stringResource(R.string.ui_live_status_note), style = MaterialTheme.typography.bodySmall, color = MaterialTheme.colorScheme.onSurfaceVariant, modifier = Modifier.padding(8.dp)) }
    }
    if (state.catalog == null && state.listBusy) FloatingReadLoading(stringResource(R.string.ui_loading_chats), Modifier.align(Alignment.Center).testTag("chats-initial-loading"))
    }
}

@Composable internal fun SectionLabel(text: String, modifier: Modifier = Modifier) {
    Text(text, style = MaterialTheme.typography.labelMedium, color = MaterialTheme.colorScheme.onSurfaceVariant,
        modifier = modifier.padding(start = 10.dp, top = 12.dp, bottom = 8.dp))
}

@Composable fun ErrorCard(message: String, retry: () -> Unit, modifier: Modifier = Modifier, actionLabel: String = stringResource(R.string.ui_retry)) {
    Surface(modifier.fillMaxWidth(), color = MaterialTheme.colorScheme.errorContainer, shape = RoundedCornerShape(12.dp)) {
        Row(Modifier.padding(start = 12.dp, end = 4.dp, top = 4.dp, bottom = 4.dp), verticalAlignment = Alignment.CenterVertically) { Text(userErrorText(message), Modifier.weight(1f), style = MaterialTheme.typography.bodySmall, color = MaterialTheme.colorScheme.onErrorContainer); TextButton(onClick = retry) { Text(actionLabel) } }
    }
}
