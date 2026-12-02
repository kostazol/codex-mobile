package dev.codex.mobile

import androidx.compose.foundation.Canvas
import androidx.compose.foundation.layout.size
import androidx.compose.material3.MaterialTheme
import androidx.compose.runtime.Composable
import androidx.compose.ui.Modifier
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.geometry.Size
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.lerp
import androidx.compose.ui.graphics.luminance
import androidx.compose.ui.unit.dp

private data class AgentPalette(val body: Color, val light: Color, val edge: Color)

private val agentPalettes = listOf(
    AgentPalette(Color(0xFF9C72E0), Color(0xFFE0C6FF), Color(0xFF6034A6)),
    AgentPalette(Color(0xFFE99A46), Color(0xFFFFDC99), Color(0xFFA65525)),
    AgentPalette(Color(0xFFDC6B9E), Color(0xFFFFBCD9), Color(0xFF9B386D)),
    AgentPalette(Color(0xFF53BEA3), Color(0xFFB4F3D9), Color(0xFF237B68)),
    AgentPalette(Color(0xFF53A9DC), Color(0xFFC3E8FF), Color(0xFF2F6DA0)),
    AgentPalette(Color(0xFFD0B151), Color(0xFFFCEBB1), Color(0xFF8C7027)),
    AgentPalette(Color(0xFFE47D72), Color(0xFFFFC6B8), Color(0xFFA64640)),
)

// Original pixel portraits. Every row is nine cells wide.
private val agentPortraits = listOf(
    listOf(
        "....#....", "...#+#...", "..#++b#..", ".#b+bbS#.", "#+boboSb#",
        ".#bbbbS#.", "..#SSb#..", "...#S#...", "....#....",
    ),
    listOf(
        "..#...#..", ".#+#.#b#.", ".#++#bb#.", "#b++bbbS#", "#boboSbS#",
        "#bbbbSSS#", ".#bbbSS#.", "..#S#S#..", "...#.#...",
    ),
    listOf(
        "...###...", "..#+++#..", ".#++bbb#.", "#++bbbbS#", "#boboSbS#",
        "#bbbbSSS#", "#bbSSSSS#", ".#b#S#S#.", "..#.#.#..",
    ),
    listOf(
        "..##.##..", ".#++#bS#.", "#++++bbS#", "#++bbbbS#", ".#oboSb#.",
        ".#bbbbS#.", "..#bbS#..", "...#S#...", "....#....",
    ),
    listOf(
        "...###...", "..#+++#..", "###++b###", "#b++bbbS#", ".#oboSb#.",
        "#bbbbbSS#", "###bSS###", "..#SSS#..", "...###...",
    ),
    listOf(
        "..#####..", ".#++++b#.", "#++++bbS#", "#++bbbbS#", "#boboSbS#",
        "#bbbbbSS#", "#bbSSSSS#", ".#S###S#.", "..#...#..",
    ),
)

private fun subagentPaletteIndex(agentId: String): Int {
    val hash = agentId.hashCode()
    return (hash xor (hash ushr 16)).mod(agentPalettes.size)
}

/** Keep the visible badges distinguishable even when two IDs prefer the same palette. */
internal fun subagentPaletteIndices(agentIds: List<String>): List<Int> {
    val used = mutableSetOf<Int>()
    return agentIds.map { id ->
        val preferred = subagentPaletteIndex(id)
        val index = agentPalettes.indices.firstOrNull { (preferred + it).mod(agentPalettes.size) !in used }
            ?.let { (preferred + it).mod(agentPalettes.size) } ?: preferred
        used += index
        index
    }
}

@Composable internal fun SubagentTimelineIcon(
    agentId: String, modifier: Modifier = Modifier, running: Boolean = false,
    paletteIndex: Int = subagentPaletteIndex(agentId),
) {
    val hash = agentId.hashCode()
    val portrait = agentPortraits[hash.mod(agentPortraits.size)]
    val palette = agentPalettes[paletteIndex]
    val background = MaterialTheme.colorScheme.background
    val dark = background.luminance() < 0.5f
    val edge = if (dark) lerp(palette.edge, palette.body, 0.3f) else palette.edge
    val shadow = lerp(palette.body, edge, 0.45f)
    val runningColor = if (dark) Color(0xFF8DE2AF) else Color(0xFF2E7D53)

    Canvas(modifier.size(16.dp)) {
        val unit = size.minDimension / portrait.size
        val origin = center - Offset(unit * portrait.size / 2, unit * portrait.size / 2)
        portrait.forEachIndexed { y, row ->
            row.forEachIndexed { x, cell ->
                val color = when (cell) {
                    '#' -> edge
                    '+' -> palette.light
                    'b' -> palette.body
                    'S' -> shadow
                    'o' -> Color(0xFF302235)
                    else -> Color.Transparent
                }
                if (color != Color.Transparent) {
                    drawRect(color, topLeft = origin + Offset(x * unit, y * unit), size = Size(unit, unit))
                }
            }
        }
        if (running) {
            val indicator = center + Offset(unit * 3, unit * 3)
            drawCircle(background, radius = unit * 1.5f, center = indicator)
            drawCircle(runningColor, radius = unit, center = indicator)
        }
    }
}
