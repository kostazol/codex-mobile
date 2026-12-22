package dev.codex.mobile

import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Test

class EncryptedStoreSplitTest {
    @Test fun splitAndMergeIsolateDisposableReadCacheFromDurableState() {
        val snapshot = Snapshot(
            HistoryPage(1, "chat-1", listOf(Turn("t-1", "completed", messages = listOf(Message("m-1", "user", "hi", truncated = false)))), null, "rev-1", 10L),
            storedAt = 100L,
            projectionVersion = HISTORY_PROJECTION_VERSION,
        )
        val original = SavedState(
            serverUrl = "https://pc.example.com",
            drafts = mapOf("chat-1" to "keep me"),
            snapshots = mapOf("chat-1" to snapshot),
        )
        val (durable, cache) = splitPrivateState(original)
        assertEquals("https://pc.example.com", durable.serverUrl)
        assertEquals(mapOf("chat-1" to "keep me"), durable.drafts)
        assertTrue(durable.snapshots.isEmpty())
        assertTrue(durable.activities.isEmpty())
        assertTrue(durable.projectCatalogs.isEmpty())
        assertTrue(durable.timelines.isEmpty())
        assertEquals(mapOf("chat-1" to snapshot), cache.snapshots)

        val roundTrippedCache = decodeReadCache(encodeReadCache(cache))
        val restored = mergePrivateState(durable, roundTrippedCache)
        assertEquals(original, restored)
    }

    @Test fun mergePreservesLegacyEmbeddedSnapshotsWhenSeparateCacheIsMissing() {
        val legacySnapshot = Snapshot(
            HistoryPage(1, "chat-1", emptyList(), null, "rev-legacy", 10L),
            storedAt = 100L,
            projectionVersion = HISTORY_PROJECTION_VERSION,
        )
        val legacy = SavedState(serverUrl = "https://pc.example.com", snapshots = mapOf("chat-1" to legacySnapshot))
        assertEquals(legacy, mergePrivateState(legacy, null))
        assertEquals(legacy, mergePrivateState(legacy, SavedReadCache()))
    }
}
