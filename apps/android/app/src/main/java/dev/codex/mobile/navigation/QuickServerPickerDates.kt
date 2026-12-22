package dev.codex.mobile

import java.time.Instant
import java.time.LocalDate
import java.time.YearMonth
import java.time.ZoneId
import java.time.temporal.ChronoUnit

internal sealed interface ChatDateGroup {
    data object Today : ChatDateGroup
    data object Yesterday : ChatDateGroup
    data object Previous7Days : ChatDateGroup
    data object Previous30Days : ChatDateGroup
    data class Month(val value: YearMonth) : ChatDateGroup
    data object Older : ChatDateGroup
}

internal fun chatDateGroup(updatedAt: Long, today: LocalDate, zone: ZoneId): ChatDateGroup {
    if (updatedAt <= 0) return ChatDateGroup.Older
    val updated = Instant.ofEpochMilli(updatedAt).atZone(zone).toLocalDate()
    val daysAgo = ChronoUnit.DAYS.between(updated, today)
    return when {
        daysAgo <= 0 -> ChatDateGroup.Today
        daysAgo == 1L -> ChatDateGroup.Yesterday
        daysAgo <= 7 -> ChatDateGroup.Previous7Days
        daysAgo <= 30 -> ChatDateGroup.Previous30Days
        else -> ChatDateGroup.Month(YearMonth.from(updated))
    }
}
