package dev.codex.mobile

import androidx.compose.runtime.Composable
import androidx.compose.ui.res.stringResource
import java.util.UUID

/** A missing tier in a turn is unknown. Only the composer has a separate known bit. */
internal fun canonicalSpeedTier(value: String): String? = when (value.lowercase()) {
    "fast", "priority" -> "priority"
    "default", "ultrafast", "flex" -> value.lowercase()
    else -> null
}

internal fun ComposerOptions.confirmedTier(): String? {
    val current = speed?.takeIf { it.known && !queueOnly } ?: return null
    return canonicalSpeedTier(current.selectedTier ?: "default")
}

/** Observe the chat setting at the last visible message, never infer the tier of a running turn. */
internal fun ScreenState.speedTransition(threadId: String, observed: ComposerOptions): ChatSpeedChange? {
    if (selectedId != threadId || retainedHistory || historyError != null || composerErrorIsLoad) return null
    val from = composer?.confirmedTier() ?: return null
    val to = observed.confirmedTier() ?: return null
    if (from == to) return null
    val turn = history?.takeIf { it.threadId == threadId }?.turns?.lastOrNull() ?: return null
    val active = activity?.takeIf { activityCurrent && it.threadId == threadId }?.turnId
    if (active != null && active != turn.id) return null
    return ChatSpeedChange(UUID.randomUUID().toString(), turn.id, from, to, turn.messages.lastOrNull()?.id)
}

/** Prefer the catalog's name at the call site. Keep unrecognised identifiers intact. */
@Composable internal fun turnModelLabel(model: String): String {
    if (!model.startsWith("gpt-")) return model
    val parts = model.split('-')
    return parts.first().uppercase() + "-" + parts[1] +
        parts.drop(2).joinToString("") { " " + it.replaceFirstChar(Char::uppercase) }
}

@Composable internal fun turnEffortLabel(effort: String): String = composerEffortLabel(effort)

@Composable internal fun turnSpeedLabel(tier: String): String = stringResource(when (canonicalSpeedTier(tier)) {
    "default" -> R.string.composer_speed_normal
    "priority" -> R.string.composer_speed_fast
    "ultrafast" -> R.string.composer_speed_ultra
    "flex" -> R.string.composer_speed_flex
    else -> R.string.composer_speed_unknown
})
