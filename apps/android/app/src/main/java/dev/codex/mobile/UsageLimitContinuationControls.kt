package dev.codex.mobile

import androidx.compose.foundation.layout.ExperimentalLayoutApi
import androidx.compose.foundation.layout.FlowRow
import androidx.compose.material3.ButtonDefaults
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.res.stringResource
import java.text.DateFormat
import java.util.Date

@OptIn(ExperimentalLayoutApi::class)
@Composable internal fun UsageLimitContinuationControls(state: UsageLimitContinuationObservation?, checkLimits: (() -> Unit)?,
    refresh: (UsageLimitContinuationTarget) -> Unit, change: (UsageLimitContinuationTarget, Boolean) -> Unit) {
    val status = when (state?.readiness) {
        UsageLimitContinuationReadiness.Loading -> R.string.usage_continuation_loading
        UsageLimitContinuationReadiness.Updating -> R.string.usage_continuation_updating
        UsageLimitContinuationReadiness.Unavailable -> R.string.usage_continuation_unavailable
        UsageLimitContinuationReadiness.UpdateUnconfirmed -> R.string.usage_continuation_update_unconfirmed
        UsageLimitContinuationReadiness.Unsupported -> R.string.usage_continuation_unsupported
        UsageLimitContinuationReadiness.Current -> when (state.continuation?.status) {
            null -> null
            "waiting" -> R.string.usage_continuation_waiting
            "resumed" -> R.string.usage_continuation_resumed
            "uncertain" -> R.string.usage_continuation_uncertain
            "stale" -> R.string.usage_continuation_stale
            else -> R.string.usage_continuation_unavailable
        }
        null -> null
    }
    val color = MaterialTheme.colorScheme.onErrorContainer
    if (status != null) Text(stringResource(status), Modifier.testTag("usage-continuation-status"),
        color = color, style = MaterialTheme.typography.bodySmall)
    if (state?.canCancel == true) {
        val reset = state.continuation?.resetAt?.takeIf { it > 0 }
        val label = if (reset == null) stringResource(R.string.status_reset_unknown) else {
            val date = DateFormat.getDateTimeInstance(DateFormat.SHORT, DateFormat.SHORT).format(Date(reset))
            stringResource(R.string.usage_continuation_expected_reset, date)
        }
        Text(label, Modifier.testTag("usage-continuation-reset"), color = color, style = MaterialTheme.typography.bodySmall)
    }
    val refreshAvailable = state?.readiness == UsageLimitContinuationReadiness.Unavailable ||
        state?.readiness == UsageLimitContinuationReadiness.UpdateUnconfirmed
    if (checkLimits == null && state?.canSchedule != true && state?.canCancel != true && !refreshAvailable) return
    val colors = ButtonDefaults.textButtonColors(contentColor = color)
    FlowRow {
        if (state?.canSchedule == true) TextButton(onClick = { change(state.target, true) }, colors = colors,
            modifier = Modifier.testTag("usage-continuation-schedule")) { Text(stringResource(R.string.usage_continuation_schedule)) }
        if (state?.canCancel == true) TextButton(onClick = { change(state.target, false) }, colors = colors,
            modifier = Modifier.testTag("usage-continuation-cancel")) { Text(stringResource(R.string.usage_continuation_cancel)) }
        if (state != null && refreshAvailable) TextButton(onClick = { refresh(state.target) }, colors = colors,
            modifier = Modifier.testTag("usage-continuation-refresh")) { Text(stringResource(R.string.ui_retry)) }
        if (checkLimits != null) TextButton(onClick = checkLimits, colors = colors,
            modifier = Modifier.testTag("usage-continuation-check-limits")) { Text(stringResource(R.string.usage_continuation_check_limits)) }
    }
}
