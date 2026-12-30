package dev.codex.mobile

import androidx.compose.animation.core.tween
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.rotate
import androidx.compose.ui.input.nestedscroll.nestedScroll
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.semantics.stateDescription
import androidx.compose.ui.unit.Dp
import androidx.compose.ui.unit.dp
import androidx.lifecycle.compose.collectAsStateWithLifecycle

@Composable internal fun HistoryScreen(state: ScreenState, controller: MobileController, headerInset: Dp,
    predictionsVisible: Boolean = true, conversationVisible: Boolean = true) {
    val chatId = state.selectedId
    var expandedWork by rememberSaveable(chatId) { mutableStateOf(state.historyPosition.expandedWork) }
    val projection = rememberHistoryProjection(state, expandedWork.toSet())
    val rowPresentation = rememberHistoryRowPresentation(state, projection.source)
    val conversationProblems = rememberConversationProblemsUi(state, projection)
    val paging = remember(projection, state.historyBusy, state.olderBusy, state.historyError, state.olderError) {
        state.historyPagingUi(projection.slice)
    }
    val savedUngrouped = projection.savedUngrouped
    val savedActivity = state.savedHistoryActivity().takeIf { savedUngrouped }
    val rows = projection.newestFirst
    val outgoingByOwner by controller.outgoingMessages.state.collectAsStateWithLifecycle()
    val outgoingOwner = state.outgoingOwner()
    val outgoing = outgoingOwner?.let { outgoingByOwner[it] }.orEmpty()
    val queue = state.queue?.takeIf { it.threadId == chatId }
    val matches = remember(outgoing, projection, queue) { outgoingMatches(outgoing, projection.rows, queue) }
    val unmatchedOutgoing = outgoing.filterNot { it.operationId in matches }
    val visibleOutgoing = unmatchedOutgoing.filterNot { it.inQueue }.asReversed()
    val queueOutgoing = unmatchedOutgoing.filter { it.inQueue }
    LaunchedEffect(outgoingOwner, outgoing, matches) {
        if (outgoingOwner != null) controller.outgoingMessages.retire(outgoingOwner, matches)
    }
    val history = state.history
    val newestTurn = state.activity?.takeIf { it.threadId == chatId }?.turnId ?: history?.turns?.lastOrNull()?.id
    val visibleTurns = projection.slice.turns
    val newerHidden = state.historyNewerAvailable || !savedUngrouped && ((newestTurn != null && visibleTurns.lastOrNull()?.id != newestTurn) ||
        projection.hasNewerRoot)
    val composer = state.composerUi(predictionsVisible).let { ui ->
        val request = state.pendingCommand?.message
        ui.copy(queueUi = ui.queueUi.copy(outgoing = queueOutgoing),
            draft = if (request == null) ui.draft else ui.draft.takeUnless { it == request.text }.orEmpty(),
            attachments = if (request == null) ui.attachments else ui.attachments.filterNot { it.id in request.attachmentIds })
    }
    val composerActions = controller.composerUiActions
    val navigation = rememberHistoryNavigation(state, controller, projection, visibleOutgoing.size,
        visibleOutgoing.firstOrNull()?.operationId, newestTurn, newerHidden, savedUngrouped, conversationVisible)
    val density = LocalDensity.current
    val showPrediction = navigation.followLatest && navigation.atLatest && !newerHidden && unmatchedOutgoing.isEmpty()
    val historyDescription = listOf(semanticCount(R.plurals.semantic_turns, history?.turns?.size ?: 0), historyFreshnessDescription(state.freshness)).joinToString("; ")
    BoxWithConstraints(Modifier.fillMaxSize().imePadding()) {
    CompositionLocalProvider(LocalConversationRecovery provides true) {
    val footerHeight = (maxHeight - headerInset).coerceAtLeast(0.dp)
    Column(Modifier.fillMaxSize()) {
        Box(Modifier.weight(1f).fillMaxWidth()) {
            if (history == null && !state.historyBusy && visibleOutgoing.isEmpty() && state.historyError == null) Text(stringResource(R.string.ui_no_messages), Modifier.align(Alignment.Center), color = MaterialTheme.colorScheme.onSurfaceVariant)
            else LazyColumn(Modifier.fillMaxSize().nestedScroll(navigation.earlierGesture).testTag("history-list").semantics { stateDescription = historyDescription }, state = navigation.list, reverseLayout = true, contentPadding = PaddingValues(start = 16.dp, end = 16.dp, top = headerInset + 12.dp + with(density) { navigation.disclosureTopSpace.toDp() }, bottom = 16.dp), verticalArrangement = Arrangement.spacedBy(if (savedUngrouped && projection.serverProjectedTurnIds.isEmpty()) 24.dp else 8.dp, Alignment.Bottom)) {
                items(visibleOutgoing, key = { "outgoing-${it.operationId}" }) { message -> OutgoingMessageCard(message) }
                items(rows, key = { it.key }) { row ->
                    val ui = remember(row, rowPresentation) { rowPresentation.row(row) }
                    Box(Modifier.animateItem(fadeInSpec = tween(160), placementSpec = null, fadeOutSpec = null).then(
                    if (navigation.findOpen && navigation.searchTarget?.key == row.key) Modifier.border(2.dp, MaterialTheme.colorScheme.primary, RoundedCornerShape(10.dp)).testTag("history-search-match") else Modifier
                )) { ConversationTimelineRow(row, ui, controller.historyTimelineUiActions, onAnchorGroup = { key ->
                    navigation.anchorDisclosure(key)
                }) { key ->
                    navigation.anchorDisclosure(key)
                    expandedWork = if (key in expandedWork) expandedWork - key else (expandedWork + key).takeLast(20)
                    // The reverse list normally preserves its bottommost visible
                    // item. Keep the tapped disclosure in place instead, so the
                    // revealed source events grow below it without moving the reader.
                    navigation.saveExpandedWork(expandedWork)
                } } }
                if (history != null) item(key = "history-earlier-boundary") {
                    HistoryEarlier(paging, controller.historyPagingUiActions,
                        onLoadLatest = { navigation.revealLatest(true) }, onLoadEarlier = navigation.loadEarlier)
                }
            }
            if (history == null && state.historyBusy) Box(Modifier.align(Alignment.TopCenter).padding(top = headerInset + 10.dp)) {
                FloatingReadLoading(stringResource(R.string.history_initial_loading), Modifier.testTag("history-initial-loading"))
            }
            if (navigation.awayFromLatest || newerHidden) Surface(shape = CircleShape, color = MaterialTheme.colorScheme.surfaceContainerHigh, shadowElevation = 4.dp, modifier = Modifier.align(Alignment.BottomCenter).padding(bottom = 10.dp)) {
                IconButton(onClick = { navigation.revealLatest(true) }, modifier = Modifier.testTag("scroll-to-latest")) { ChatIcon(ChatGlyph.ChevronDown, stringResource(R.string.ui_scroll_latest)) }
            }
            if (history != null && !navigation.findOpen) Surface(shape = CircleShape, color = MaterialTheme.colorScheme.surfaceContainerHigh, shadowElevation = 4.dp,
                modifier = Modifier.align(Alignment.BottomStart).padding(start = 16.dp, bottom = 10.dp)) {
                IconButton(onClick = navigation.openFind, modifier = Modifier.testTag("history-search-open")) {
                    ChatIcon(ChatGlyph.Search, stringResource(R.string.history_search_open))
                }
            }
            if (history != null && history.turns.isNotEmpty()) Column(Modifier.align(Alignment.BottomEnd).padding(end = 16.dp, bottom = 10.dp), horizontalAlignment = Alignment.End) {
                if (!navigation.panelSeek && (navigation.error != null || navigation.noResult)) Surface(shape = RoundedCornerShape(14.dp), color = MaterialTheme.colorScheme.surfaceContainerHigh,
                    modifier = Modifier.widthIn(max = 260.dp).padding(bottom = 4.dp).testTag("last-prompt-status")) {
                    Column(Modifier.padding(10.dp)) {
                        Text(navigation.error?.let { userErrorText(it) } ?: stringResource(R.string.history_prompt_none), style = MaterialTheme.typography.bodySmall)
                        if (navigation.error != null) TextButton(onClick = navigation.seekPrompt, modifier = Modifier.testTag("last-prompt-retry")) { Text(stringResource(R.string.ui_retry)) }
                    }
                }
                if (navigation.seeking && !navigation.panelSeek) Text(stringResource(R.string.history_prompt_loading), style = MaterialTheme.typography.labelSmall,
                    modifier = Modifier.testTag("last-prompt-loading").background(MaterialTheme.colorScheme.surfaceContainerHigh, RoundedCornerShape(8.dp)).padding(8.dp))
                Surface(shape = CircleShape, color = MaterialTheme.colorScheme.surfaceContainerHigh, shadowElevation = 4.dp) {
                    IconButton(enabled = !navigation.seeking || !navigation.panelSeek, onClick = navigation.toggleLastPrompt, modifier = Modifier.testTag("scroll-to-last-prompt")) {
                        if (navigation.seeking && !navigation.panelSeek) Box(Modifier.size(24.dp), contentAlignment = Alignment.Center) {
                            CircularProgressIndicator(Modifier.fillMaxSize(), strokeWidth = 1.5.dp)
                            ChatIcon(ChatGlyph.Close, stringResource(R.string.history_prompt_cancel), Modifier.size(13.dp))
                        }
                        else ChatIcon(ChatGlyph.ChevronDown, stringResource(R.string.history_prompt_jump), Modifier.rotate(180f))
                    }
                }
            }
        }
        if (navigation.findOpen) HistoryFindPanel(navigation.query, onQuery = navigation.updateQuery,
            hasMatch = navigation.searchTarget != null, busy = navigation.seeking && navigation.panelSeek, available = !navigation.seeking,
            error = navigation.error.takeIf { navigation.panelSeek }, noResult = navigation.noResult && navigation.panelSeek, lastSeek = navigation.lastSeek,
            onFind = { navigation.seekText(HistorySeekDirection.Older, true) }, onOlderMatch = { navigation.seekText(HistorySeekDirection.Older, false) },
            onNewerMatch = { navigation.seekText(HistorySeekDirection.Newer, false) }, onOlderRequest = { navigation.seekOwn(HistorySeekDirection.Older) },
            onNewerRequest = { navigation.seekOwn(HistorySeekDirection.Newer) }, onRetry = navigation.retry, onCancel = navigation.cancel,
            onClose = navigation.closeFind)
        Box(Modifier.heightIn(max = footerHeight)) {
            Column {
                // Measure the editor first. Supporting controls share the remaining
                // viewport below the floating header, including with the IME open.
                Column(Modifier.weight(1f, fill = false).verticalScroll(rememberScrollState()).testTag("conversation-support")) {
                    val activity = state.activityProgressUi()
                    val showPredictionStatus = (composer.predictionBusy || (showPrediction && composer.predictionUnavailable)) &&
                        activity.failure == null && activity.phase != "running" && activity.phase != "waiting"
                    if (showPredictionStatus) ComposerPredictionFeedback(busy = composer.predictionBusy)
                    else ChatActivityProgress(activity, controller::refreshActivity, controller::retryTurn)
                    if (savedActivity != null && savedActivity.turnId !in projection.serverProjectedTurnIds)
                        LiveSubagents(state.subagentsUi(), controller.subagentsUiActions)
                    if (!state.isSubagent) {
                        ChatQuestions(state.questionsUi(), controller.questionsUiActions)
                    }
                }
                ConversationProblems(conversationProblems, controller::retryConversationProblems)
                state.messageEdit?.takeUnless { it.visible }?.let { edit ->
                    TextButton(onClick = { controller.resumeMessageEdit(edit.contextId) }, modifier = Modifier.testTag("edit-message-resume")) {
                        Text(stringResource(R.string.edit_message_resume))
                    }
                }
                if (state.isSubagent) SubagentReadOnlyNotice()
                else ChatComposer(
                    composer, composerActions,
                    showPrediction = showPrediction,
                    onPredictionRequest = { navigation.revealLatest(true) },
                    onSend = { navigation.revealLatest(false) },
                )
            }
        }
    }
    }
    }
}
