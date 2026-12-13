package dev.codex.mobile

import androidx.compose.material3.MaterialTheme
import androidx.compose.runtime.Composable
import androidx.compose.runtime.Immutable
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.lerp
import androidx.compose.ui.graphics.luminance

@Immutable
internal data class OverviewColors(
    val background: Color, val surface: Color, val text: Color, val muted: Color,
    val border: Color, val accent: Color, val onAccent: Color
) {
    val tint = lerp(surface, accent, .08f)
    val symbol = lerp(surface, accent, .14f)
}

private val lightOverview = OverviewColors(
    Color(0xFFF3F6F7), Color.White, Color(0xFF19282E), Color(0xFF596973),
    Color(0xFFDCE4E7), Color(0xFF067668), Color.White
)
private val darkOverview = OverviewColors(
    Color(0xFF191D20), Color(0xFF272C30), Color(0xFFF2F5F7), Color(0xFFADBBC3),
    Color(0xFF3E474E), Color(0xFF58D7BB), Color(0xFF062B28)
)

@Composable internal fun overviewColors(): OverviewColors =
    if (MaterialTheme.colorScheme.background.luminance() < .5f) darkOverview else lightOverview
