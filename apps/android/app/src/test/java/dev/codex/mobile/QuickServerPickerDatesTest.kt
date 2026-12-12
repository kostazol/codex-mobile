package dev.codex.mobile

import java.time.Instant
import java.time.LocalDate
import java.time.YearMonth
import java.time.ZoneId
import java.time.ZoneOffset
import org.junit.Assert.assertEquals
import org.junit.Test

class QuickServerPickerDatesTest {
    @Test fun recentGroupsIncludeTheirLastCalendarDayAndTolerateClockSkew() {
        val today = LocalDate.of(2026, 1, 2)
        fun group(daysAgo: Long) = chatDateGroup(
            today.minusDays(daysAgo).atStartOfDay(ZoneOffset.UTC).toInstant().toEpochMilli(), today, ZoneOffset.UTC
        )

        assertEquals(ChatDateGroup.Today, group(-1))
        assertEquals(ChatDateGroup.Today, group(0))
        assertEquals(ChatDateGroup.Yesterday, group(1))
        assertEquals(ChatDateGroup.Previous7Days, group(2))
        assertEquals(ChatDateGroup.Previous7Days, group(7))
        assertEquals(ChatDateGroup.Previous30Days, group(8))
        assertEquals(ChatDateGroup.Previous30Days, group(30))
        assertEquals(ChatDateGroup.Month(YearMonth.of(2025, 12)), group(31))
    }

    @Test fun olderActivityUsesLocalCalendarMonthAndYear() {
        val today = LocalDate.of(2026, 12, 12)
        val zone = ZoneId.of("Asia/Krasnoyarsk")
        val newYear = Instant.parse("2025-12-31T17:00:00Z").toEpochMilli()
        assertEquals(ChatDateGroup.Month(YearMonth.of(2025, 12)), chatDateGroup(newYear - 1, today, zone))
        assertEquals(ChatDateGroup.Month(YearMonth.of(2026, 1)), chatDateGroup(newYear, today, zone))
        assertEquals(ChatDateGroup.Month(YearMonth.of(2025, 12)), chatDateGroup(newYear, today, ZoneOffset.UTC))
    }

    @Test fun missingActivityDatesDoNotInventACalendarMonth() {
        val today = LocalDate.of(2026, 12, 12)
        assertEquals(ChatDateGroup.Older, chatDateGroup(0, today, ZoneOffset.UTC))
        assertEquals(ChatDateGroup.Older, chatDateGroup(-1, today, ZoneOffset.UTC))
    }

    @Test fun thePhoneTimeZoneDeterminesTheExactMidnightBoundary() {
        val today = LocalDate.of(2026, 12, 12)
        val zone = ZoneId.of("Asia/Krasnoyarsk")
        val midnight = Instant.parse("2026-12-11T17:00:00Z").toEpochMilli()
        assertEquals(ChatDateGroup.Yesterday, chatDateGroup(midnight - 1, today, zone))
        assertEquals(ChatDateGroup.Today, chatDateGroup(midnight, today, zone))
        assertEquals(ChatDateGroup.Yesterday, chatDateGroup(midnight, today, ZoneOffset.UTC))
    }

    @Test fun daylightSavingChangesKeepShortAndLongDaysInYesterday() {
        val zone = ZoneId.of("America/New_York")
        for (day in listOf(LocalDate.of(2024, 3, 10), LocalDate.of(2024, 11, 3))) {
            val start = day.atStartOfDay(zone).toInstant().toEpochMilli()
            val today = day.plusDays(1)
            assertEquals(ChatDateGroup.Yesterday, chatDateGroup(start, today, zone))
            assertEquals(ChatDateGroup.Previous7Days, chatDateGroup(start - 1, today, zone))
        }
    }
}
