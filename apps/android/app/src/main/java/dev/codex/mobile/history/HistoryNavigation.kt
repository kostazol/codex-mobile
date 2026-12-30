package dev.codex.mobile

import androidx.activity.compose.BackHandler
import androidx.compose.foundation.interaction.collectIsDraggedAsState
import androidx.compose.foundation.lazy.LazyListState
import androidx.compose.foundation.lazy.rememberLazyListState
import androidx.compose.runtime.*
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.input.nestedscroll.NestedScrollConnection
import androidx.compose.ui.input.nestedscroll.NestedScrollSource
import androidx.compose.ui.platform.LocalResources
import androidx.compose.ui.unit.Velocity
import androidx.lifecycle.Lifecycle
import androidx.lifecycle.compose.LocalLifecycleOwner
import androidx.lifecycle.repeatOnLifecycle
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.CoroutineStart
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.flow.distinctUntilChanged
import kotlinx.coroutines.flow.filter
import kotlinx.coroutines.flow.filterNotNull
import kotlinx.coroutines.flow.first
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext
import kotlinx.coroutines.withTimeoutOrNull

internal enum class HistoryTool { Search, MyMessages }

internal class HistoryNavigation(
    val list: LazyListState, val earlierGesture: NestedScrollConnection,
    val followLatest: Boolean, val atLatest: Boolean, val awayFromLatest: Boolean,
    val seeking: Boolean, val error: String?, val noResult: Boolean,
    val findOpen: Boolean, val query: String, val searchTarget: LatestPromptTarget?,
    val lastSeek: HistorySeek, val disclosureTopSpace: Int,
    val revealLatest: (Boolean) -> Unit, val selectMessage: (MyMessageSelection) -> Unit,
    val seekText: (HistorySeekDirection, Boolean) -> Unit,
    val seekOwn: (HistorySeekDirection) -> Unit, val retry: () -> Unit,
    val cancel: () -> Unit, val closeTool: () -> Unit,
    val updateQuery: (String) -> Unit, val anchorDisclosure: (String) -> Unit,
    val saveExpandedWork: (List<String>) -> Unit, val loadEarlier: () -> Unit,
)

@Composable internal fun rememberHistoryNavigation(state: ScreenState, controller: MobileController,
    projection: HistoryProjection, outgoingCount: Int, newestOutgoingId: String?, newestTurn: String?, newerHidden: Boolean,
    savedUngrouped: Boolean, conversationVisible: Boolean, tool: HistoryTool?, closeTool: () -> Unit): HistoryNavigation {
    val chatId = state.selectedId
    val serverGeneration = state.serverSelectionGeneration
    val historyOwner = state.historyThreadOwner()
    fun currentReader() = controller.state.value.let { it.historyThreadOwner() == historyOwner && it.historyResetGeneration == state.historyResetGeneration }
    fun currentServer() = controller.state.value.serverSelectionGeneration == serverGeneration
    val history = state.history
    val rows = projection.newestFirst
    val visibleTurns = projection.slice.turns
    val latestProjection by rememberUpdatedState(projection)
    val latestOutgoingCount by rememberUpdatedState(outgoingCount)
    val restoredIndex = state.historyPosition.anchorKey?.let(projection::restoredIndex)
    val list = rememberLazyListState(
        initialFirstVisibleItemIndex = restoredIndex?.plus(outgoingCount) ?: if (savedUngrouped && !state.historyPosition.followLatest) state.historyPosition.index + outgoingCount else 0,
        initialFirstVisibleItemScrollOffset = if (restoredIndex != null || savedUngrouped) state.historyPosition.offset else 0,
    )
    var followLatest by remember(chatId) { mutableStateOf(state.historyPosition.followLatest) }
    var seekingPrompt by remember(chatId, serverGeneration) { mutableStateOf(false) }
    var promptError by remember(chatId, serverGeneration) { mutableStateOf<String?>(null) }
    var noPrompt by remember(chatId, serverGeneration) { mutableStateOf(false) }
    var promptAttempt by remember(chatId, serverGeneration) { mutableIntStateOf(0) }
    var promptJob by remember(chatId, serverGeneration) { mutableStateOf<Job?>(null) }
    val historyFindOpen = tool == HistoryTool.Search
    val messagesOpen = tool == HistoryTool.MyMessages
    var historyQuery by remember(chatId, serverGeneration) { mutableStateOf("") }
    var searchTarget by remember(chatId, serverGeneration) { mutableStateOf<LatestPromptTarget?>(null) }
    var ownTarget by remember(chatId, serverGeneration) { mutableStateOf<LatestPromptTarget?>(null) }
    var lastSeek by remember(chatId, serverGeneration) { mutableStateOf(HistorySeek()) }
    var followedKey by remember(chatId, serverGeneration) { mutableStateOf<String?>(null) }
    var latestJump by remember(chatId) { mutableStateOf<Job?>(null) }
    var latestJumpActive by remember(chatId) { mutableStateOf(false) }
    fun cancelPrompt() {
        promptAttempt++
        promptJob?.cancel(); promptJob = null; seekingPrompt = false
        promptError = null; noPrompt = false
        if (lastSeek.selection != null) lastSeek = HistorySeek()
    }
    fun saveReadingPosition(follow: Boolean, expanded: List<String>? = null) {
        if (chatId == null || !currentServer()) return
        val index = (list.firstVisibleItemIndex - latestOutgoingCount).coerceAtLeast(0)
        val offset = list.firstVisibleItemScrollOffset
        controller.rememberHistoryPosition(chatId, index, offset, follow,
            latestProjection.newestFirst.getOrNull(index)?.key.takeUnless { follow }, expanded)
    }
    fun readingMode(follow: Boolean) {
        followLatest = follow
        saveReadingPosition(follow)
    }
    val dragging by list.interactionSource.collectIsDraggedAsState()
    val currentDragging by rememberUpdatedState(dragging)
    var pagingDragRequested by remember(chatId) { mutableStateOf(false) }
    var pagingHasDrag by remember(chatId) { mutableStateOf(false) }
    LaunchedEffect(dragging) {
        if (dragging) {
            cancelPrompt()
            ownTarget = null
            latestJump?.cancel()
            pagingDragRequested = false; pagingHasDrag = true
        }
    }
    fun dismissTool() {
        cancelPrompt()
        searchTarget = null
        closeTool()
    }
    LaunchedEffect(conversationVisible, tool) {
        if (!conversationVisible) { dismissTool(); ownTarget = null; return@LaunchedEffect }
        cancelPrompt()
        if (!historyFindOpen) searchTarget = null
        if (messagesOpen) {
            latestJump?.cancel()
            followedKey = rows.firstOrNull()?.key.takeIf { followLatest }
            if (followedKey != null) readingMode(false)
        } else {
            if (followedKey != null && followedKey == rows.firstOrNull()?.key && !newerHidden &&
                list.firstVisibleItemIndex == 0 && list.firstVisibleItemScrollOffset == 0) readingMode(true)
            followedKey = null
        }
    }
    BackHandler(historyFindOpen && conversationVisible) { dismissTool() }
    fun loadFromGesture() {
        if (!pagingDragRequested && currentServer() && !seekingPrompt && !latestJumpActive) { pagingDragRequested = true; readingMode(false); controller.loadEarlierHistory(explicit = false) }
    }
    val earlierGesture = remember(list, controller) { object : NestedScrollConnection {
        override fun onPostScroll(consumed: Offset, available: Offset, source: NestedScrollSource): Offset {
            if (source == NestedScrollSource.UserInput && currentDragging && available.y > 0f && !list.canScrollForward) loadFromGesture()
            return Offset.Zero
        }
        override suspend fun onPostFling(consumed: Velocity, available: Velocity): Velocity {
            if (pagingHasDrag && available.y > 0f && !list.canScrollForward) loadFromGesture()
            pagingHasDrag = false
            return Velocity.Zero
        }
    } }
    val scope = rememberCoroutineScope()
    var disclosureTopSpace by remember(chatId) { mutableIntStateOf(0) }
    var disclosureAnchor by remember(chatId) { mutableStateOf<Pair<String, Int>?>(null) }
    fun revealLatest(animate: Boolean = true) {
        cancelPrompt()
        ownTarget = null
        latestJump?.cancel()
        readingMode(true)
        controller.revealLatestHistory()
        disclosureAnchor = null
        disclosureTopSpace = 0
        val target = newestTurn?.takeIf { state.timelines[it]?.let { window -> window.newerAvailable || window.page == null } != false }
            ?: visibleTurns.lastOrNull { state.timelines[it.id]?.newerAvailable == true }?.id
        target?.let(controller::reloadTimeline)
        latestJumpActive = true
        val job = scope.launch(start = CoroutineStart.LAZY) {
            try { if (animate) list.animateScrollToItem(0) else list.scrollToItem(0) }
            finally {
                if (latestJump == kotlin.coroutines.coroutineContext[Job]) {
                    latestJump = null; latestJumpActive = false
                }
            }
        }
        latestJump = job; job.start()
    }
    val promptResources = LocalResources.current
    fun seekHistory(request: HistorySeek) {
        if (chatId == null || !currentReader() || seekingPrompt) return
        latestJump?.cancel()
        val attempt = ++promptAttempt
        lastSeek = request
        seekingPrompt = true; promptError = null; noPrompt = false
        val job = scope.launch(start = CoroutineStart.LAZY) {
            try {
                val localResult = if (request.query == null) visibleHistorySearch(state, projection, request)
                    else withContext(Dispatchers.Default) { visibleHistorySearch(state, projection, request) }
                if (promptAttempt != attempt || !currentReader()) return@launch
                val target = if (localResult != null) localResult.target else controller.seekHistoryTarget(historyOwner, request)
                if (promptAttempt != attempt || !currentReader()) return@launch
                if (target == null) { noPrompt = true; return@launch }
                followLatest = false
                disclosureAnchor = null; disclosureTopSpace = 0
                controller.rememberHistoryPosition(chatId, 0, 0, false, target.key)
                // The IME and the find panel can resize the viewport in the same
                // frame as a page change. Let LazyColumn measure on its next pass.
                withTimeoutOrNull(5000) {
                    val index = snapshotFlow { latestProjection.indexOf(target.key) }.filterNotNull().first()
                    if (promptAttempt != attempt || !currentReader()) throw CancellationException("History owner changed.")
                    list.requestScrollToItem(index + latestOutgoingCount)
                    snapshotFlow { list.layoutInfo }.first { layout ->
                        layout.visibleItemsInfo.any { item ->
                            item.key == target.key && item.size > 0 &&
                                item.offset < layout.viewportEndOffset - layout.afterContentPadding &&
                                item.offset + item.size > layout.viewportStartOffset + layout.beforeContentPadding
                        }
                    }
                } ?: throw IllegalStateException(promptResources.getString(R.string.history_prompt_unavailable))
                if (promptAttempt != attempt || !currentReader()) return@launch
                saveReadingPosition(false)
                ownTarget = target
                if (request.query != null) searchTarget = target
                if (request.selection != null) {
                    followedKey = null
                    lastSeek = HistorySeek()
                    closeTool()
                }
            } catch (cancelled: CancellationException) {
                throw cancelled
            } catch (failure: Exception) {
                if (promptAttempt == attempt) {
                    val code = (failure as? ApiFailure)?.code
                    val resource = when (code) {
                        "latest_prompt_limit", "latest_prompt_window_full" -> R.string.history_prompt_limit
                        "latest_prompt_timeout" -> R.string.history_prompt_timeout
                        "latest_prompt_changed", "group_changed" -> R.string.history_prompt_changed
                        "latest_prompt_incomplete", "latest_prompt_invalid_cursor" -> R.string.history_prompt_incomplete
                        else -> R.string.history_search_unavailable
                    }
                    promptError = promptResources.getString(resource)
                }
            } finally {
                if (promptAttempt == attempt) { seekingPrompt = false; promptJob = null }
            }
        }
        promptJob = job; job.start()
    }
    fun seekText(direction: HistorySeekDirection, restart: Boolean = false) {
        val query = historyQuery.trim().takeIf { it.isNotEmpty() } ?: return
        if (restart) searchTarget = null
        seekHistory(HistorySeek(query, direction, searchTarget?.key))
    }
    fun seekOwn(direction: HistorySeekDirection) {
        // A gesture may place the viewport on a group or a nested event. Use
        // the nearest root boundary rather than a key hidden inside its body.
        val index = (list.firstVisibleItemIndex - outgoingCount).coerceAtLeast(0)
        val viewportAnchor = if (followLatest) null else projection.nearestRootAnchor(index)
        seekHistory(HistorySeek(direction = direction, anchorKey = ownTarget?.key ?: viewportAnchor))
    }
    fun anchorDisclosure(key: String) {
        cancelPrompt()
        ownTarget = null
        val layout = list.layoutInfo
        // A short, bottom-aligned conversation has unused space above it. Keep
        // that space as scrollable padding when a disclosure starts growing;
        // otherwise reaching the oldest-item boundary forces its header upward.
        if (!list.canScrollForward) {
            val end = layout.visibleItemsInfo.maxOfOrNull { it.offset + it.size } ?: 0
            disclosureTopSpace += (layout.viewportEndOffset - layout.afterContentPadding - end).coerceAtLeast(0)
        }
        followLatest = false
        disclosureAnchor = layout.visibleItemsInfo.find { it.key == key }?.let { key to it.offset }
    }
    LaunchedEffect(dragging) { if (dragging) disclosureAnchor = null }
    val latestFollowLatest by rememberUpdatedState(followLatest)
    val savedFollowLatest by rememberUpdatedState(state.historyPosition.followLatest)
    LaunchedEffect(projection, disclosureAnchor) {
        disclosureAnchor?.let { (key, offset) ->
            val target = projection.indexOf(key)
            if (target != null) list.requestScrollToItem(target + outgoingCount, -offset)
            val row = target?.let(rows::getOrNull)
            val group = row?.remoteGroup
            val loading = group != null && row.expanded && state.historyGroups[group.id]?.let { it.page == null && it.error == null } != false
            if (!loading) disclosureAnchor = null
        }
    }
    DisposableEffect(chatId, list, serverGeneration) {
        onDispose { promptJob?.cancel(); saveReadingPosition(latestFollowLatest) }
    }
    LaunchedEffect(list, chatId) {
        var wasScrolling = false
        snapshotFlow { Triple(list.isScrollInProgress, list.firstVisibleItemIndex, list.firstVisibleItemScrollOffset) to (seekingPrompt || latestJumpActive) }
            .distinctUntilChanged().collect { (position, navigating) ->
                if (navigating) { wasScrolling = false; return@collect }
                val (scrolling, index, offset) = position
                // Stable item keys may move the index when a new turn arrives. Only an
                // actual scroll changes whether the reader wants to follow the tail.
                if (scrolling || wasScrolling) followLatest = index == 0 && offset == 0
                if (scrolling && !followLatest && savedFollowLatest) readingMode(false)
                wasScrolling = scrolling
                if (!scrolling) saveReadingPosition(followLatest)
            }
    }
    LaunchedEffect(state.selectedId, history?.turns?.lastOrNull(), state.activity?.revision, rows.firstOrNull(), newestOutgoingId) {
        if (followLatest && !messagesOpen && !seekingPrompt && !latestJumpActive && !list.isScrollInProgress) list.scrollToItem(0)
    }
    LaunchedEffect(list, state.selectedId) {
        snapshotFlow { currentDragging && !pagingDragRequested && !list.canScrollForward }
            .distinctUntilChanged().filter { it }.collect { loadFromGesture() }
    }
    val atLatest by remember(list) { derivedStateOf { list.firstVisibleItemIndex == 0 && list.firstVisibleItemScrollOffset == 0 } }
    val lifecycle = LocalLifecycleOwner.current.lifecycle
    val latestRow = projection.latestResultRow
    val canAcknowledgeResult = conversationVisible && !messagesOpen && !state.isSubagent && !state.retainedHistory &&
        state.freshness == "Up to date" && !newerHidden && latestRow != null && latestRow.turn.status == "completed" &&
        latestRow.turn.id == history?.turns?.lastOrNull()?.id && !latestRow.cachedSnapshot
    LaunchedEffect(lifecycle, controller, historyOwner, history, latestRow?.key, canAcknowledgeResult) {
        if (canAcknowledgeResult && history != null && latestRow != null) {
            // The chat stays mounted under the drawer/settings. Only a resumed
            // conversation with its newest result laid out may acknowledge it.
            lifecycle.repeatOnLifecycle(Lifecycle.State.RESUMED) {
                snapshotFlow {
                    val layout = list.layoutInfo
                    atLatest && layout.visibleItemsInfo.any { item ->
                        item.key == latestRow.key && item.size > 0 &&
                            item.offset < layout.viewportEndOffset && item.offset + item.size > layout.viewportStartOffset
                    }
                }.filter { it }.collect { controller.historyViewed(historyOwner, history, latestRow.turn.id) }
            }
        }
    }
    val awayFromLatest by remember(list) { derivedStateOf { list.firstVisibleItemIndex > 0 || list.firstVisibleItemScrollOffset > 250 } }
    return HistoryNavigation(list, earlierGesture, followLatest, atLatest, awayFromLatest, seekingPrompt, promptError, noPrompt,
        historyFindOpen, historyQuery, searchTarget, lastSeek, disclosureTopSpace, ::revealLatest,
        { seekHistory(HistorySeek(selection = it)) }, ::seekText, ::seekOwn,
        { seekHistory(lastSeek) }, ::cancelPrompt, ::dismissTool,
        { value -> if (value != historyQuery) { cancelPrompt(); historyQuery = value; searchTarget = null } },
        ::anchorDisclosure, { saveReadingPosition(followLatest, it) },
        { if (currentServer()) { cancelPrompt(); ownTarget = null; readingMode(false); controller.loadEarlierHistory() } })
}
