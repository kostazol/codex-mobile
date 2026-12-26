package dev.codex.mobile

import androidx.compose.foundation.layout.*
import androidx.compose.material3.*
import androidx.compose.runtime.Composable
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.unit.dp

internal fun canBranchMessage(state: ScreenState, turnId: String, message: Message): Boolean =
    state.session?.capabilities?.messageBranching == true && !state.isSubagent && message.role == "assistant" && message.branchable &&
        state.history?.turns?.any { it.id == turnId && it.status in setOf("completed", "interrupted", "failed") } == true

@Composable internal fun BranchDialog(branch: BranchState, controller: BranchUiActions) {
    AlertDialog(onDismissRequest = { controller.dismissBranch() }, modifier = Modifier.testTag("branch-dialog"),
        title = { Text(stringResource(R.string.branch_title)) },
        text = { Column(verticalArrangement = Arrangement.spacedBy(12.dp)) {
            if (branch.busy) { Text(stringResource(R.string.branch_creating)); LinearProgressIndicator(Modifier.fillMaxWidth()) }
            else {
                branch.error?.let { Text(userErrorText(it), color = MaterialTheme.colorScheme.error) }
                if (branch.uncertain) Text(stringResource(R.string.branch_uncertain))
            }
        } },
        confirmButton = { TextButton(enabled = !branch.busy, onClick = {
            when { branch.created != null -> controller.openCreatedBranch(); branch.uncertain -> controller.retryBranch(); else -> controller.dismissBranch() }
        }, modifier = Modifier.testTag("branch-result-action")) { Text(stringResource(when { branch.created != null -> R.string.new_chat_open; branch.uncertain -> R.string.new_chat_retry; else -> R.string.new_chat_close })) } },
        dismissButton = { if (!branch.busy && branch.uncertain) TextButton(onClick = { controller.dismissBranch(forget = true) }, modifier = Modifier.testTag("branch-finish-check")) { Text(stringResource(R.string.new_chat_finish_check)) } })
}
