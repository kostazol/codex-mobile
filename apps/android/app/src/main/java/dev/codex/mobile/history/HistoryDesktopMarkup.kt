package dev.codex.mobile

import kotlinx.serialization.SerializationException
import kotlinx.serialization.json.Json
import kotlinx.serialization.json.JsonObject
import kotlinx.serialization.json.JsonPrimitive

internal sealed interface HistoryDesktopMarkup {
    data class BrowserCompleted(val title: String) : HistoryDesktopMarkup
    data class CreatedThread(val threadId: String) : HistoryDesktopMarkup
    data object UnavailableVisualization : HistoryDesktopMarkup
}

private const val ThreadLinkPrefix = "codex://threads/"
private const val VisualizationStart = "\uE200visualize\uE202"
private const val VisualizationEnd = '\uE201'
private val threadIdPattern = Regex("[0-9a-fA-F]{8}(?:-[0-9a-fA-F]{4}){3}-[0-9a-fA-F]{12}")

internal fun isDesktopThreadId(value: String): Boolean = threadIdPattern.matches(value)

internal fun desktopThreadLink(value: String): String? {
    if (!value.startsWith(ThreadLinkPrefix)) return null
    return value.removePrefix(ThreadLinkPrefix).takeIf(::isDesktopThreadId)
}

internal fun historyDesktopMarkup(line: String): HistoryDesktopMarkup? {
    if (line.length > 8192 || line.any { it == '\n' || it == '\r' }) return null
    val body = line.trimStart(' ').trimEnd(' ', '\t')
    if (line.indexOfFirst { it != ' ' } !in 0..3) return null
    if (body.startsWith(VisualizationStart) && body.endsWith(VisualizationEnd)) {
        val payload = body.substring(VisualizationStart.length, body.lastIndex)
        val fields = try {
            Json.parseToJsonElement(payload) as? JsonObject ?: return null
        } catch (_: SerializationException) {
            return null
        }
        val path = fields["path"] as? JsonPrimitive ?: return null
        if (path.isString && path.content.isNotBlank() && path.content.length <= 4096 && path.content.none(Char::isISOControl)) {
            return HistoryDesktopMarkup.UnavailableVisualization
        }
        return null
    }
    if (line.length > 1024 || !body.endsWith('}')) return null
    val prefix = when {
        body.startsWith("::browser-complete{title=") -> "::browser-complete{title="
        body.startsWith("::created-thread{threadId=") -> "::created-thread{threadId="
        else -> return null
    }
    val literal = body.substring(prefix.length, body.lastIndex)
    if (literal.length < 2 || literal.first() != '"' || literal.last() != '"') return null
    val field = try {
        Json.parseToJsonElement(literal) as? JsonPrimitive ?: return null
    } catch (_: SerializationException) {
        return null
    }
    val value = field.content
    return when {
        prefix == "::browser-complete{title=" && value.isNotBlank() && value.length <= 256 && value.none(Char::isISOControl) ->
            HistoryDesktopMarkup.BrowserCompleted(value)
        prefix == "::created-thread{threadId=" && isDesktopThreadId(value) -> HistoryDesktopMarkup.CreatedThread(value)
        else -> null
    }
}
