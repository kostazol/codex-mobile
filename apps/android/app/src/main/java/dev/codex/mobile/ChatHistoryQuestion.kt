package dev.codex.mobile

import androidx.compose.foundation.BorderStroke
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.unit.dp

@Composable internal fun HistoryQuestionCard(state: HistoryQuestionUiState, turnId: String, controller: HistoryMessageUiActions) {
    val question = state.question
    val answer = state.answer
    val pending = state.pending
    var details by rememberSaveable(state.selectedId, turnId, question.id) { mutableStateOf(false) }
    Surface(shape = RoundedCornerShape(16.dp), color = MaterialTheme.colorScheme.surfaceContainer, border = BorderStroke(1.dp, MaterialTheme.colorScheme.outlineVariant),
        modifier = Modifier.fillMaxWidth().clickable(enabled = state.canOpen, role = Role.Button) {
            if (pending) controller.openHistoryQuestion(question.id, turnId) else details = true
        }.testTag("history-question-${question.id}")) {
        Column(Modifier.padding(16.dp), verticalArrangement = Arrangement.spacedBy(8.dp)) {
            Row(Modifier.fillMaxWidth(), verticalAlignment = Alignment.CenterVertically) {
                Text(stringResource(R.string.history_question), modifier = Modifier.weight(1f), style = MaterialTheme.typography.labelMedium, color = MaterialTheme.colorScheme.onSurfaceVariant)
                Text(stringResource(when {
                    answer != null -> R.string.history_question_answered
                    state.canAnswer -> R.string.history_question_answer
                    else -> R.string.history_question_view
                }), style = MaterialTheme.typography.labelMedium)
                ChatIcon(ChatGlyph.ChevronRight, modifier = Modifier.size(18.dp))
            }
            // A selectable Markdown container consumes taps on the prompt. The
            // source card's text belongs to its parent click target instead.
            Text(inlineMarkdown(question.question, MaterialTheme.colorScheme.surfaceContainerHigh, MaterialTheme.colorScheme.onSurface), style = MaterialTheme.typography.bodyLarge)
            if (answer != null) {
                HorizontalDivider(color = MaterialTheme.colorScheme.outlineVariant)
                Text(stringResource(R.string.history_question_your_answer), style = MaterialTheme.typography.labelMedium, color = MaterialTheme.colorScheme.onSurfaceVariant)
                Text(inlineMarkdown(answer, MaterialTheme.colorScheme.surfaceContainerHigh, MaterialTheme.colorScheme.onSurface), style = MaterialTheme.typography.bodyLarge)
            }
        }
    }
    if (details) AlertDialog(modifier = Modifier.testTag("history-question-details"), onDismissRequest = { details = false },
        title = { Text(stringResource(if (answer != null) R.string.history_question_details_title else R.string.history_question)) },
        text = { Column(Modifier.verticalScroll(rememberScrollState()), verticalArrangement = Arrangement.spacedBy(16.dp)) {
            Column(Modifier.testTag("history-question-details-question"), verticalArrangement = Arrangement.spacedBy(8.dp)) {
                Text(stringResource(R.string.history_question), style = MaterialTheme.typography.titleSmall, color = MaterialTheme.colorScheme.onSurfaceVariant)
                ChatMarkdown(question.question)
                question.options.forEach { Text("• $it", style = MaterialTheme.typography.bodyLarge) }
            }
            if (answer != null) {
                HorizontalDivider(Modifier.testTag("history-question-details-divider"), color = MaterialTheme.colorScheme.outlineVariant)
                Column(Modifier.testTag("history-question-details-answer"), verticalArrangement = Arrangement.spacedBy(8.dp)) {
                    Text(stringResource(R.string.history_question_your_answer), style = MaterialTheme.typography.titleSmall, color = MaterialTheme.colorScheme.onSurfaceVariant)
                    ChatMarkdown(answer)
                }
            } else Text(stringResource(R.string.history_question_saved), color = MaterialTheme.colorScheme.onSurfaceVariant)
        } }, confirmButton = { TextButton(onClick = { details = false }) { Text(stringResource(R.string.history_question_close)) } })
}
