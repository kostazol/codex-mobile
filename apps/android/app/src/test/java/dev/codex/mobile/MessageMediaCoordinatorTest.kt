package dev.codex.mobile

import kotlinx.coroutines.*
import kotlinx.coroutines.test.advanceTimeBy
import kotlinx.coroutines.test.runCurrent
import kotlinx.coroutines.test.runTest
import org.junit.Assert.*
import org.junit.Test

private fun mediaAccess(api: MobileApi) = object : AuthorizedSession {
    override suspend fun <T> authorized(block: suspend MobileApi.(String) -> T) = block(api, "synthetic")
}
private fun mediaDescriptor(target: MessageMediaTarget) = MessageAttachment(target.attachmentId, "source-item", "synthetic.png", "image", "image/png", true)

@OptIn(ExperimentalCoroutinesApi::class)
class MessageMediaCoordinatorTest {
    @Test fun twoLoadsAndPinnedPreviewRespectTheSixteenMiBVolatileBudget() = runTest {
        var active = 0; var peak = 0; var reads = 0
        val api = object : OwnedHistoryApi() {
            override suspend fun messageMedia(token: String, id: String, turnId: String, itemId: String, attachmentId: String): MessageMediaBody {
                reads++; active++; peak = maxOf(peak, active)
                try { delay(10); return MessageMediaBody(ByteArray(MAX_MESSAGE_MEDIA_BYTES), "image/png") } finally { active-- }
            }
        }
        val c = MessageMediaCoordinator(mediaAccess(api), backgroundScope, { MessageMediaContext("old", true, true) }, ::mediaDescriptor, {}, {})
        c.activate(); c.preview("turn", "message", "one"); c.request("turn", "message", "two"); c.request("turn", "message", "three")
        runCurrent(); assertEquals(2, reads); advanceTimeBy(25); runCurrent()
        assertEquals(3, reads); assertEquals(2, peak)
        assertEquals(MAX_MESSAGE_MEDIA_CACHE_BYTES, c.state.value.entries.values.sumOf { it.body?.bytes?.size ?: 0 })
        assertNotNull(c.state.value.entries[MessageMediaTarget("old", "turn", "message", "one")]?.body)
        assertNotNull(c.state.value.entries[MessageMediaTarget("old", "turn", "message", "two")]?.error)
        c.clear(); assertTrue(c.state.value.entries.isEmpty()); assertFalse(c.state.value.active)
    }

    @Test fun retiredBytesOrErrorsCannotEnterTheNewReadingOwner() = runTest {
        for (failing in listOf(false, true)) {
            val release = CompletableDeferred<Unit>(); var selected = "old"
            val api = object : OwnedHistoryApi() {
                override suspend fun messageMedia(token: String, id: String, turnId: String, itemId: String, attachmentId: String): MessageMediaBody {
                    if (id == "old") { withContext(NonCancellable) { release.await() }; if (failing) throw ApiFailure(503, "Synthetic retired read", true) }
                    return MessageMediaBody(byteArrayOf(if (id == "old") 1 else 2), "image/png")
                }
            }
            val c = MessageMediaCoordinator(mediaAccess(api), backgroundScope, { MessageMediaContext(selected, true, true) }, ::mediaDescriptor, { fail("Old revocation must not clear a new owner") }, {})
            try {
                c.activate(); c.request("turn", "message", "image"); runCurrent()
                c.clear(); selected = "new"; c.activate(); c.request("turn", "message", "image"); runCurrent()
                val expected = c.state.value.entries.getValue(MessageMediaTarget("new", "turn", "message", "image"))
                release.complete(Unit); runCurrent()
                assertEquals(1, c.state.value.entries.size); assertEquals(expected, c.state.value.entries.values.single()); assertArrayEquals(byteArrayOf(2), expected.body?.bytes)
            } finally { release.complete(Unit); c.clear(); runCurrent() }
        }
    }

    @Test fun currentMediaRevocationCompletesSuspendingCleanupWithoutCancellingItself() = runTest {
        val api = object : OwnedHistoryApi() {
            override suspend fun messageMedia(token: String, id: String, turnId: String, itemId: String, attachmentId: String): MessageMediaBody = throw ApiFailure(401, "Synthetic current revocation", code = "device_revoked")
        }
        var cleaned = false; lateinit var c: MessageMediaCoordinator
        c = MessageMediaCoordinator(mediaAccess(api), backgroundScope, { MessageMediaContext("old", true, true) }, ::mediaDescriptor, {
            c.clear(currentCoroutineContext()[Job]); delay(1); cleaned = true
        }, {})
        c.activate(); c.preview("turn", "message", "image"); runCurrent(); advanceTimeBy(2); runCurrent()
        assertTrue(cleaned); assertTrue(c.state.value.entries.isEmpty()); assertNull(c.state.value.preview); assertFalse(c.state.value.active)
    }
}
