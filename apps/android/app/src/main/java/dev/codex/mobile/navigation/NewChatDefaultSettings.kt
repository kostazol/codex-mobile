package dev.codex.mobile

import androidx.compose.foundation.layout.*
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.unit.dp
import kotlinx.coroutines.CancellationException

@Composable
internal fun NewChatDefaultSetting(connection: FeedConnection, pcName: String, controller: MobileController) {
    val origin = connection.origin
    var choice by remember(connection) { mutableStateOf(controller.newChatDefault(origin)) }
    var modelLabel by remember(connection) { mutableStateOf<String?>(null) }
    var choosing by rememberSaveable(connection.origin, connection.serverId, connection.deviceId, connection.accountEpoch) {
        mutableStateOf(false)
    }
    Surface(shape = RoundedCornerShape(18.dp), color = MaterialTheme.colorScheme.surfaceContainer) {
        SettingsSectionRow(stringResource(R.string.new_chat_default_title), "settings-new-chat-default",
            { choosing = true }, ChatGlyph.NewChat) {
            val saved = choice
            SettingsRowSubtitle(
                if (saved == null) stringResource(R.string.new_chat_default_automatic)
                else stringResource(R.string.new_chat_default_pair, modelLabel ?: saved.model, composerEffortLabel(saved.effort))
            )
        }
    }
    if (choosing) NewChatDefaultSheet(connection, pcName, choice, controller, close = { choosing = false }) { selected, label ->
        choice = selected
        modelLabel = label
        choosing = false
    }
}

@OptIn(ExperimentalMaterial3Api::class)
@Composable
private fun NewChatDefaultSheet(
    connection: FeedConnection,
    pcName: String,
    choice: NewChatModelChoice?,
    controller: MobileController,
    close: () -> Unit,
    onSaved: (NewChatModelChoice?, String?) -> Unit,
) {
    var load by remember(connection) { mutableStateOf<Result<NewChatDefaultOptions>?>(null) }
    var retry by remember(connection) { mutableIntStateOf(0) }
    var saveFailed by remember(connection) { mutableStateOf(false) }
    var modelId by rememberSaveable(connection.origin, connection.serverId, connection.deviceId, connection.accountEpoch) {
        mutableStateOf<String?>(null)
    }
    val target = remember(connection) {
        NewChatDestination(connection.origin, connection.serverId, connection.accountEpoch, connection.deviceId)
    }
    LaunchedEffect(connection, retry) {
        load = null
        load = try {
            val options = controller.newChatDefaultOptions(connection.origin)
            check(options.target == target)
            Result.success(options)
        } catch (error: CancellationException) {
            throw error
        } catch (error: Exception) {
            Result.failure(error)
        }
    }
    val options = load?.getOrNull()
    val models = options?.models.orEmpty()
    val model = models.find { it.id == modelId }
    fun store(options: NewChatDefaultOptions, selected: NewChatModelChoice?, label: String? = null) {
        if (controller.setNewChatDefault(options, selected)) onSaved(selected, label)
        else saveFailed = true
    }

    ModalBottomSheet(onDismissRequest = close, sheetState = rememberModalBottomSheetState(skipPartiallyExpanded = true)) {
        LazyColumn(Modifier.fillMaxWidth().testTag("settings-new-chat-default-sheet"),
            contentPadding = PaddingValues(start = 16.dp, end = 16.dp, bottom = 16.dp)) {
            item {
                Column(Modifier.padding(start = 12.dp, end = 12.dp, bottom = 12.dp),
                    verticalArrangement = Arrangement.spacedBy(4.dp)) {
                    Text(stringResource(R.string.new_chat_default_title), style = MaterialTheme.typography.titleLarge)
                    Text(pcName, style = MaterialTheme.typography.bodyMedium, color = MaterialTheme.colorScheme.onSurfaceVariant)
                    Text(stringResource(R.string.new_chat_default_description), style = MaterialTheme.typography.bodyMedium)
                }
            }
            if (saveFailed) item {
                Text(stringResource(R.string.new_chat_default_save_failed), Modifier.padding(12.dp).testTag("settings-new-chat-default-save-failed"),
                    color = MaterialTheme.colorScheme.error)
            }
            if (model == null) {
                item {
                    OptionRow(stringResource(R.string.new_chat_default_automatic), null, choice == null,
                        "settings-new-chat-default-automatic") {
                        if (choice == null) close() else store(NewChatDefaultOptions(target, emptyList()), null)
                    }
                }
                if (options != null && choice != null &&
                    models.none { it.id == choice.model && choice.effort in it.efforts }) item {
                    Text(stringResource(R.string.new_chat_default_unavailable), Modifier.padding(12.dp),
                        color = MaterialTheme.colorScheme.onSurfaceVariant)
                }
                when {
                    load == null -> item {
                        Text(stringResource(R.string.ui_models_loading), Modifier.padding(12.dp))
                        LinearProgressIndicator(Modifier.fillMaxWidth().padding(horizontal = 12.dp))
                    }
                    options == null -> item {
                        val error = load?.exceptionOrNull() as? ApiFailure
                        val message = if (error?.status == 404 || error?.status == 501 || error?.code == "not_supported")
                            R.string.new_chat_default_update_pc else R.string.ui_models_failed
                        ErrorCard(stringResource(message), retry = { retry++ })
                    }
                    models.isEmpty() -> item {
                        Text(stringResource(R.string.ui_models_empty), Modifier.padding(12.dp))
                    }
                    else -> {
                        item { SectionLabel(stringResource(R.string.composer_model)) }
                        items(models, key = { "model:${it.id}" }) { option ->
                            OptionRow(option.label.ifBlank { option.id }, null, choice?.model == option.id,
                                "settings-new-chat-default-model-${option.id}") {
                                saveFailed = false
                                modelId = option.id
                            }
                        }
                    }
                }
            } else {
                item {
                    TextButton(onClick = { saveFailed = false; modelId = null },
                        modifier = Modifier.testTag("settings-new-chat-default-back")) {
                        ChatIcon(ChatGlyph.Back, modifier = Modifier.size(18.dp))
                        Spacer(Modifier.width(6.dp))
                        Text(stringResource(R.string.composer_model))
                    }
                    SectionLabel(stringResource(R.string.new_chat_default_effort_for, model.label.ifBlank { model.id }))
                }
                items(model.efforts.filter(String::isNotBlank).distinct(), key = { "effort:$it" }) { effort ->
                    val selected = NewChatModelChoice(model.id, effort)
                    OptionRow(composerEffortLabel(effort), null, choice == selected,
                        "settings-new-chat-default-effort-$effort") {
                        options?.let { store(it, selected, model.label.ifBlank { model.id }) }
                    }
                }
            }
        }
    }
}
