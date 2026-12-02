package dev.codex.mobile

import org.junit.Assert.*
import org.junit.Test

class ReadingPositionRepositoryTest {
    private fun repository() = PrivateStateRepository(object : PrivateStore {
        override suspend fun load() = SavedState()
        override suspend fun save(value: SavedState) {}
    }, { 1000 })

    @Test fun onlySelectedAndRetainedParentsKeepBoundedDisclosuresAndPositions() {
        val repository = repository()
        repository.value = SavedState(selectedId = "child", parentChats = listOf(ParentChat(Chat("parent", "Parent", 1, "running"))))
        assertNull(repository.rememberReadingPosition("stranger", 1, 1, false, null, null))
        val groups = (1..25).map { "work:$it" } + listOf("invalid", "work:25", "work:" + "x".repeat(1280))
        val stored = repository.rememberReadingPosition("parent", 99999, -1, false, "a".repeat(1400), groups)!!
        assertEquals(10000, stored.index); assertEquals(0, stored.offset); assertEquals(1280, stored.anchorKey?.length)
        assertEquals((6..25).map { "work:$it" }, stored.expandedWork)
        assertNull(repository.rememberReadingPosition("parent", 10000, 0, false, stored.anchorKey, null))
        for (n in 1..21) {
            repository.value = repository.value.copy(selectedId = "chat-$n")
            repository.rememberReadingPosition("chat-$n", 1, 10, true, null, null)
        }
        assertEquals(20, repository.value.historyPositions.size)
        assertFalse(repository.value.historyPositions.containsKey("parent")); assertFalse(repository.value.historyPositions.containsKey("chat-1"))
    }

    @Test fun restoreRetainsKeyedAnchorsAndAccountsForSeparateLiveAndOlderRows() {
        val repository = repository()
        val page = HistoryPage(1, "chat", listOf(Turn("turn", "completed", messages = emptyList())), nextCursor = "older", revision = "page", observedAt = 1000)
        val activity = ActivityPage(1, "chat", "separate-turn", "running", listOf(ActivityItem("work", "tool", "Terminal", "Synthetic", "running")), revision = "activity", observedAt = 1000)
        val position = HistoryPosition(2, 50, false)
        repository.value = SavedState(historyPositions = mapOf("chat" to position), activities = mapOf("chat" to ActivitySnapshot(activity, 1000)))
        assertEquals(position, repository.readingPosition("chat", page))
        assertEquals(HistoryPosition(), repository.readingPosition("chat", page.copy(nextCursor = null)))
        val keyed = position.copy(index = 9999, anchorKey = "message:stable")
        repository.value = repository.value.copy(historyPositions = mapOf("chat" to keyed))
        assertEquals(keyed, repository.readingPosition("chat", page.copy(nextCursor = null)))
        assertEquals(HistoryPosition(), repository.readingPosition("chat", null))
    }
}
