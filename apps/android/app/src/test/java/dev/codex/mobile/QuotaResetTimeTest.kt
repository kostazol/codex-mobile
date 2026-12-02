package dev.codex.mobile

import org.junit.Assert.*
import org.junit.Test

class QuotaResetTimeTest {
    private val now = 1_800_000_000_000L
    private fun remaining(days: Long = 0, hours: Int = 0, minutes: Int = 0) = QuotaResetTime(QuotaResetUnit.REMAINING, days, hours, minutes)
    @Test fun countdownUsesSourceTimeAndMonotonicAgeEvenWhenDeviceWallClockDiffers() {
        val received = 50_000_000_000L
        assertEquals(now + 35_000, statusObservationNow(now, received, received + 35_000_000_000))
        assertEquals(remaining(3), quotaResetTime(now + 3 * 86_400_000L, statusObservationNow(now, received, received + 2_000_000_000)))
    }
    @Test fun elapsedTimeCannotUnderflowOrOverflowTheObservationClock() {
        assertEquals(now, statusObservationNow(now, 1000, 999))
        assertEquals(Long.MAX_VALUE, statusObservationNow(Long.MAX_VALUE, 0, 1_000_000))
    }
    @Test fun displayedDaysComeFromTheActualResetDeadline() {
        assertEquals(remaining(3), quotaResetTime(now + 3 * 86_400_000L, now))
        assertEquals(remaining(3, minutes = 1), quotaResetTime(now + 3 * 86_400_000L + 1, now))
        assertEquals(remaining(2), quotaResetTime(now + 3 * 86_400_000L, now + 86_400_000L))
    }
    @Test fun shortDeadlinesUseHoursAndMinutesRatherThanZeroDays() {
        assertEquals(remaining(hours = 1, minutes = 1), quotaResetTime(now + 3_600_001, now))
        assertEquals(remaining(minutes = 1), quotaResetTime(now + 1, now))
        assertEquals(remaining(hours = 1), quotaResetTime(now + 3_599_999, now))
    }
    @Test fun detailedCountdownRetainsAllPartsOfTheReportedInterval() {
        val reset = now + 4 * 86_400_000L + 11 * 3_600_000L + 16 * 60_000L
        assertEquals(remaining(4, 11, 16), quotaResetTime(reset, now))
        assertEquals(remaining(4, 11, 15), quotaResetTime(reset, now + 60_000))
    }
    @Test fun minuteRoundingCarriesIntoHoursAndDaysWithoutDiscardingTheRemainder() {
        assertEquals(remaining(1), quotaResetTime(now + 86_399_999, now))
        assertEquals(remaining(1, 1, 1), quotaResetTime(now + 90_000_001, now))
    }
    @Test fun missingDeadlineIsUnknownAndNeverAFabricatedWeeklyPeriod() {
        for (reset in listOf(null, 0L, -1L)) assertEquals(QuotaResetUnit.UNKNOWN, quotaResetTime(reset, now).unit)
    }
    @Test fun elapsedDeadlineWaitsForServerConfirmationInsteadOfShowingARecoveredBalance() {
        for (reset in listOf(now - 1, now)) assertEquals(QuotaResetUnit.PENDING, quotaResetTime(reset, now).unit)
    }
    @Test fun extremeTimestampCannotOverflowDuringRounding() {
        val reset = quotaResetTime(Long.MAX_VALUE, 0)
        assertEquals(QuotaResetUnit.REMAINING, reset.unit)
        assertTrue(reset.days > 0)
        assertTrue(reset.hours in 0..23)
        assertTrue(reset.minutes in 0..59)
    }
}
