package dev.codex.mobile

import org.junit.Assert.*
import org.junit.Test

class ConversationFeedStateTest {
    private val saved = listOf("office", "home", "spare")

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
