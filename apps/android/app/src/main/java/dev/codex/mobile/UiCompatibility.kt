package dev.codex.mobile

import androidx.compose.runtime.Composable
import androidx.compose.ui.unit.Dp
import androidx.compose.ui.unit.dp

/** Existing source entry points remain available; shipped parents use the focused overloads. */
@Composable fun ChatComposer(state: ScreenState, controller: MobileController, onSend: () -> Unit = {}) =
    ChatComposer(state.composerUi(), controller.composerUiActions, onSend = onSend)

@Composable internal fun ChatQueue(state: ScreenState, controller: MobileController, maxListHeight: Dp = 220.dp, attached: Boolean = false) =
    ChatQueue(state.queueUi(), controller.queueUiActions, maxListHeight, attached)

@Composable internal fun ChatGoalDialog(state: ScreenState, controller: MobileController) =
    ChatGoalDialog(state.goalUi(), controller.goalUiActions)

@Composable internal fun ChatOptionsMenuItems(state: ScreenState, onStatus: () -> Unit,
    onNewChat: () -> Unit, onSubagents: () -> Unit, onRefresh: () -> Unit,
    onRename: () -> Unit = {}) =
    ChatOptionsMenuItems(state.chatMenuUi(), onStatus, onNewChat, onSubagents, onRefresh, onRename)

@Composable internal fun ChatActivityPanel(turnId: String, items: List<ActivityItem>, truncated: Boolean, state: ScreenState, controller: MobileController, current: Boolean = true) =
    ChatActivityPanel(turnId, items, truncated, state.activityUi(), controller.activityUiActions, current)

@Composable internal fun ActivityDetailBody(turnId: String, item: ActivityItem, state: ScreenState, controller: MobileController) =
    ActivityDetailBody(turnId, item, state.activityUi(), controller.activityUiActions)

@Composable internal fun ChatActivityProgress(state: ScreenState, retry: () -> Unit) = ChatActivityProgress(state.activityProgressUi(), retry)

@Composable internal fun HistoryQuestionCard(question: MessageQuestion, turnId: String, state: ScreenState, controller: MobileController) =
    HistoryQuestionCard(state.historyQuestionUi(turnId, question), turnId, controller.historyMessageUiActions)

@Composable internal fun MessageView(sourceMessage: Message, turnId: String, state: ScreenState, controller: MobileController, showCopy: Boolean = true) =
    MessageView(state.historyMessageUi(turnId, sourceMessage), turnId, controller.historyMessageUiActions, showCopy)

@Composable internal fun ConversationTimelineRow(row: ConversationRow, state: ScreenState, controller: MobileController,
    onAnchorGroup: (String) -> Unit = {}, onToggleWork: (String) -> Unit = {}) =
    ConversationTimelineRow(row, state.historyRowUi(row), controller.historyTimelineUiActions, onAnchorGroup, onToggleWork)

@Composable internal fun HistoryEarlier(state: ScreenState, controller: MobileController, onLoadEarlier: () -> Unit = { controller.loadEarlierHistory() }) =
    HistoryEarlier(state.historyPagingUi(), controller.historyPagingUiActions, onLoadEarlier = onLoadEarlier)

@Composable internal fun ConversationProblems(state: ScreenState, controller: MobileController, expandedWork: Set<String> = state.historyPosition.expandedWork.toSet()) =
    ConversationProblems(state.conversationProblemsUi(expandedWork), controller::retryConversationProblems)
