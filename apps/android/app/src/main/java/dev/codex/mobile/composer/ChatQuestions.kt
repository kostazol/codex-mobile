package dev.codex.mobile

import androidx.compose.ui.res.stringResource

import androidx.compose.foundation.BorderStroke
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.relocation.BringIntoViewRequester
import androidx.compose.foundation.relocation.bringIntoViewRequester
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.selection.selectable
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.alpha
import androidx.compose.ui.focus.onFocusChanged
import androidx.compose.ui.layout.onSizeChanged
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.platform.LocalSoftwareKeyboardController
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.semantics.clearAndSetSemantics
import androidx.compose.ui.semantics.stateDescription
import androidx.compose.ui.unit.dp
import androidx.compose.ui.window.Dialog
import androidx.compose.ui.window.DialogProperties

private val Question.isCommandApproval: Boolean
    get() = choicesOnly && id.startsWith("native-command-approval:")

/** Only source-supplied questions are offered; dismissing never submits an answer. */
@Composable internal fun ChatQuestions(state: QuestionsUiState, controller: QuestionsUiActions) {
    val keyboard = LocalSoftwareKeyboardController.current
    val page = state.page
    val pending = page?.questions.orEmpty().filter {
        it.answer == null && (it.isCommandApproval || it.id !in state.skippedQuestionIds)
    }
    val firstPrompt = pending.firstOrNull { it.isCommandApproval } ?: pending.firstOrNull()
    val activeId = state.requestedQuestionId
    var reviewDelivery by rememberSaveable(state.selectedId) { mutableStateOf(false) }
    LaunchedEffect(activeId) { if (activeId != null) keyboard?.hide() }
    LaunchedEffect(pending.isEmpty()) { if (pending.isEmpty()) controller.closeQuestion() }
    val locked = state.answering || state.pendingAnswer || state.answerUncertain
    val answerAvailable = state.canAnswer && !locked
    val readError = state.questionsError.takeUnless { LocalConversationRecovery.current }
    val waitingForApproval = state.questionsCurrent && page?.pendingNativeApproval == true && pending.isEmpty()
    if (pending.isEmpty() && !waitingForApproval && readError == null && state.answerError == null && !state.pendingAnswer) return

    val description = listOf(semanticCount(R.plurals.semantic_unanswered, pending.size), observedDescription(state.questionsCurrent)).joinToString("; ")
    Column(Modifier.fillMaxWidth().padding(horizontal = 16.dp, vertical = 8.dp), verticalArrangement = Arrangement.spacedBy(8.dp)) {
        if (firstPrompt != null) TextButton(onClick = { keyboard?.hide(); controller.openHistoryQuestion(firstPrompt.id, firstPrompt.turnId) }, enabled = state.recordedDictation == null, contentPadding = PaddingValues(horizontal = 0.dp), modifier = Modifier.heightIn(min = 48.dp).testTag("answer-question").semantics { stateDescription = description }) {
            Text(stringResource(when {
                firstPrompt.isCommandApproval -> R.string.ui_review_command_approval
                !answerAvailable -> R.string.history_question_view
                pending.size == 1 -> R.string.ui_answer_question
                else -> R.string.ui_answer_questions
            }), style = MaterialTheme.typography.bodyLarge)
        }
        if (waitingForApproval) Text(stringResource(R.string.ui_waiting_for_approval),
            style = MaterialTheme.typography.bodyMedium, color = MaterialTheme.colorScheme.onSurfaceVariant,
            modifier = Modifier.testTag("waiting-for-approval"))
        readError?.let { message ->
            Row(Modifier.fillMaxWidth(), verticalAlignment = Alignment.CenterVertically) {
                Text(userErrorText(message), modifier = Modifier.weight(1f), style = MaterialTheme.typography.bodySmall, color = MaterialTheme.colorScheme.onSurfaceVariant)
                TextButton(onClick = controller::refreshQuestions, modifier = Modifier.testTag("questions-retry")) { Text(stringResource(R.string.ui_retry)) }
            }
        }
        if (pending.isNotEmpty() && !state.questionsCurrent && state.questionsError == null) Text(stringResource(R.string.ui_saved_question), style = MaterialTheme.typography.bodySmall, color = MaterialTheme.colorScheme.onSurfaceVariant)
        state.answerError?.let { Text(userErrorText(it), style = MaterialTheme.typography.bodySmall, color = MaterialTheme.colorScheme.error) }
        when {
            state.answerUncertain -> TextButton(onClick = { reviewDelivery = true }, modifier = Modifier.testTag("answer-reviewed")) { Text(stringResource(R.string.ui_answer_reviewed)) }
            state.pendingAnswer && !state.answering -> TextButton(onClick = controller::retryAnswer, modifier = Modifier.testTag("answer-retry")) { Text(stringResource(R.string.ui_retry_answer)) }
        }
        if (page?.truncated == true) Text(stringResource(R.string.ui_questions_limited), style = MaterialTheme.typography.bodySmall, color = MaterialTheme.colorScheme.onSurfaceVariant)
    }

    val question = if (activeId != null) pending.find { it.id == activeId } ?: pending.firstOrNull() else null
    if (question != null) {
        val index = pending.indexOf(question)
        val draft = state.questionDrafts[question.id].orEmpty()
        val selected = if (question.choicesOnly) draft.takeIf { it in question.options }
            else question.options.sortedByDescending { it.length }.find { draft == it || draft.startsWith("$it\n\n") }
        val freeform = if (selected != null) draft.removePrefix(selected).removePrefix("\n\n") else draft
        val submitted = if (question.choicesOnly) selected else draft.takeIf(String::isNotBlank)
        val recording = state.recordedDictation?.takeIf { it.target == DictationTarget(state.selectedId.orEmpty(), question.id, question.turnId) }
        val replacingEditor = recording != null && recording.phase != "error"
        val canAnswer = answerAvailable && state.recordedDictation == null
        val canEditAnswer = answerAvailable && (state.recordedDictation == null || recording?.canEditDraft == true)
        val dictation = rememberRecordedDictationActions(state.dictation, controller.dictationUiActions, canAnswer && !question.choicesOnly, question.id, question.turnId)
        val close = { dictation.cancel(); controller.closeQuestion() }
        fun value(option: String?, text: String) = listOfNotNull(option, text.takeIf(String::isNotBlank)).joinToString("\n\n")
        Dialog(onDismissRequest = close, properties = DialogProperties(usePlatformDefaultWidth = false)) {
            BoxWithConstraints(Modifier.fillMaxSize().padding(16.dp), contentAlignment = Alignment.Center) {
                Surface(shape = RoundedCornerShape(18.dp), color = MaterialTheme.colorScheme.surfaceContainerLow, border = BorderStroke(1.dp, MaterialTheme.colorScheme.outlineVariant), modifier = Modifier.widthIn(max = 560.dp).fillMaxWidth().heightIn(max = maxHeight).testTag("question-dialog")) {
                    Column(Modifier.verticalScroll(rememberScrollState()).padding(16.dp), verticalArrangement = Arrangement.spacedBy(12.dp)) {
                        Row(Modifier.fillMaxWidth(), verticalAlignment = Alignment.CenterVertically) {
                            val title = if (question.isCommandApproval) stringResource(R.string.ui_command_approval)
                                else stringResource(R.string.ui_question_position, index + 1, pending.size)
                            Text(title, style = MaterialTheme.typography.titleMedium, modifier = Modifier.weight(1f))
                            IconButton(onClick = close, modifier = Modifier.size(48.dp).testTag("question-close")) {
                                ChatIcon(ChatGlyph.Close, stringResource(if (question.isCommandApproval) R.string.ui_close_command_approval else R.string.ui_close_question))
                            }
                        }
                        Text(question.question, style = MaterialTheme.typography.bodyLarge, modifier = Modifier.testTag("question-prompt"))
                        question.options.forEachIndexed { optionIndex, option ->
                            Row(Modifier.fillMaxWidth().selectable(selected = selected == option, enabled = canAnswer, role = Role.RadioButton) {
                                controller.questionDraft(question.id, if (question.choicesOnly) option else value(option, freeform))
                            }.heightIn(min = 48.dp).testTag("question-option-$optionIndex"), verticalAlignment = Alignment.CenterVertically) {
                                RadioButton(selected = selected == option, onClick = null, enabled = canAnswer)
                                val label = if (question.isCommandApproval) when (option) {
                                    "Allow once" -> stringResource(R.string.ui_approval_allow_once)
                                    "Decline" -> stringResource(R.string.ui_approval_decline)
                                    "Cancel turn" -> stringResource(R.string.ui_approval_cancel_turn)
                                    else -> option
                                } else option
                                Text(label, style = MaterialTheme.typography.bodyLarge, modifier = Modifier.weight(1f).padding(start = 4.dp))
                            }
                        }
                        // Keep capture in the editor's slot. Removing a separate
                        // recording row moved Send/Skip under the former Stop hit area.
                        if (!question.choicesOnly) {
                            val answerRequester = remember { BringIntoViewRequester() }
                            var answerFocused by remember { mutableStateOf(false) }
                            var answerHeight by remember { mutableIntStateOf(0) }
                            // Focus relocation alone does not account for new lines
                            // increasing the field's height while the IME is open.
                            LaunchedEffect(state.selectedId, question.turnId, question.id,
                                answerFocused, answerHeight, canEditAnswer, replacingEditor) {
                                if (answerFocused && answerHeight > 0 && canEditAnswer && !replacingEditor) {
                                    answerRequester.bringIntoView()
                                }
                            }
                            Box(Modifier.fillMaxWidth(), contentAlignment = Alignment.Center) {
                                OutlinedTextField(value = freeform, onValueChange = { controller.questionDraft(question.id, value(selected, it)) }, enabled = canEditAnswer, placeholder = { Text(stringResource(R.string.ui_answer)) }, minLines = 1, maxLines = 4, shape = RoundedCornerShape(4.dp),
                                    trailingIcon = { IconButton(onClick = { keyboard?.hide(); dictation.start() }, enabled = canAnswer, modifier = Modifier.size(48.dp).testTag("question-voice")) { ChatIcon(ChatGlyph.Mic, stringResource(R.string.ui_dictate_answer)) } },
                                    modifier = Modifier.fillMaxWidth()
                                        .bringIntoViewRequester(answerRequester)
                                        .onFocusChanged { answerFocused = it.isFocused }
                                        .onSizeChanged { answerHeight = it.height }
                                        .then(if (replacingEditor) Modifier.alpha(0f).clearAndSetSemantics {} else Modifier.testTag("question-answer-input")))
                                if (replacingEditor) RecordedDictationControls(recording!!, controller.dictationUiActions, prefix = "question-voice")
                            }
                            if (recording?.phase == "error") RecordedDictationControls(recording, controller.dictationUiActions, prefix = "question-voice")
                        }
                        val availabilityNote = when {
                            !state.questionsCurrent -> stringResource(R.string.ui_question_saved_note)
                            page?.canAnswer == false -> when (val reason = page.unavailableReason) {
                                "Answer this question in Codex Desktop.",
                                "Open this chat in Codex Desktop before answering.",
                                "Some source questions exceed the mobile limits. Answer them in Codex Desktop." ->
                                    stringResource(R.string.ui_question_answer_on_desktop)
                                else -> reason?.let { userErrorText(it) }
                            }
                            else -> null
                        }
                        availabilityNote?.let { Text(it, style = MaterialTheme.typography.bodySmall, color = MaterialTheme.colorScheme.onSurfaceVariant) }
                        state.questionsError?.let { Text(userErrorText(it), style = MaterialTheme.typography.bodySmall, color = MaterialTheme.colorScheme.error) }
                        if (!state.questionsCurrent || state.questionsError != null) TextButton(onClick = controller::refreshQuestions, enabled = !state.questionsBusy && !state.answering, modifier = Modifier.testTag("question-modal-refresh")) { Text(if (state.questionsBusy) stringResource(R.string.ui_refreshing) else stringResource(R.string.ui_refresh_questions)) }
                        state.answerError?.let { Text(userErrorText(it), style = MaterialTheme.typography.bodySmall, color = MaterialTheme.colorScheme.error) }
                        Row(Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.End, verticalAlignment = Alignment.CenterVertically) {
                            if (!question.isCommandApproval) {
                                TextButton(onClick = {
                                    if (controller.skipQuestion(question.id)) {
                                        val next = pending.getOrNull(index + 1)
                                        if (next == null) controller.closeQuestion() else controller.openHistoryQuestion(next.id, next.turnId)
                                    }
                                }, enabled = !locked && recording == null, modifier = Modifier.heightIn(min = 48.dp).testTag("question-skip")) { Text(stringResource(R.string.ui_skip)) }
                                Spacer(Modifier.width(8.dp))
                            }
                            when {
                                state.answerUncertain -> TextButton(onClick = { reviewDelivery = true }, modifier = Modifier.heightIn(min = 48.dp).testTag("question-modal-reviewed")) { Text(stringResource(R.string.ui_answer_reviewed)) }
                                state.pendingAnswer && !state.answering -> Button(onClick = controller::retryAnswer, shape = RoundedCornerShape(28.dp), modifier = Modifier.heightIn(min = 48.dp).testTag("question-modal-retry")) { Text(if (state.pendingAnswerQuestionId == question.id) stringResource(R.string.ui_retry_answer) else stringResource(R.string.ui_retry_previous_answer)) }
                                else -> Button(onClick = { submitted?.let { controller.answerQuestion(question.id, it) } }, enabled = canAnswer && submitted != null, shape = RoundedCornerShape(28.dp), modifier = Modifier.heightIn(min = 48.dp).testTag("question-send")) {
                                    if (state.answering) CircularProgressIndicator(Modifier.size(18.dp), strokeWidth = 2.dp, color = MaterialTheme.colorScheme.onPrimary) else Text(stringResource(R.string.ui_send))
                                }
                            }
                        }
                    }
                }
            }
        }
    }
    if (reviewDelivery) AlertDialog(onDismissRequest = { reviewDelivery = false }, title = { Text(stringResource(R.string.ui_answer_check_title)) }, text = { Text(stringResource(R.string.ui_answer_review_note)) },
        confirmButton = { TextButton(onClick = { controller.confirmAnswerReviewed(); reviewDelivery = false }, modifier = Modifier.testTag("answer-reviewed-confirm")) { Text(stringResource(R.string.ui_conversation_reviewed)) } },
        dismissButton = { TextButton(onClick = { reviewDelivery = false }) { Text(stringResource(R.string.ui_cancel)) } })
}
