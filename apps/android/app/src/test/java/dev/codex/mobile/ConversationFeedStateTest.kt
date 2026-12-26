package dev.codex.mobile

import org.junit.Assert.*
import org.junit.Test

class ConversationFeedStateTest {
    private val saved = listOf("office", "home", "spare")

    @Test fun updatesAContinuedWindowWithoutReintroducingRemovedChatsOrOverwritingTheirActivity() {
        val prior = chat("old", 3).copy(projectId = "a", project = "Alpha", phase = "running", queued = true)
        val retired = chat("retired", 2)
        val other = chat("outside", 1)
        val window = ChatPage(1, emptyList(), listOf(prior, retired, other), "page-three", "old", 1, "observed")
        val head = window.copy(recent = listOf(chat("new", 5)), nextCursor = "page-two", revision = "fresh")
        val continued = window.refreshHead(head, continued = true)
        assertEquals("page-three", continued.nextCursor)
        assertEquals(head, window.refreshHead(head, continued = false))
        val moved = prior.copy(project = "Beta", projectId = "b", phase = "unknown", queued = false)
        val reply = head.copy(recent = listOf(moved), nextCursor = null)
        val ids = listOf(prior.id, retired.id)
        val updated = continued.reconcileRows(ids, reply, null, null)
        assertEquals(listOf("new", "old", "outside"), updated.recent.map(Chat::id))
        assertEquals(prior.copy(project = "Beta", projectId = "b"), updated.recent[1])
        assertEquals("page-three", updated.nextCursor)
        assertFalse(continued.reconcileRows(ids, reply, "a", null).recent.any { it.id == prior.id })
        assertFalse(continued.reconcileRows(ids, reply, PROJECTLESS_FILTER, null).recent.any { it.id == prior.id })
        assertFalse(continued.reconcileRows(ids, reply, null, "Alpha").recent.any { it.id == prior.id })
        assertEquals(reply, continued.refreshHead(reply, continued = true))
    }

    @Test fun visibleRowsTakePriorityWithinTheBatchLimit() {
        val window = ChatPage(1, emptyList(), (1..80).map { chat("row-$it", it.toLong()) },
            revision = "catalog", observedAt = 1, activityCoverage = "observed")
        val ids = window.lookupIds(listOf("row-79", "row-78", "row-79", "missing"))
        assertEquals(listOf("row-79", "row-78"), ids.take(2))
        assertFalse("missing" in ids)
        assertEquals(50, ids.size)
        assertEquals(ids.distinct(), ids)
    }

    @Test fun unknownAndLabelOnlyResultsDoNotConfirmEitherFolder() {
        val unknown = chat("old", 2)
        val window = ChatPage(1, emptyList(), listOf(unknown), revision = "scope", observedAt = 1, activityCoverage = "observed")
        val ids = listOf(unknown.id)
        for (row in listOf(unknown, unknown.copy(project = "Old name"))) {
            val reply = window.copy(recent = listOf(row))
            assertTrue(window.reconcileRows(ids, reply, "project", null).recent.isEmpty())
            assertTrue(window.reconcileRows(ids, reply, PROJECTLESS_FILTER, null).recent.isEmpty())
            assertEquals(row, window.reconcileRows(ids, reply, null, null).recent.single())
        }
        val explicit = window.copy(recent = listOf(unknown.copy(projectMembershipKnown = true)))
        assertTrue(window.reconcileRows(ids, explicit, PROJECTLESS_FILTER, null).recent.single().projectMembershipKnown)
    }

    @Test fun currentNamesOverrideStoredPinsAndOnlyACompleteListExcludesDeletedPins() {
        val pins = listOf(Project("b", "Old"), Project("p", "Other page"))
        val renamed = Project("b", "New")
        val first = Project("a", "A")
        val page = ProjectPage(1, listOf(first, renamed), "more", "projects", 1)
        assertEquals(listOf(renamed, pins.last(), first), visibleProjects(pins, page, ""))
        assertEquals(listOf(renamed, first), visibleProjects(pins, page.copy(nextCursor = null), ""))
        assertEquals(pins, visibleProjects(pins, null, ""))
    }


    @Test fun projectsChooseNewestAvailableSourceBeforeGroupingWithSavedOrderTies() {
        val sources = mapOf(
            "home" to source("home", recent = listOf(chat("same", 70))),
            "office" to source("office", priority = listOf(chat("same", 5)), recent = listOf(chat("same", 80))),
            "spare" to source("spare", recent = listOf(chat("older", 80)))
        )
        assertEquals("office", newestProjectSource(saved, null, sources))
        assertEquals("spare", newestProjectSource(saved, "spare", sources))
        assertEquals("home", newestProjectSource(listOf("home", "spare"), null,
            sources + ("spare" to source("spare", priority = listOf(chat("same", 70))))))
    }

    @Test fun projectsUseKnownReachabilityThenSavedOrderWithoutTimestamps() {
        val sources = mapOf("spare" to source("spare", recent = listOf(chat("missing", 0))))
        assertEquals("spare", newestProjectSource(saved, null, sources))
        assertEquals("office", newestProjectSource(saved, "office", sources))
        assertEquals("office", newestProjectSource(saved, null, emptyMap()))
        assertNull(newestProjectSource(emptyList(), null, emptyMap()))
    }

    @Test fun searchContinuationKeepsEarlierMatchesAndDeduplicatesPriority() {
        val priority = chat("priority", 10)
        val first = ChatPage(1, listOf(priority), emptyList(), "scan", "first", 10, "observed", "partial")
        val empty = first.copy(priority = emptyList(), nextCursor = "next")
        val last = first.copy(priority = emptyList(), recent = listOf(priority, chat("match", 1)),
            nextCursor = null, searchCoverage = "complete")
        val result = appendChatFeed(appendChatFeed(first, empty), last)
        assertEquals(listOf("priority"), result.priority.map(Chat::id))
        assertEquals(listOf("match"), result.recent.map(Chat::id))
        assertEquals("complete", result.searchCoverage)
        assertNull(result.nextCursor)
    }

    private fun chat(id: String, updated: Long) = Chat(id, id, updated, "idle")
    private fun source(origin: String, priority: List<Chat> = emptyList(), recent: List<Chat> = emptyList()) =
        CrossServerActiveSource(origin, priority, CrossServerActiveStatus.Available, recent = recent)
}
