package dev.codex.mobile

import androidx.compose.ui.unit.dp
import org.junit.Assert.*
import org.junit.Test

class OverviewSummaryTest {
    private val first = Chat("one", "First", 1, "running", projectId = "alpha", project = "Shared name")
    private val waiting = Chat("two", "Second", 2, "waiting", projectId = "alpha", project = "Shared name")
    private val different = Chat("three", "Third", 3, "idle", projectId = "beta", project = "Shared name")
    private fun catalog(priority: List<Chat>, recent: List<Chat>) =
        ChatPage(1, priority, recent, revision = "r", observedAt = 3, activityCoverage = "observed")
    private val state = ScreenState(serverUrl = "pc", catalogCurrent = true,
        catalog = catalog(listOf(first, waiting), listOf(waiting, different, first)))

    @Test fun onlyCurrentQuestionsArePromotedAndProjectBadgesUseExplicitIds() {
        val summary = overviewSummary(state, emptyList())
        assertEquals(waiting, summary.prompt)
        assertEquals(listOf(first, different), summary.recent.map { it.chat })
        assertEquals(mapOf("alpha" to waiting), summary.projectStatus)
        assertEquals(2, summary.activeCount)
        for (saved in listOf(state.copy(catalogCurrent = false), state.copy(listError = "Offline"))) {
            val offline = overviewSummary(saved, emptyList())
            assertNull(offline.prompt)
            assertNull(offline.activeCount)
            assertTrue(offline.projectStatus.isEmpty())
            assertEquals(3, offline.recent.size)
        }
    }

    @Test fun livePhaseReplacesStaleWaitingAndAnUnavailableComputerSuppressesTheTotal() {
        val updated = state.copy(selectedId = waiting.id, activityCurrent = true,
            activity = ActivityPage(1, waiting.id, "turn", "idle", emptyList(), revision = "live", observedAt = 4))
        val peer = CrossServerActiveSource("other", listOf(first, first), CrossServerActiveStatus.Available)
        val summary = overviewSummary(updated, listOf(peer))
        assertNull(summary.prompt)
        assertEquals(mapOf("alpha" to first), summary.projectStatus)
        assertEquals(2, summary.activeCount)
        assertNull(overviewSummary(updated, listOf(peer.copy(status = CrossServerActiveStatus.Unavailable))).activeCount)
        assertNull(overviewSummary(updated, listOf(CrossServerActiveSource("other"))).activeCount)
    }

    @Test fun projectPreviewUsesTheFolderPageAndScheduledRunsStayGrouped() {
        val runs = listOf(first, waiting).map { it.copy(automationId = "job", automationName = "Check") }
        val idle = (1..6).map { different.copy(id = "more-$it") }
        val page = catalog(runs.take(1), runs.drop(1) + idle)
        val summary = overviewSummary(state.copy(catalog = page), emptyList())
        assertNull(summary.prompt)
        assertEquals(5, summary.recent.size)
        assertEquals(runs, summary.recent.first().runs)
        val folder = overviewProjectRows(state.copy(projectChats = catalog(emptyList(), idle)))
        assertEquals(idle.take(3), folder.map { it.chat })
        assertTrue(overviewProjectRows(state).isEmpty())
    }

    @Test fun recentShowsFiveRowsCountingTheWaitingConversationOnce() {
        val idle = (1..6).map { different.copy(id = "row-$it") }
        val withoutPrompt = overviewSummary(state.copy(catalog = catalog(emptyList(), idle)), emptyList())
        assertNull(withoutPrompt.prompt)
        assertEquals(idle.take(5), withoutPrompt.recent.map { it.chat })

        val withPrompt = overviewSummary(state.copy(catalog = catalog(listOf(waiting), listOf(waiting) + idle)), emptyList())
        assertEquals(waiting, withPrompt.prompt)
        assertEquals(idle.take(4), withPrompt.recent.map { it.chat })
    }

    @Test fun homeShowsPinsThenRecentProjectActivityByExactId() {
        val projects = ProjectPage(1, listOf(Project("alpha", "Same name"), Project("beta", "Same name"),
            Project("unused", "Unused")), nextCursor = "older", revision = "projects", observedAt = 3)
        val remote = different.copy(id = "four", projectId = "later-page", project = "Later page",
            updatedAt = 5)
        val projectless = remote.copy(id = "five", projectId = null, updatedAt = 6)
        val view = state.copy(projects = projects, pinnedProjects = listOf(Project("alpha", "Old name"),
            Project("other-pin", "Other page")), catalog = catalog(listOf(first), listOf(waiting, different, remote, projectless)))

        assertEquals(listOf("alpha", "other-pin", "later-page", "beta"), overviewProjects(view).map { it.id })
        assertEquals("Same name", overviewProjects(view).first().name)
        assertEquals(listOf("later-page", "beta", "alpha"),
            overviewProjects(view.copy(pinnedProjects = emptyList())).map { it.id })
        assertEquals(listOf("alpha", "beta"),
            overviewProjects(view.copy(projects = projects.copy(nextCursor = null))).map { it.id })
    }

    @Test fun projectSlotsFitTheAvailableHeightAndTextSize() {
        assertEquals(5, overviewProjectCapacity(330.dp, 48.dp))
        assertEquals(3, overviewProjectCapacity(240.dp, 48.dp))
        assertEquals(3, overviewProjectCapacity(330.dp, 68.dp))
        assertEquals(1, overviewProjectCapacity(90.dp, 68.dp))
    }
}
