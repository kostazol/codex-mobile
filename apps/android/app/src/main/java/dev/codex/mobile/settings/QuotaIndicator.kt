package dev.codex.mobile

import androidx.compose.foundation.Canvas
import androidx.compose.foundation.layout.size
import androidx.compose.material3.LocalContentColor
import androidx.compose.runtime.Composable
import androidx.compose.ui.Modifier
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.geometry.Size
import androidx.compose.ui.graphics.StrokeCap
import androidx.compose.ui.graphics.drawscope.Stroke
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.ProgressBarRangeInfo
import androidx.compose.ui.semantics.progressBarRangeInfo
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.semantics.stateDescription
import androidx.compose.ui.unit.dp
import java.text.NumberFormat
import kotlin.math.ceil

/** Four remaining-quota quarters. A dash distinguishes unknown from exhausted. */
@Composable internal fun QuotaIndicator(remainingPercent: Double?) {
    val remaining = remainingPercent?.takeIf { it.isFinite() }?.coerceIn(0.0, 100.0)
    val quarters = remaining?.let { ceil(it / 25).toInt() }
    val description = if (remaining == null) stringResource(R.string.status_quota_unknown)
        else stringResource(R.string.status_quota_remaining, NumberFormat.getNumberInstance().apply { maximumFractionDigits = 1 }.format(remaining))
    val tint = LocalContentColor.current
    Canvas(Modifier.size(22.dp).testTag("status-quota-icon").semantics {
        stateDescription = description
        if (remaining != null) progressBarRangeInfo = ProgressBarRangeInfo(remaining.toFloat(), 0f..100f)
    }) {
        val inset = 2.dp.toPx()
        val stroke = Stroke(1.8.dp.toPx(), cap = StrokeCap.Round)
        repeat(4) { quarter ->
            drawArc(if (quarters != null && quarter < quarters) tint else tint.copy(alpha = tint.alpha * .22f),
                -85f + quarter * 90f, 80f, false, Offset(inset, inset),
                Size(size.width - 2 * inset, size.height - 2 * inset), style = stroke)
        }
        if (remaining == null) drawLine(tint, Offset(size.width * .38f, center.y), Offset(size.width * .62f, center.y), stroke.width, StrokeCap.Round)
    }
}
