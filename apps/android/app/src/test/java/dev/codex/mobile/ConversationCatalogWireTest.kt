package dev.codex.mobile

import kotlinx.coroutines.CoroutineStart
import kotlinx.coroutines.cancelAndJoin
import kotlinx.coroutines.launch
import kotlinx.coroutines.test.runTest
import org.junit.Assert.assertFalse
import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Test

class ConversationCatalogWireTest {
    @Test fun changingSourceRetriesOnlyTheFirstPageOnceWithoutItsOldRevision() = runTest {
        val changed = ApiFailure(409, "Retry", retryable = true, code = "source_changed")
        for (old in listOf("etag", null)) {
            val sent = mutableListOf<String?>()
            val result = readCatalogPage(null, old) {
                sent.add(it)
                if (sent.size == 1) throw changed
                "current"
            }
            assertEquals("current", result)
            assertEquals(listOf(old, null), sent)
        }
        for ((cursor, error) in listOf(null to changed, "next" to changed,
            null to ApiFailure(409, "Authorization changed", code = "source_changed"),
            null to ApiFailure(409, "Expired", true, "project_snapshot_expired"),
            null to ApiFailure(503, "Unavailable", true, "source_changed"))) {
            var calls = 0
            val failure = runCatching { readCatalogPage<Unit>(cursor, null) { calls++; throw error } }
            assertTrue(failure.exceptionOrNull() === error)
            assertEquals(if (cursor == null && error === changed) 2 else 1, calls)
        }
    }

    @Test fun leavingACatalogDuringBackoffCancelsTheRetry() = runTest {
        var calls = 0
        val read = launch(start = CoroutineStart.UNDISPATCHED) {
            readCatalogPage<Unit>(null, null) { calls++; throw ApiFailure(409, "Retry", true, "source_changed") }
        }
        read.cancelAndJoin()
        assertEquals(1, calls)
    }

    @Test fun catalogFreshnessSurvivesPersistenceAndLegacyPagesStillDecode() {
        fun body(state: String) = """
            {"schemaVersion":1,"priority":[],"recent":[],$state
             "revision":"fixture","observedAt":1,"activityCoverage":"observed"}
        """.trimIndent()
        val previous = body(""""catalogState":"refreshing",""")
        val page = decodeWireChatPage(previous)
        assertTrue(page.refreshing)
        assertTrue(WireJson.decodeFromString<ChatPage>(WireJson.encodeToString(ChatPage.serializer(), page)).refreshing)
        assertFalse(decodeWireChatPage(body("")).refreshing)
        assertFalse(decodeWireChatPage(body(""""catalogState":null,""")).refreshing)
        assertFalse(decodeWireChatPage(body(""""catalogState":"current",""")).refreshing)
        assertTrue(runCatching { decodeWireChatPage(body(""""catalogState":"unrecognized",""")) }.isFailure)
        assertTrue(runCatching { decodeChatLookup(previous, listOf("seen")) }.isFailure)
    }

    @Test fun metadataLookupRejectsForeignRowsDuplicatesAndPartialCatalogs() {
        fun lookup(rows: String, cursor: String = "") = decodeChatLookup("""
            {"schemaVersion":1,"priority":[],"recent":[$rows],$cursor
             "revision":"fixture","observedAt":1,"activityCoverage":"observed"}
        """.trimIndent(), listOf("known"))
        val row = """{"id":"known","title":"Chat","project":"Stale name","updatedAt":1,"phase":"unknown"}"""
        val known = lookup(row).recent.single()
        assertEquals("Stale name", known.project)
        assertFalse(known.projectMembershipKnown)
        assertTrue(lookup("").recent.isEmpty())
        assertTrue(runCatching { lookup(row.replace("known", "foreign")) }.isFailure)
        assertTrue(runCatching { lookup("$row,$row") }.isFailure)
        assertTrue(runCatching { lookup(row, """"nextCursor":"more",""") }.isFailure)
    }

    @Test fun onlyExplicitNullFromTheServerConfirmsNoProject() {
        val page = decodeWireChatPage("""
            {"schemaVersion":1,"priority":[
              {"id":"unknown","title":"Unknown","updatedAt":1,"phase":"idle"},
              {"id":"label-only","title":"Legacy label","updatedAt":1,"phase":"idle","project":"Example","projectId":null}
            ],"recent":[
              {"id":"projectless","title":"No project","updatedAt":1,"phase":"idle","projectId":null}
            ],"revision":"fixture","observedAt":1,"activityCoverage":"complete"}
        """.trimIndent())

        assertFalse(page.priority[0].projectMembershipKnown)
        assertFalse(page.priority[1].projectMembershipKnown)
        assertTrue(page.recent.single().projectMembershipKnown)
        assertFalse(WireJson.decodeFromString<Chat>("""
            {"id":"old","title":"Old snapshot","updatedAt":1,"phase":"idle","projectId":null}
        """.trimIndent()).projectMembershipKnown)
    }
}
