package dev.codex.mobile

import org.junit.Assert.*
import org.junit.Test

class ScheduledTaskScheduleTest {
    @Test fun editorMatchesUtf16LimitsAndControlRules() {
        val pair = "\uD83D\uDD52"
        assertTrue(validScheduledTaskName(pair.repeat(60)))
        assertFalse(validScheduledTaskName(pair.repeat(60) + "a"))
        assertFalse(validScheduledTaskName("Daily\tcheck"))
        assertFalse(validScheduledTaskName("Daily\u0085check"))
        assertFalse(validScheduledTaskName(" "))
        assertTrue(validScheduledTaskPrompt(pair.repeat(5_000)))
        assertFalse(validScheduledTaskPrompt("a" + pair.repeat(5_000)))
        assertTrue(validScheduledTaskPrompt("Read\n\tthen report."))
        assertFalse(validScheduledTaskPrompt("Read\u0000then report."))
        assertFalse(validScheduledTaskPrompt(" \n"))
    }

    @Test fun missingReceiptAfterDispatchRequiresReconciliation() {
        for (code in listOf("operation_storage_unavailable", null, "proxy_error")) {
            val failure = ApiFailure(503, "Unavailable", retryable = true, code = code)
            assertEquals(R.string.task_uncertain, scheduledTaskError(failure, mutation = true))
            assertEquals(R.string.task_unavailable, scheduledTaskError(failure))
        }
        for (code in listOf("source_busy", "pairing_unavailable", "automations_unavailable")) {
            assertEquals(R.string.task_unavailable,
                scheduledTaskError(ApiFailure(503, "Unavailable", code = code), mutation = true))
        }
    }

    @Test fun anEverydayTaskUsesThePcClockWithoutPhoneTimeZoneConversion() {
        val daily = "FREQ=WEEKLY;BYDAY=MO,TU,WE,TH,FR,SA,SU;BYHOUR=9;BYMINUTE=0"
        assertEquals(daily, TaskScheduleForm().rule(null))
        val form = TaskScheduleForm.parse(daily)
        assertEquals(TaskFrequency.Weekly, form.frequency)
        assertEquals("09", form.hour)
        assertEquals("00", form.minute)
        assertEquals(daily, form.rule(daily))
        assertEquals("FREQ=WEEKLY;BYDAY=MO,WE,SU;BYHOUR=23;BYMINUTE=59",
            form.copy(days = setOf("SU", "MO", "WE"), hour = "23", minute = "59").rule(daily))
    }

    @Test fun editingOnlyInstructionsKeepsOriginalOrderPaddingAndOptionalPrefix() {
        val rule = "RRULE:BYHOUR=00;INTERVAL=1;BYMINUTE=05;BYDAY=FR,MO;FREQ=WEEKLY"
        val form = TaskScheduleForm.parse(rule)
        assertEquals(setOf("MO", "FR"), form.days)
        assertEquals("00", form.hour)
        assertEquals("05", form.minute)
        assertEquals(rule, form.copy(minute = "5").rule(rule))
        assertEquals("FREQ=WEEKLY;BYDAY=MO,FR;BYHOUR=0;BYMINUTE=6", form.copy(minute = "06").rule(rule))
        assertEquals("FREQ=HOURLY;INTERVAL=1", form.copy(frequency = TaskFrequency.Hourly).rule(rule))
    }

    @Test fun complexOrMalformedSchedulesAreOpaqueUntilReplaced() {
        val base = "FREQ=WEEKLY;BYDAY=TU;BYHOUR=9;BYMINUTE=30"
        for (rule in listOf("FREQ=MONTHLY;BYDAY=1MO", "FREQ=HOURLY;BYMINUTE=15", "FREQ=HOURLY;INTERVAL=25",
            "FREQ=WEEKLY;BYDAY=TU;BYHOUR=9", "$base;BYMINUTE=45", "$base;COUNT=4", "$base;INTERVAL=2",
            base.replace("TU", "FOO"), base.replace("TU", "TU,TU"), base.replace("9", "8,9"), "custom", "")) {
            val form = TaskScheduleForm.parse(rule)
            assertEquals(rule, TaskFrequency.Original, form.frequency)
            assertEquals(rule, form.rule(rule))
            assertEquals("FREQ=HOURLY;INTERVAL=6", form.copy(frequency = TaskFrequency.Hourly, interval = "6").rule(rule))
        }
    }

    @Test fun hourlyIntervalsFromOneToTwentyFourAreEditableWithoutRounding() {
        assertEquals("FREQ=HOURLY", TaskScheduleForm.parse("FREQ=HOURLY").rule("FREQ=HOURLY"))
        for (hours in 1..24) {
            val rule = "FREQ=HOURLY;INTERVAL=$hours"
            val form = TaskScheduleForm.parse(rule)
            assertEquals(TaskFrequency.Hourly, form.frequency)
            assertEquals(hours.toString(), form.interval)
            assertEquals(rule, form.rule(null))
        }
    }

    @Test fun invalidControlsNeverFallBackToPreviousSchedule() {
        val form = TaskScheduleForm()
        val previous = form.rule(null)
        assertNull(form.copy(days = emptySet()).rule(previous))
        assertNull(form.copy(days = setOf("XX")).rule(previous))
        for (value in listOf("", "-1", "x", "24", "99", "123")) assertNull(form.copy(hour = value).rule(previous))
        for (value in listOf("", "60", "+2", "000")) assertNull(form.copy(minute = value).rule(previous))
        for (value in listOf("", "0", "25", "-2", "1.5")) {
            assertNull(form.copy(frequency = TaskFrequency.Hourly, interval = value).rule(previous))
        }
    }
}
