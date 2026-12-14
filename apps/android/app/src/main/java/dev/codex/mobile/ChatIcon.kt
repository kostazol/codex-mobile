package dev.codex.mobile

import androidx.compose.foundation.Canvas
import androidx.compose.foundation.layout.size
import androidx.compose.material3.LocalContentColor
import androidx.compose.runtime.Composable
import androidx.compose.ui.Modifier
import androidx.compose.ui.geometry.CornerRadius
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.geometry.Size
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.Path
import androidx.compose.ui.graphics.StrokeCap
import androidx.compose.ui.graphics.StrokeJoin
import androidx.compose.ui.graphics.drawscope.Stroke
import androidx.compose.ui.graphics.drawscope.scale
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.unit.dp
import kotlin.math.cos
import kotlin.math.sin

enum class ChatGlyph { Menu, NewChat, Plus, Mic, Send, Stop, Attachment, Plugin, Close, Copy, HistoryCopy, Code, Search, File, Image, Check, Settings, Back, Retry, ChevronDown, ChevronRight, More, Folder, Pin, Shield, Goal, Queue, Pause, Play, Trash, Robot, Branch, Edit, RotateClockwise, Monitor, Bell, Moon, Terminal, Web, Compact, Palette, BellOff, Download, Pulse, Question, Forward }

/** Small independent outline glyphs; no downloaded icon font or remote UI assets. */
@Composable fun ChatIcon(glyph: ChatGlyph, description: String? = null, modifier: Modifier = Modifier, tint: Color = LocalContentColor.current, strokeWidth: Float = 1.8f) {
    Canvas(modifier.size(22.dp).then(if (description == null) Modifier else Modifier.semantics { contentDescription = description })) {
        scale(size.width / 24f, size.height / 24f, pivot = Offset.Zero) {
            val stroke = Stroke(width = strokeWidth, cap = StrokeCap.Round, join = StrokeJoin.Round)
            fun line(x1: Float, y1: Float, x2: Float, y2: Float) = drawLine(tint, Offset(x1, y1), Offset(x2, y2), strokeWidth, StrokeCap.Round)
            fun path(vararg points: Pair<Float, Float>) = drawPath(Path().apply { points.forEachIndexed { i, p -> if (i == 0) moveTo(p.first, p.second) else lineTo(p.first, p.second) } }, tint, style = stroke)
            when (glyph) {
                ChatGlyph.Pulse -> path(2f to 12f, 6f to 12f, 9f to 3f, 15f to 21f, 18f to 12f, 22f to 12f)
                ChatGlyph.Forward -> { line(4f, 12f, 20f, 12f); path(13f to 5f, 20f to 12f, 13f to 19f) }
                ChatGlyph.Question -> {
                    drawCircle(tint, 9.5f, Offset(12f, 12f), style = stroke)
                    drawPath(Path().apply {
                        moveTo(9f, 9f)
                        cubicTo(9.5f, 5.5f, 15f, 6f, 15f, 9.5f)
                        cubicTo(15f, 12f, 12f, 11.5f, 12f, 14f)
                    }, tint, style = stroke)
                    drawCircle(tint, 1f, Offset(12f, 17f))
                }
                ChatGlyph.Download -> {
                    line(12f, 3f, 12f, 15f)
                    path(7f to 10f, 12f to 15f, 17f to 10f)
                    path(4f to 15f, 4f to 20f, 20f to 20f, 20f to 15f)
                }
                ChatGlyph.Palette -> {
                    drawPath(Path().apply {
                        moveTo(12f, 21.5f)
                        cubicTo(0f, 21.5f, -1.5f, 2.5f, 12f, 2.5f)
                        cubicTo(22.5f, 2.5f, 25f, 15f, 17f, 15f)
                        cubicTo(10f, 15f, 18.5f, 21.5f, 12f, 21.5f)
                    }, tint, style = stroke)
                    drawCircle(tint, 1.3f, Offset(7f, 12.5f))
                    drawCircle(tint, 1.3f, Offset(9f, 8f))
                    drawCircle(tint, 1.3f, Offset(14f, 7f))
                    drawCircle(tint, 1.3f, Offset(17.5f, 10.5f))
                }
                ChatGlyph.BellOff -> {
                    line(3f, 3f, 21f, 21f)
                    drawPath(Path().apply {
                        moveTo(6f, 6f)
                        cubicTo(6f, 10f, 6f, 15f, 4f, 17f)
                        lineTo(17f, 17f)
                        moveTo(10f, 3.8f)
                        cubicTo(15f, 2f, 18f, 6f, 18f, 9f)
                        lineTo(18.5f, 13f)
                        moveTo(10f, 20f)
                        quadraticTo(12f, 23f, 14f, 20f)
                    }, tint, style = stroke)
                }
                ChatGlyph.Terminal -> {
                    drawRoundRect(tint, Offset(2.5f, 3f), Size(19f, 18f), CornerRadius(4f), style = stroke)
                    path(7f to 9f, 10f to 12f, 7f to 15f)
                    line(13f, 15f, 17f, 15f)
                }
                ChatGlyph.Web -> {
                    drawCircle(tint, 9.5f, Offset(12f, 12f), style = stroke)
                    drawOval(tint, Offset(8f, 2.5f), Size(8f, 19f), style = stroke)
                    line(2.5f, 12f, 21.5f, 12f)
                }
                ChatGlyph.Compact -> {
                    path(4f to 4f, 4f to 20f, 10f to 20f)
                    path(14f to 4f, 20f to 4f, 20f to 20f)
                    drawCircle(tint, 2f, Offset(4f, 4f))
                    drawCircle(tint, 2f, Offset(20f, 20f))
                    line(8f, 10f, 16f, 10f)
                    line(8f, 14f, 13f, 14f)
                }
                ChatGlyph.Monitor -> {
                    drawRoundRect(tint, Offset(3f, 4f), Size(18f, 13f), CornerRadius(2f), style = stroke)
                    line(12f, 17f, 12f, 21f)
                    line(8f, 21f, 16f, 21f)
                }
                ChatGlyph.Bell -> {
                    drawPath(Path().apply {
                        moveTo(4f, 17f)
                        cubicTo(6f, 15f, 6f, 13f, 6f, 9f)
                        cubicTo(6f, 2f, 18f, 2f, 18f, 9f)
                        cubicTo(18f, 13f, 18f, 15f, 20f, 17f)
                        close()
                        moveTo(10f, 20f)
                        quadraticTo(12f, 23f, 14f, 20f)
                    }, tint, style = stroke)
                }
                ChatGlyph.Moon -> drawPath(Path().apply {
                    moveTo(20f, 15f)
                    cubicTo(12f, 18f, 6f, 11f, 9f, 4f)
                    cubicTo(2f, 6f, 2f, 16f, 8f, 20f)
                    cubicTo(12f, 23f, 18f, 21f, 20f, 15f)
                    close()
                }, tint, style = stroke)
                ChatGlyph.RotateClockwise -> { drawArc(tint, 0f, 270f, false, Offset(4f, 4f), Size(16f, 16f), style = stroke); path(8f to 1f, 12f to 4f, 8f to 7f) }
                ChatGlyph.Edit -> { path(4f to 20f, 5f to 15f, 16f to 4f, 20f to 8f, 9f to 19f, 4f to 20f); line(14f, 6f, 18f, 10f) }
                ChatGlyph.Branch -> { drawCircle(tint, 2f, Offset(7f, 5f), style = stroke); drawCircle(tint, 2f, Offset(7f, 19f), style = stroke); drawCircle(tint, 2f, Offset(17f, 5f), style = stroke); line(7f, 7f, 7f, 17f); path(7f to 14f, 17f to 10f, 17f to 7f) }
                ChatGlyph.Robot -> {
                    drawRoundRect(tint, Offset(4f, 7f), Size(16f, 13f), CornerRadius(3f), style = stroke)
                    line(12f, 3f, 12f, 7f); drawCircle(tint, 1f, Offset(12f, 3f))
                    line(2f, 11f, 2f, 16f); line(22f, 11f, 22f, 16f)
                    drawCircle(tint, 1.2f, Offset(9f, 12f)); drawCircle(tint, 1.2f, Offset(15f, 12f)); line(9f, 16f, 15f, 16f)
                }
                ChatGlyph.Image -> {
                    path(8f to 5f, 8f to 3f, 21f to 3f, 21f to 16f, 19f to 16f)
                    drawRoundRect(tint, Offset(3f, 7f), Size(14f, 14f), CornerRadius(3f), style = stroke)
                    drawCircle(tint, 1.3f, Offset(7f, 11f), style = stroke)
                    path(4f to 18f, 8f to 14f, 11f to 17f, 14f to 13f, 17f to 16f)
                }
                ChatGlyph.Pause -> { line(8f, 5f, 8f, 19f); line(16f, 5f, 16f, 19f) }
                ChatGlyph.Play -> path(7f to 4f, 20f to 12f, 7f to 20f, 7f to 4f)
                ChatGlyph.Trash -> { path(6f to 7f, 7f to 21f, 17f to 21f, 18f to 7f); line(4f, 6f, 20f, 6f); path(9f to 6f, 9f to 3f, 15f to 3f, 15f to 6f); line(10f, 10f, 10f, 17f); line(14f, 10f, 14f, 17f) }
                ChatGlyph.Menu -> { line(4f, 7f, 20f, 7f); line(4f, 16f, 15f, 16f) }
                ChatGlyph.Queue -> { drawCircle(tint, 2f, Offset(5f, 7f), style = stroke); drawCircle(tint, 2f, Offset(5f, 17f), style = stroke); line(12f, 7f, 21f, 7f); line(12f, 17f, 21f, 17f) }
                ChatGlyph.NewChat -> { drawRoundRect(tint, Offset(4f, 4f), Size(16f, 16f), CornerRadius(4f), style = stroke); line(8f, 16f, 16f, 8f); path(12f to 8f, 16f to 8f, 16f to 12f) }
                ChatGlyph.Plus -> { line(5f, 12f, 19f, 12f); line(12f, 5f, 12f, 19f) }
                ChatGlyph.Mic -> { drawRoundRect(tint, Offset(9f, 3f), Size(6f, 12f), CornerRadius(3f), style = stroke); drawArc(tint, 0f, 180f, false, Offset(6f, 8f), Size(12f, 11f), style = stroke); line(12f, 19f, 12f, 22f) }
                ChatGlyph.Send -> { line(12f, 19f, 12f, 5f); path(6f to 11f, 12f to 5f, 18f to 11f) }
                ChatGlyph.Stop -> drawRoundRect(tint, Offset(7f, 7f), Size(10f, 10f), CornerRadius(2f))
                ChatGlyph.Attachment -> drawPath(Path().apply { moveTo(9f, 9f); lineTo(9f, 16f); cubicTo(9f, 20f, 15f, 20f, 15f, 16f); lineTo(15f, 6f); cubicTo(15f, 1f, 6f, 1f, 6f, 6f); lineTo(6f, 16f); cubicTo(6f, 24f, 19f, 24f, 19f, 16f); lineTo(19f, 7f) }, tint, style = stroke)
                ChatGlyph.Plugin -> { drawRoundRect(tint, Offset(5f, 8f), Size(14f, 10f), CornerRadius(3f), style = stroke); line(9f, 3f, 9f, 8f); line(15f, 3f, 15f, 8f); line(12f, 18f, 12f, 22f) }
                ChatGlyph.Close -> { line(6f, 6f, 18f, 18f); line(18f, 6f, 6f, 18f) }
                ChatGlyph.Code -> { path(7f to 6f, 2f to 12f, 7f to 18f); path(17f to 6f, 22f to 12f, 17f to 18f); line(14f, 6f, 10f, 18f) }
                ChatGlyph.HistoryCopy -> {
                    drawPath(Path().apply { moveTo(8f, 7f); lineTo(8f, 5f); quadraticTo(8f, 2f, 11f, 2f); lineTo(19f, 2f); quadraticTo(22f, 2f, 22f, 5f); lineTo(22f, 13f); quadraticTo(22f, 16f, 19f, 16f); lineTo(17f, 16f) }, tint, style = stroke)
                    drawRoundRect(tint, Offset(2f, 7f), Size(15f, 15f), CornerRadius(3.5f), style = stroke)
                }
                ChatGlyph.Copy -> { drawRoundRect(tint, Offset(8f, 7f), Size(12f, 14f), CornerRadius(2f), style = stroke); path(15f to 3f, 4f to 3f, 4f to 16f) }
                ChatGlyph.Search -> { drawCircle(tint, 6f, Offset(10f, 10f), style = stroke); line(15f, 15f, 21f, 21f) }
                ChatGlyph.File -> { path(6f to 3f, 14f to 3f, 19f to 8f, 19f to 21f, 5f to 21f, 5f to 3f, 6f to 3f); path(14f to 3f, 14f to 9f, 19f to 9f); line(9f, 13f, 15f, 13f); line(9f, 17f, 14f, 17f) }
                ChatGlyph.Check -> path(5f to 12f, 10f to 17f, 19f to 7f)
                ChatGlyph.Shield -> {
                    drawPath(Path().apply { moveTo(12f, 2f); cubicTo(14f, 2f, 17f, 4f, 20f, 5f); lineTo(20f, 11f); cubicTo(20f, 16f, 16f, 20f, 12f, 22f); cubicTo(8f, 20f, 4f, 16f, 4f, 11f); lineTo(4f, 5f); cubicTo(7f, 4f, 10f, 2f, 12f, 2f); close() }, tint, style = stroke)
                    path(8f to 12f, 11f to 15f, 16f to 9f)
                }
                ChatGlyph.Goal -> { drawCircle(tint, 9f, Offset(12f, 12f), style = stroke); drawCircle(tint, 5f, Offset(12f, 12f), style = stroke); line(12f, 12f, 21f, 3f); path(17f to 3f, 21f to 3f, 21f to 7f) }
                ChatGlyph.Settings -> {
                    val gear = Path()
                    repeat(8) { tooth ->
                        listOf(-22.5 to 7.5, -12.0 to 7.5, -10.0 to 10.0, 10.0 to 10.0, 12.0 to 7.5, 22.5 to 7.5).forEachIndexed { point, (offset, radius) ->
                            val angle = Math.toRadians(tooth * 45.0 + offset)
                            val x = 12f + (cos(angle) * radius).toFloat(); val y = 12f + (sin(angle) * radius).toFloat()
                            if (tooth == 0 && point == 0) gear.moveTo(x, y) else gear.lineTo(x, y)
                        }
                    }
                    gear.close(); drawPath(gear, tint, style = stroke); drawCircle(tint, 3f, Offset(12f, 12f), style = stroke)
                }
                ChatGlyph.Back -> { line(5f, 12f, 20f, 12f); path(11f to 6f, 5f to 12f, 11f to 18f) }
                ChatGlyph.Retry -> { drawArc(tint, 30f, 290f, false, Offset(4f, 4f), Size(16f, 16f), style = stroke); path(19f to 3f, 19f to 8f, 14f to 8f) }
                ChatGlyph.ChevronDown -> path(6f to 9f, 12f to 15f, 18f to 9f)
                ChatGlyph.ChevronRight -> path(9f to 6f, 15f to 12f, 9f to 18f)
                ChatGlyph.More -> { listOf(5f, 12f, 19f).forEach { drawCircle(tint, 1.3f, Offset(it, 12f)) } }
                ChatGlyph.Pin -> {
                    path(8f to 4f, 16f to 4f, 15f to 11f, 18f to 14f, 18f to 16f,
                        6f to 16f, 6f to 14f, 9f to 11f, 8f to 4f)
                    line(12f, 16f, 12f, 21f)
                }
                ChatGlyph.Folder -> {
                    drawPath(Path().apply {
                        moveTo(3f, 7f); quadraticTo(3f, 4f, 6f, 4f); lineTo(9f, 4f)
                        lineTo(12f, 6.5f); lineTo(18f, 6.5f); quadraticTo(21f, 6.5f, 21f, 9.5f)
                        lineTo(21f, 17f); quadraticTo(21f, 20f, 18f, 20f); lineTo(6f, 20f)
                        quadraticTo(3f, 20f, 3f, 17f); close()
                    }, tint, style = stroke)
                    line(3f, 11f, 21f, 11f)
                }
            }
        }
    }
}

/** Composer glyphs use the larger, stronger optical size visible in the Remote reference. */
@Composable internal fun ComposerIcon(glyph: ChatGlyph, description: String? = null, tint: Color = LocalContentColor.current) =
    ChatIcon(glyph, description, Modifier.size(26.dp), tint, strokeWidth = 2f)
