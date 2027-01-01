package dev.codex.mobile

import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.setValue
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.unit.dp
import androidx.lifecycle.Lifecycle
import androidx.lifecycle.compose.LocalLifecycleOwner
import androidx.lifecycle.repeatOnLifecycle
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.delay
import kotlinx.coroutines.isActive
import kotlinx.coroutines.launch

@Composable internal fun UsageLimitAutoSettingsRoute(connection: FeedConnection, canChange: Boolean,
    request: suspend (FeedConnection, Boolean?) -> UsageLimitAutoSettings?) {
    val lifecycle = LocalLifecycleOwner.current.lifecycle
    val scope = rememberCoroutineScope()
    var status by remember(connection) { mutableStateOf<Result<UsageLimitAutoSettings?>?>(null) }
    var saving by remember(connection) { mutableStateOf(false) }
    var updateUnconfirmed by remember(connection) { mutableStateOf(false) }
    var refresh by remember(connection) { mutableIntStateOf(0) }
    var writes by remember(connection) { mutableIntStateOf(0) }

    suspend fun readOrSet(enabled: Boolean? = null): Result<UsageLimitAutoSettings?> = try {
        Result.success(request(connection, enabled))
    } catch (error: CancellationException) {
        throw error
    } catch (error: Exception) {
        Result.failure(error)
    }

    LaunchedEffect(lifecycle, connection, refresh) {
        lifecycle.repeatOnLifecycle(Lifecycle.State.RESUMED) {
            while (isActive) {
                if (!saving) {
                    val generation = writes
                    val reply = readOrSet()
                    // A read started before a write cannot replace its confirmed value.
                    if (!saving && writes == generation) {
                        status = reply
                        if (reply.isSuccess) updateUnconfirmed = false
                    }
                }
                delay(15_000)
            }
        }
    }

    val current = status?.getOrNull()
    val title = stringResource(R.string.settings_usage_limit_auto_title)
    Surface(Modifier.fillMaxWidth(), shape = RoundedCornerShape(18.dp), color = MaterialTheme.colorScheme.surfaceContainer) {
        Column(Modifier.padding(horizontal = 16.dp, vertical = 10.dp), verticalArrangement = Arrangement.spacedBy(4.dp)) {
            if (current != null) {
                SettingsToggle(title, "settings-usage-limit-auto", current.enabled, change = { enabled ->
                    if (canChange && !saving && enabled != status?.getOrNull()?.enabled) {
                        saving = true
                        writes++
                        scope.launch {
                            try {
                                val reply = readOrSet(enabled)
                                status = reply
                                updateUnconfirmed = reply.isFailure
                            } finally {
                                saving = false
                            }
                        }
                    }
                }, enabled = canChange && !saving, subtitle = stringResource(if (saving)
                    R.string.settings_usage_limit_auto_saving else R.string.settings_usage_limit_auto_summary))
            } else {
                Text(title, style = MaterialTheme.typography.bodyMedium)
                val issue = when {
                    updateUnconfirmed -> R.string.settings_usage_limit_auto_unconfirmed
                    status == null -> R.string.settings_usage_limit_auto_loading
                    status?.isFailure == true -> R.string.settings_usage_limit_auto_unavailable
                    else -> R.string.settings_usage_limit_auto_unsupported
                }
                val failed = status?.isFailure == true
                Text(stringResource(issue), style = MaterialTheme.typography.bodySmall,
                    color = if (failed) MaterialTheme.colorScheme.error else MaterialTheme.colorScheme.onSurfaceVariant)
                if (failed) TextButton(onClick = { status = null; updateUnconfirmed = false; refresh++ },
                    modifier = Modifier.testTag("settings-usage-limit-auto-refresh")) { Text(stringResource(R.string.ui_refresh)) }
            }
        }
    }
}
