package dev.codex.mobile

import org.junit.Assert.*
import org.junit.Test

class RetainedHistoryWindowsTest {
    private fun history(id: String, text: String = "Synthetic result") = HistoryPage(1, id, listOf(Turn("turn", "completed", messages = listOf(Message("final", "assistant", text)))), revision = "history", observedAt = 1000)
    private fun window(id: String) = TimelineWindow(TimelinePage(1, id, "turn", listOf(TimelineEvent("event", "message", message = Message("event", "assistant", "Expanded source"))), revision = "window", observedAt = 1000))
    @Test fun parentHistoryAndBothWindowKindsAreConsumedIndependently() {
        val c = RetainedHistoryWindows(); val page = history("parent"); val events = window("parent"); val group = events.copy(current = true)
        assertTrue(c.rememberChild("parent", page, mapOf("turn" to events), mapOf("body" to group)))
        assertEquals(page, c.takeHistory("parent")); assertNull(c.takeHistory("parent"))
        assertEquals(mapOf("turn" to events, "group:body" to group), c.takeTimelines("parent")); assertNull(c.takeTimelines("parent"))
    }
    @Test fun refusedLargeChildPreservesThePreviouslyRetainedParent() {
        val c = RetainedHistoryWindows(); val page = history("parent")
        assertTrue(c.rememberChild("parent", page, emptyMap(), emptyMap()))
        assertFalse(c.rememberChild("large", history("large", "x".repeat(2 * 1024 * 1024)), emptyMap(), emptyMap()))
        assertEquals(page, c.takeHistory("parent")); assertNull(c.takeHistory("large"))
    }
    @Test fun branchAncestryTrimAndClearRemoveBothKindsOfRetainedState() {
        val c = RetainedHistoryWindows(); val parent = history("parent"); val discarded = history("discarded")
        c.rememberBranch("parent", parent, mapOf("turn" to window("parent")), emptyMap())
        c.rememberBranch("discarded", discarded, emptyMap(), mapOf("body" to window("discarded")))
        c.retainOnly(setOf("parent")); assertNull(c.takeHistory("discarded")); assertNull(c.takeTimelines("discarded"))
        assertEquals(parent, c.takeHistory("parent")); assertNotNull(c.takeTimelines("parent"))
        c.rememberBranch("parent", parent, emptyMap(), emptyMap()); c.clear()
        assertNull(c.takeHistory("parent")); assertNull(c.takeTimelines("parent"))
    }
}
