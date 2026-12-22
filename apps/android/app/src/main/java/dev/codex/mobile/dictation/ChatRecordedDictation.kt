package dev.codex.mobile

import android.Manifest
import android.app.NotificationManager
import android.content.Intent
import android.content.pm.PackageManager
import android.provider.Settings
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.Canvas
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.graphics.StrokeCap
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.res.pluralStringResource
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.semantics.stateDescription
import androidx.compose.ui.unit.dp
import androidx.core.app.NotificationManagerCompat
import androidx.lifecycle.Lifecycle
import androidx.lifecycle.LifecycleEventObserver
import androidx.lifecycle.compose.LocalLifecycleOwner

internal data class RecordedDictationActions(val start: () -> Unit, val cancel: () -> Unit)

/** Permission results and disposal belong to one draft, never a later chat/question. */
@Composable internal fun rememberRecordedDictationActions(
    state: DictationUiState, controller: DictationUiActions, enabled: Boolean,
    questionId: String? = null, turnId: String? = null
): RecordedDictationActions {
    val context = LocalContext.current
    val lifecycle = LocalLifecycleOwner.current.lifecycle
    val queueEdit = state.queueEdit?.takeIf { questionId == null }
    val target = DictationTarget(state.selectedId.orEmpty(), questionId, turnId, queueEdit?.itemId, queueEdit?.contextId)
    val account = state.connection
    val owner = account to target
    var permissionPending by remember(owner) { mutableStateOf(false) }
    val canStart by rememberUpdatedState(enabled)
    fun currentOwner(): Boolean {
        val current = controller.currentDictationUi()
        return current.selectedId == target.threadId && current.connection == account &&
            (questionId != null || (current.queueEdit?.itemId == target.queueItemId && current.queueEdit?.contextId == target.queueEditContextId))
    }
    fun begin() {
        if (questionId == null) controller.startMainDictation()
        else controller.startQuestionDictation(questionId, turnId.orEmpty())
    }
    val cancel = {
        permissionPending = false
        if (currentOwner() && controller.currentDictationUi().recordedTarget == target) controller.cancelRecordedDictation()
    }
    DisposableEffect(lifecycle, owner) {
        val observer = LifecycleEventObserver { _, event -> if (event == Lifecycle.Event.ON_STOP) permissionPending = false }
        lifecycle.addObserver(observer)
        onDispose { lifecycle.removeObserver(observer); cancel() }
    }
    val permission = rememberLauncherForActivityResult(ActivityResultContracts.RequestPermission()) { granted ->
        if (permissionPending && canStart && currentOwner() && lifecycle.currentState.isAtLeast(Lifecycle.State.STARTED)) {
            if (granted) begin()
            else controller.recordedDictationFailure(DictationProblem(DictationProblemKind.Permission), "Microphone access is off. Allow it in Android settings to dictate.", questionId, turnId, target.queueItemId, target.queueEditContextId)
        }
        permissionPending = false
    }
    return RecordedDictationActions(start = {
        if (canStart && !permissionPending && currentOwner() && lifecycle.currentState.isAtLeast(Lifecycle.State.STARTED)) {
            if (!controller.currentDictationUi().available) controller.recordedDictationFailure(DictationProblem(DictationProblemKind.BackendRequired), "Update the PC backend to use recorded dictation.", questionId, turnId, target.queueItemId, target.queueEditContextId)
            else if (context.checkSelfPermission(Manifest.permission.RECORD_AUDIO) == PackageManager.PERMISSION_GRANTED) begin()
            else { permissionPending = true; permission.launch(Manifest.permission.RECORD_AUDIO) }
        }
    }, cancel = cancel)
}

/** Feedback comes from recorded samples; no simulated speech amplitude is shown. */
@Composable internal fun RecordedDictationControls(state: RecordedDictationState, controller: RecordedDictationCommands, prefix: String = "voice", goal: Boolean = false) {
    val label = stringResource(when (state.phase) {
        "starting" -> R.string.voice_phase_starting
        "recording" -> R.string.voice_phase_recording
        "recorded" -> R.string.voice_phase_recorded
        "finishing" -> R.string.voice_phase_finishing
        "transcribing" -> R.string.voice_phase_transcribing
        "error" -> R.string.voice_phase_error
        else -> R.string.voice_phase_idle
    })
    val duration = pluralStringResource(R.plurals.voice_duration, resourcePluralQuantity(state.durationMs), state.durationMs)
    Column(Modifier.fillMaxWidth().testTag("$prefix-${state.phase}").semantics { stateDescription = label }, verticalArrangement = Arrangement.spacedBy(6.dp)) {
        if (state.phase == "error") {
            Text(dictationProblemText(state), modifier = Modifier.padding(horizontal = 10.dp), style = MaterialTheme.typography.bodySmall, color = MaterialTheme.colorScheme.error)
            Row(Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.End, verticalAlignment = Alignment.CenterVertically) {
                TextButton(onClick = controller::cancelRecordedDictation, modifier = Modifier.heightIn(min = 48.dp).testTag("$prefix-discard")) { Text(stringResource(if (state.canRetry) R.string.voice_discard else R.string.voice_dismiss)) }
                if (state.canRetry) TextButton(onClick = controller::retryRecordedDictation, modifier = Modifier.heightIn(min = 48.dp).testTag("$prefix-retry")) { Text(stringResource(if (state.canEditDraft) R.string.voice_insert_transcript else R.string.voice_retry_transcription)) }
            }
        } else {
        if (state.phase == "recorded") Text(stringResource(if (state.stoppedForSilence) R.string.dictation_silence_stopped else R.string.dictation_ready), style = MaterialTheme.typography.bodySmall, color = MaterialTheme.colorScheme.onSurfaceVariant, modifier = Modifier.padding(horizontal = 12.dp).testTag("$prefix-ready"))
        Row(Modifier.fillMaxWidth().height(48.dp), verticalAlignment = Alignment.CenterVertically) {
            DictationSecondaryAction(controller::cancelRecordedDictation, true, Modifier.testTag("$prefix-cancel")) { ChatIcon(ChatGlyph.Close, stringResource(R.string.dictation_cancel)) }
            Box(Modifier.weight(1f).height(44.dp).testTag("$prefix-duration").semantics { stateDescription = duration }, contentAlignment = Alignment.Center) {
                if (state.phase in setOf("recording", "recorded")) RecordingWaveform(state, Modifier.fillMaxWidth().height(24.dp).testTag("$prefix-level"))
                else Text(label, style = MaterialTheme.typography.bodySmall, color = MaterialTheme.colorScheme.onSurfaceVariant, maxLines = 1)
            }
            if (state.phase in setOf("recording", "recorded")) {
                if (state.phase == "recording") RecordingNotificationSettings()
                DictationSecondaryAction(controller::finishRecordedDictation, state.durationMs >= 250, Modifier.testTag("$prefix-stop")) { ChatIcon(ChatGlyph.Stop, stringResource(R.string.dictation_stop)) }
                val mainDraft = state.target.questionId == null && state.target.queueItemId == null
                ComposerPrimaryAction(if (mainDraft) controller::sendRecordedDictation else controller::finishRecordedDictation, state.durationMs >= 250, Modifier.testTag("$prefix-finish")) {
                    ChatIcon(if (mainDraft) ChatGlyph.Send else ChatGlyph.Check, stringResource(if (mainDraft && goal) R.string.goal_dictation_send else if (mainDraft) R.string.dictation_send else R.string.dictation_finish), tint = MaterialTheme.colorScheme.onPrimary)
                }
            } else CircularProgressIndicator(Modifier.padding(12.dp).size(24.dp), strokeWidth = 2.dp, color = MaterialTheme.colorScheme.onSurfaceVariant)
        }
        }
    }
}

@Composable private fun RecordingNotificationSettings() {
    val context = LocalContext.current
    val lifecycle = LocalLifecycleOwner.current.lifecycle
    val notifications = remember(context) { NotificationManagerCompat.from(context) }
    fun settingsAction() = when {
        !notifications.areNotificationsEnabled() -> Settings.ACTION_APP_NOTIFICATION_SETTINGS
        notifications.getNotificationChannel(DictationRecordingService.CHANNEL_ID)?.importance == NotificationManager.IMPORTANCE_NONE ->
            Settings.ACTION_CHANNEL_NOTIFICATION_SETTINGS
        else -> null
    }
    var action by remember(notifications) { mutableStateOf(settingsAction()) }
    DisposableEffect(lifecycle, notifications) {
        val observer = LifecycleEventObserver { _, event ->
            if (event == Lifecycle.Event.ON_RESUME) action = settingsAction()
        }
        lifecycle.addObserver(observer)
        onDispose { lifecycle.removeObserver(observer) }
    }
    action?.let { settings ->
        DictationSecondaryAction(onClick = {
            context.startActivity(Intent(settings).putExtra(Settings.EXTRA_APP_PACKAGE, context.packageName)
                .putExtra(Settings.EXTRA_CHANNEL_ID, DictationRecordingService.CHANNEL_ID))
        }, enabled = true, modifier = Modifier) {
            ChatIcon(ChatGlyph.Settings, stringResource(R.string.voice_enable_recording_notifications))
        }
    }
}

@Composable private fun DictationSecondaryAction(onClick: () -> Unit, enabled: Boolean, modifier: Modifier, content: @Composable () -> Unit) {
    IconButton(onClick, enabled = enabled, modifier = modifier.size(48.dp)) {
        Surface(shape = CircleShape, color = MaterialTheme.colorScheme.surfaceContainerHigh, modifier = Modifier.size(36.dp)) {
            Box(contentAlignment = Alignment.Center) { content() }
        }
    }
}

@Composable internal fun RecordingWaveform(state: RecordedDictationState, modifier: Modifier) {
    val levels = remember(state.target) { mutableStateListOf<Float>() }
    LaunchedEffect(state.durationMs) {
        if (state.phase == "recording") {
            levels += state.level
            if (levels.size > 64) levels.removeAt(0)
        }
    }
    val color = MaterialTheme.colorScheme.onSurfaceVariant
    Canvas(modifier) {
        val spacing = 6.dp.toPx()
        val count = (size.width / spacing).toInt().coerceAtLeast(1)
        val visible = recordingDisplayLevels(levels).takeLast(count)
        repeat(count) { index ->
            val level = visible.getOrNull(index - (count - visible.size)) ?: 0f
            val height = maxOf(2.dp.toPx(), level * size.height)
            val x = spacing * (index + .5f)
            drawLine(color, Offset(x, (size.height - height) / 2), Offset(x, (size.height + height) / 2), strokeWidth = 2.dp.toPx(), cap = StrokeCap.Round)
        }
    }
}
