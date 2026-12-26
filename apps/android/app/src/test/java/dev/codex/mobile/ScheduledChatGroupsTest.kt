package dev.codex.mobile

import org.junit.Assert.assertEquals
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test

class ScheduledChatGroupsTest {
    @Test fun identityPriorityAndLoadedRunsStayScoped() {
        val active = Chat("active", "Inspection", 10, "running", project = "Notes",
            automationId = "check", automationName = "Daily report")
        val waiting = active.copy(id = "waiting", phase = "waiting", queued = true, updatedAt = 5)
        val newest = active.copy(id = "latest", title = "Archive", updatedAt = 20, phase = "idle",
            automationName = "Renamed report", project = "Photos", projectId = "photos")
        val separate = newest.copy(id = "other", automationId = "other-task")
        val ordinary = newest.copy(id = "check", automationId = null, automationName = null)
        val blank = ordinary.copy(id = "blank", automationId = "  ")
        val priority = listOf(waiting, active)
        val recent = listOf(newest, active.copy(phase = "idle", title = "Stale"), separate, ordinary, blank, newest)
        val groups = groupChatRows("work", priority, recent)

        val task = groups.priority.single()
        assertEquals("check", task.automationId)
        assertEquals("work", task.origin)
        assertEquals(listOf(waiting, active, newest), task.runs)
        assertEquals("waiting", task.chat.phase)
        assertTrue(task.chat.queued)
        assertEquals(20L, task.chat.updatedAt)
        assertEquals("Renamed report", task.chat.automationName)
        assertNull(task.chat.project)
        assertEquals(listOf("other-task", null, null), groups.recent.map { it.automationId })
        assertEquals(listOf(separate, ordinary, blank), groups.recent.map { it.chat })

        val filtered = groupChatRows("work", priority, recent, "pHoToS")
        assertTrue(filtered.priority.isEmpty())
        assertEquals(listOf(newest), filtered.recent.first().runs)
        assertEquals(listOf(waiting, active), groupChatRows("work", priority, recent, "DAILY").priority.single().runs)
        assertTrue(groupChatRows("work", priority, recent, "stale").recent.isEmpty())
    }

    @Test fun aSavedLabelAloneCannotMatchAProjectSearch() {
        val saved = Chat("chat", "Notes", 1, "idle", project = "Photos")
        assertTrue(groupChatRows("work", emptyList(), listOf(saved), "photos").recent.isEmpty())
        assertTrue(saved.matchesCatalogQuery("notes"))
        assertTrue(saved.copy(projectId = "p").matchesCatalogQuery("photos"))
        assertTrue(saved.copy(automationName = "Weekly photos").matchesCatalogQuery("photos"))
    }

    @Test fun quickLimitCountsGroupsAfterFiltering() {
        val shared = Chat("same", "Shared", 100, "idle", automationId = "check", automationName = "Weekly")
        val runs = (1..15).map { shared.copy(id = "run-$it", updatedAt = 80L + it) }
        val ordinary = (1..10).map { Chat("other-$it", "Other", it.toLong(), "idle") }
        val a = CrossServerActiveSource("a", chats = listOf(shared.copy(phase = "running")),
            recent = listOf(shared) + runs, status = CrossServerActiveStatus.Available)
        val b = CrossServerActiveSource("b", recent = listOf(shared) + runs + ordinary,
            status = CrossServerActiveStatus.Available)
        val groups = groupQuickServerChatRows(listOf(a, b, b.copy(origin = "offline", status = CrossServerActiveStatus.Unavailable)))

        assertEquals("a", groups.priority.single().origin)
        assertEquals(16, groups.priority.single().runs.size)
        assertEquals(10, groups.recent.size)
        assertEquals("b", groups.recent.first().origin)
        assertEquals(listOf(shared) + runs.reversed(), groups.recent.first().runs)
        assertEquals("other-2", groups.recent.last().chat.id)
        val filtered = groupQuickServerChatRows(listOf(a, b)) { (_, chat) -> chat.id == "other-1" }
        assertTrue(filtered.priority.isEmpty())
        assertEquals(ordinary.first(), filtered.recent.single().chat)
    }
}
