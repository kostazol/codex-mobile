package dev.codex.mobile

import java.time.LocalTime

internal data class PushQuietHours(
    val enabled: Boolean = false,
    val start: LocalTime = LocalTime.of(22, 0),
    val end: LocalTime = LocalTime.of(7, 0),
) {
    fun isQuietAt(time: LocalTime): Boolean {
        if (!enabled || start == end) return false
        return if (start < end) time >= start && time < end else time >= start || time < end
    }
}
