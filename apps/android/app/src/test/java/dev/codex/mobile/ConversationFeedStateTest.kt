package dev.codex.mobile

import kotlinx.coroutines.test.runTest
import org.junit.Assert.*
import org.junit.Test

class ConversationFeedStateTest {
    private val saved = listOf("office", "home", "spare")

    private fun indexedPage(number: Int, issued: String, revision: String = "current"): ChatPage {
        val rows = (1..10).map { (number - 1) * 10 + it }.map { chat("row-$it", 100L - it) }
        return ChatPage(1, emptyList(), rows, "$issued-${number + 1}".takeIf { number < 7 },
            revision, 1, "observed", catalogState = "current")
    }

    @Test fun changingOnlyTheIssueTimeDoesNotRewindADeepFolder() = runTest {
        val folder = ChatFeedPage()
        for (page in 1..6) folder.accept(indexedPage(page, "initial"), append = page > 1)
        val head = indexedPage(1, "later")
        val refreshed = folder.refreshScope(head) { error("Unchanged indexed generation") }
        folder.publishRefresh(head, refreshed)
        assertEquals(60, folder.page?.recent?.size)
        folder.next = folder.page?.nextCursor
        val (first, more) = folder.requestedPage { cursor ->
            assertEquals("initial-7", cursor)
            indexedPage(7, "initial")
        }
        folder.publishRequested(first, more, "current")
        assertEquals((1..70).map { "row-$it" }, folder.page?.recent?.map(Chat::id))
        assertNull(folder.page?.nextCursor)
    }

    @Test fun aChangedDeepWindowSkipsRetainedRowsOnTheNextTapAndRestartsAnExpiredCursor() = runTest {
        for (expired in listOf(false, true)) {
            val folder = ChatFeedPage()
            for (page in 1..6) folder.accept(indexedPage(page, "old"), append = page > 1)
            val requests = mutableListOf<String?>()
            fun read(cursor: String?): ChatPage {
                requests += cursor
                return indexedPage(cursor?.substringAfter('-')?.toInt() ?: 1, "new", "updated")
            }
            if (!expired) {
                val head = read(null)
                folder.publishRefresh(head, folder.refreshScope(head) { read(it) })
                assertEquals(5, requests.size)
            }
            folder.next = folder.page?.nextCursor
            if (expired) assertTrue(folder.restartExpiredPage(ApiFailure(409, "Expired", code = "project_snapshot_expired")))
            val (first, more) = folder.requestedPage { read(it) }
            folder.publishRequested(first, more, "updated")
            assertEquals(listOf(null, "new-2", "new-3", "new-4", "new-5", "new-6", "new-7"), requests)
            assertEquals((1..70).map { "row-$it" }, folder.page?.recent?.map(Chat::id))
            assertNull(folder.page?.nextCursor)
        }
    }

    @Test fun provisionalEmptyWindowKeepsRowsUntilAConfirmedSnapshotArrives() {
        val first = ChatPage(1, emptyList(), listOf(chat("kept", 1)), "old", "first", 1, "observed")
        val pending = first.copy(recent = emptyList(), revision = "checking", nextCursor = null, catalogState = "refreshing")
        val current = pending.copy(revision = "done", catalogState = "current")
        assertTrue(pending.asFeedSource("office").refreshing)
        assertFalse(current.asFeedSource("home").refreshing)
        assertEquals(first, first.reconcileRows(listOf("kept"), pending, null, null))
        val folder = ChatFeedPage()
        folder.accept(first, append = false)
        folder.publishRefresh(pending, pending)
        assertTrue(requireNotNull(folder.page).refreshing)
        assertEquals(first.recent, folder.page?.recent)
        assertNull(folder.page?.nextCursor)
        folder.publishRefresh(current, current)
        assertEquals(current, folder.page)
    }

    @OptIn(kotlinx.coroutines.ExperimentalCoroutinesApi::class)
    @Test fun liveCatalogChangesDuringPagingWakeTheScopeOnceAndNeverPollItsOwnRevision() = runTest {
        val first = ChatPage(1, emptyList(), listOf(chat("first", 1)), "second", "query-revision", 1, "observed",
            searchCoverage = "partial", catalogState = "refreshing")
        val search = SearchFeedPage(FeedConnection("office", "server", "phone", "epoch"), "chat")
        search.accept(first, append = false, source = "all-before")
        val last = first.copy(recent = listOf(chat("last", 0)), nextCursor = null, searchCoverage = "complete")
        search.next = "second"
        search.publishRequested(last, last, "all-after")
        assertTrue(search.awaitRefreshSignal(search.sourceRevision, scoped = true) { "all-after" })
        assertEquals(500L, testScheduler.currentTime)
        assertTrue(search.awaitRefreshSignal("all-after", scoped = true) { "all-after" })
        assertEquals(5_500L, testScheduler.currentTime)
        val ready = last.copy(revision = "new-query-revision", catalogState = "current")
        search.publishRefresh(ready, ready, "all-after")
        assertTrue(search.awaitRefreshSignal(search.sourceRevision, scoped = true) { "all-after" })
        assertEquals(35_500L, testScheduler.currentTime)
    }

    @Test fun expiredChatAndSearchCursorsRebuildTheRequestedDepthOnlyOnce() = runTest {
        for (window in listOf(ChatFeedPage(), SearchFeedPage(FeedConnection("office", "server", "phone", "epoch"), "chat"))) {
            val search = window is SearchFeedPage
            val old = ChatPage(1, emptyList(), listOf(chat("removed", 1)), "expired", "cached", 1, "observed",
                searchCoverage = "partial".takeIf { search }, catalogState = "refreshing")
            window.accept(old, append = false, source = "old-head")
            window.next = old.nextCursor
            val code = if (search) "thread_search_expired" else "project_snapshot_expired"
            val error = ApiFailure(409, "Expired", code = code)
            assertFalse(window.restartExpiredPage(ApiFailure(409, "Other", code = "source_changed")))
            assertTrue(window.restartExpiredPage(error))
            val calls = mutableListOf<String?>()
            val fresh = old.copy(recent = listOf(chat("first", 4)), nextCursor = "fresh-second", catalogState = "current")
            val (first, rows) = window.requestedPage { cursor ->
                calls.add(cursor)
                if (cursor == null) fresh else fresh.copy(recent = listOf(chat("second", 3)), nextCursor = "fresh-third")
            }
            assertEquals(listOf(null, "fresh-second"), calls)
            assertEquals(old, window.page)
            window.publishRequested(first, rows, "new-head")
            assertEquals(listOf("first", "second"), window.page?.recent?.map(Chat::id))
            assertEquals("fresh-third", window.page?.nextCursor)
            assertFalse(requireNotNull(window.page).refreshing)
            assertFalse(window.restartExpiredPage(error))
            assertTrue(window.continued)
        }
    }

    @Test fun exactLookupCannotDropAFullTitleMatchBeyondTheClippedSummary() {
        val clipped = chat("found", 5).copy(title = "Я".repeat(80))
        val remote = ChatPage(1, emptyList(), listOf(clipped), null, "match", 1, "observed", "complete")
        val latest = clipped.copy(projectId = "renamed", project = "Updated", phase = "unknown")
        val lookup = remote.copy(recent = listOf(latest), searchCoverage = null)
        val updated = remote.reconcileRows(listOf("found"), lookup, null, "full name suffix")
        assertEquals("Updated", updated.recent.single().project)
        assertEquals("idle", updated.recent.single().phase)
        assertTrue(remote.reconcileRows(listOf("found"), lookup, "old", "full name suffix").recent.isEmpty())
        assertTrue(remote.reconcileRows(listOf("found"), lookup.copy(recent = emptyList()), null, "full name suffix").recent.isEmpty())
    }

    @Test fun aMoveIntoAnExhaustedFolderAppearsBelowTheUnchangedFirstTenRows() = runTest {
        val folder = ChatFeedPage()
        val first = ChatPage(1, emptyList(), (1..10).map { chat("row-$it", 100L - it) },
            "old-second", "original", 1, "observed")
        val last = first.copy(recent = listOf(chat("row-11", 89), chat("row-12", 88)), nextCursor = null)
        folder.accept(first, append = false)
        folder.accept(last, append = true)
        assertNull(folder.page?.nextCursor)

        val moved = chat("moved", 87)
        val updated = first.copy(revision = "changed", nextCursor = "new-second")
        val refreshed = folder.refreshScope(updated) { cursor ->
            assertEquals("new-second", cursor)
            last.copy(recent = last.recent + moved, revision = "new-last")
        }
        folder.publishRefresh(updated, refreshed)
        assertEquals(first.recent + last.recent + moved, folder.page?.recent)
        assertNull(folder.page?.nextCursor)
        assertEquals(refreshed.recent, folder.refreshScope(updated) { error("Unchanged snapshot") }.recent)
    }

    @Test fun refreshedSearchContinuesOnlyFromTheCurrentExecution() = runTest {
        val search = SearchFeedPage(FeedConnection("office", "server", "phone", "epoch"), "chat")
        val first = ChatPage(1, emptyList(), listOf(chat("first", 3)), "old-second", "first", 1, "observed", "partial")
        search.accept(first, append = false)
        search.accept(first.copy(recent = listOf(chat("removed", 2)), nextCursor = "old-third"), append = true)
        val fresh = first.copy(nextCursor = "new-second")
        val result = search.refreshScope(fresh) { cursor ->
            assertEquals("new-second", cursor)
            first.copy(recent = listOf(chat("moved", 1)), nextCursor = "new-third")
        }
        assertEquals(listOf("first", "moved"), result.recent.map(Chat::id))
        assertEquals("new-third", result.nextCursor)
        assertEquals("partial", result.searchCoverage)
    }

    @Test fun exactExpiryRestartsFolderPagingOnlyOnceAtTheFirstPage() {
        val history = ChatFeedPage().apply { next = "expired" }
        val expired = ApiFailure(409, "Expired", code = "project_snapshot_expired")
        assertFalse(history.restartExpiredPage(ApiFailure(409, "Other", code = "source_changed")))
        assertTrue(history.restartExpiredPage(expired))
        assertNull(history.next)
        assertFalse(history.restartExpiredPage(expired))
        assertEquals(1, history.fetch)
    }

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
