package dev.codex.mobile

import androidx.compose.foundation.Canvas
import androidx.compose.foundation.layout.*
import androidx.compose.material3.HorizontalDivider
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.remember
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.graphics.Path
import androidx.compose.ui.graphics.StrokeCap
import androidx.compose.ui.graphics.StrokeJoin
import androidx.compose.ui.graphics.drawscope.Stroke
import androidx.compose.ui.graphics.drawscope.scale
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.unit.dp

@Composable internal fun HistorySettingsDivider(row: ConversationRow, modelNames: Map<String, String>) {
    val colors = MaterialTheme.colorScheme
    BoxWithConstraints(Modifier.fillMaxWidth().padding(vertical = 2.dp).testTag(row.key)) {
        val limit = maxWidth * .91f
        Row(Modifier.fillMaxWidth(), verticalAlignment = Alignment.CenterVertically) {
            HorizontalDivider(Modifier.weight(1f), color = colors.outlineVariant)
            Column(Modifier.widthIn(max = limit).padding(horizontal = 9.dp), verticalArrangement = Arrangement.spacedBy(4.dp)) {
                for (change in row.settingsChanges) {
                    val from = settingLabel(change.setting, change.from, modelNames)
                    val to = settingLabel(change.setting, change.to, modelNames)
                    // Distinct model IDs can share a display name in the current catalog.
                    val text = if (from == to) stringResource(R.string.history_change_transition, change.from, change.to)
                        else stringResource(R.string.history_change_transition, from, to)
                    Row(horizontalArrangement = Arrangement.spacedBy(6.dp), verticalAlignment = Alignment.CenterVertically) {
                        SettingIcon(change.setting)
                        Text(text, style = MaterialTheme.typography.bodySmall, color = colors.onSurfaceVariant)
                    }
                }
            }
            HorizontalDivider(Modifier.weight(1f), color = colors.outlineVariant)
        }
    }
}

@Composable private fun settingLabel(setting: HistorySetting, value: String, models: Map<String, String>): String =
    when (setting) {
        HistorySetting.Model -> models[value] ?: turnModelLabel(value)
        HistorySetting.Effort -> turnEffortLabel(value)
        HistorySetting.Speed -> turnSpeedLabel(value)
    }

@Composable private fun SettingIcon(setting: HistorySetting) {
    val tint = MaterialTheme.colorScheme.onSurfaceVariant
    val description = stringResource(when (setting) {
        HistorySetting.Model -> R.string.history_change_model
        HistorySetting.Effort -> R.string.history_change_effort
        HistorySetting.Speed -> R.string.history_change_speed
    })
    val icon = remember(setting) {
        Path().apply {
            when (setting) {
                HistorySetting.Model -> {
                    moveTo(4f, 8f); lineTo(20f, 8f); lineTo(16f, 4f)
                    moveTo(20f, 16f); lineTo(4f, 16f); lineTo(8f, 20f)
                }
                HistorySetting.Effort -> {
                    moveTo(12f, 6f)
                    cubicTo(12f, 1f, 5f, 2f, 5f, 7f)
                    cubicTo(1f, 8f, 1f, 15f, 5f, 16f)
                    cubicTo(5f, 22f, 12f, 22f, 12f, 18f)
                    lineTo(12f, 6f)
                    cubicTo(12f, 1f, 19f, 2f, 19f, 7f)
                    cubicTo(23f, 8f, 23f, 15f, 19f, 16f)
                    cubicTo(19f, 22f, 12f, 22f, 12f, 18f)
                    moveTo(5f, 7f); lineTo(7f, 9f); moveTo(19f, 7f); lineTo(17f, 9f)
                    moveTo(5f, 16f); lineTo(7f, 14f); moveTo(19f, 16f); lineTo(17f, 14f)
                }
                HistorySetting.Speed -> {
                    moveTo(14f, 2f); lineTo(4f, 14f); lineTo(11f, 14f); lineTo(10f, 22f)
                    lineTo(20f, 10f); lineTo(13f, 10f); close()
                }
            }
        }
    }
    Canvas(Modifier.size(15.dp), contentDescription = description) {
        scale(size.width / 24f, size.height / 24f, pivot = Offset.Zero) {
            drawPath(icon, tint, style = Stroke(1.6f, cap = StrokeCap.Round, join = StrokeJoin.Round))
        }
    }
}
