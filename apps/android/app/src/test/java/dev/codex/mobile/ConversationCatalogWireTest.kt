package dev.codex.mobile

import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test

class ConversationCatalogWireTest {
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
