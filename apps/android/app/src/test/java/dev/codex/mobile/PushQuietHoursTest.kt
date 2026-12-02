package dev.codex.mobile

import java.time.LocalTime
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test

class PushQuietHoursTest {
    @Test fun sameDayWindowIncludesStartAndExcludesEnd() {
        val hours = PushQuietHours(enabled = true, start = LocalTime.of(9, 15), end = LocalTime.of(17, 45))

        assertFalse(hours.isQuietAt(LocalTime.of(9, 14, 59)))
        assertTrue(hours.isQuietAt(LocalTime.of(9, 15)))
        assertTrue(hours.isQuietAt(LocalTime.of(17, 44, 59)))
        assertFalse(hours.isQuietAt(LocalTime.of(17, 45)))
        assertFalse(hours.isQuietAt(LocalTime.MIDNIGHT))
    }

    @Test fun overnightWindowWrapsAcrossMidnight() {
        val hours = PushQuietHours(enabled = true)

        assertFalse(hours.isQuietAt(LocalTime.of(21, 59, 59)))
        assertTrue(hours.isQuietAt(LocalTime.of(22, 0)))
        assertTrue(hours.isQuietAt(LocalTime.MIDNIGHT))
        assertTrue(hours.isQuietAt(LocalTime.of(6, 59, 59)))
        assertFalse(hours.isQuietAt(LocalTime.of(7, 0)))
    }

    @Test fun disabledAndEqualBoundariesDoNotMute() {
        val disabled = PushQuietHours()
        val boundary = LocalTime.of(22, 0)
        val equal = PushQuietHours(enabled = true, start = boundary, end = boundary)

        assertFalse(disabled.isQuietAt(LocalTime.MIDNIGHT))
        assertFalse(equal.isQuietAt(boundary))
        assertFalse(equal.isQuietAt(LocalTime.MIDNIGHT))
    }
}
