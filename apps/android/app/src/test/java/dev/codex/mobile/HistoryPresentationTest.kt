package dev.codex.mobile

import org.junit.Assert.*
import org.junit.Test

class HistoryPresentationTest {
    @Test fun latestPollingNeverImpersonatesExplicitEarlierLoading() {
        val polling = ScreenState(historyBusy = true)
        assertFalse(earlierHistoryBusy(polling, null))
        assertFalse(earlierHistoryBusy(polling, EarlierHistory(cursor = "older-turns")))
        assertTrue(earlierHistoryBusy(polling.copy(olderBusy = true), EarlierHistory(cursor = "older-turns")))
        assertTrue(earlierHistoryBusy(polling, EarlierHistory(refreshLatest = true)))
        assertTrue(earlierHistoryBusy(polling.copy(timelines = mapOf("turn" to TimelineWindow(olderBusy = true))), EarlierHistory(turnId = "turn", cursor = "older-events")))
    }
    @Test fun completedTurnHasIndependentNestedToolGroups() {
        val source = events().dropLast(1) +
            TimelineEvent("search", "activity", activity = ActivityItem("search", "tool", "Web search", "release", "completed")) +
            TimelineEvent("comment-2", "message", message = Message("comment-2", "assistant", "Updating")) +
            TimelineEvent("edit", "activity", activity = ActivityItem("edit", "tool", "File changes", "app.kt", "completed")) +
            TimelineEvent("check", "activity", activity = ActivityItem("check", "tool", "Terminal", "check", "completed")) + events().last()
        val s = state(events = source)
        val outer = conversationRows(s).single { it.previousCount > 0 }
        assertEquals(6, outer.previousCount)
        val open = conversationRows(s, setOf(outer.key))
        assertEquals("Each tool run needs an independent disclosure", 2, open.count { it.key.startsWith("work:") })
        assertEquals(listOf("user", "comment", "comment-2", "final"), open.mapNotNull { it.event?.id })
        val first = open.first { it.key.startsWith("work:") }.key
        val opened = conversationRows(s, setOf(outer.key, first))
        assertEquals(listOf("user", "comment", "command", "search", "comment-2", "final"), opened.mapNotNull { it.event?.id })
        assertTrue(opened.indexOfFirst { it.key == first } < opened.indexOfFirst { it.event?.id == "command" })
        assertEquals(conversationRows(s), conversationRows(s, setOf(first)))
    }

    @Test fun toolGroupsNeverHideRunningCommandsOrSwallowImagesAndQuestions() {
        val source = events().dropLast(1) + listOf(
            TimelineEvent("running", "activity", activity = ActivityItem("running", "tool", "Terminal", "working", "running")),
            TimelineEvent("image", "activity", activity = ActivityItem("image", "tool", "Viewed an image", "", "completed")),
            TimelineEvent("question", "message", message = Message("question", "assistant", "", questions = listOf(MessageQuestion("q", "Continue?")))))
        val rows = conversationRows(state("inProgress", source))
        assertEquals(source.map { it.id }, rows.mapNotNull { it.event?.id })
        assertTrue(rows.none { it.key.startsWith("work:") || it.previousCount > 0 })
    }
    @Test fun timestampsUseOnlySourceTimeAndTheFirstUserBoundary() {
        val s = state()
        val timed = s.copy(history = s.history!!.copy(turns = s.history.turns.map { it.copy(startedAt = 1790000000000) }))
        assertEquals(listOf(1790000000000L), conversationRows(timed).mapNotNull { it.timestamp })
        assertEquals("user", conversationRows(timed).single { it.timestamp != null }.event!!.id)
        for (time in listOf(null, 0L, -1L, Long.MAX_VALUE)) {
            assertTrue(conversationRows(s.copy(history = s.history!!.copy(turns = s.history.turns.map { it.copy(startedAt = time) }))).none { it.timestamp != null })
        }
    }

    private fun historyWithSettings(vararg settings: TurnSettings?): ScreenState {
        val turns = settings.mapIndexed { index, settings ->
            Turn("turn-$index", "completed", startedAt = 100L + index, messages = emptyList(), settings = settings)
        }
        val pages = turns.associate { turn ->
            val page = TimelinePage(1, "chat", turn.id, listOf(events().first(), events().last()),
                revision = "r", observedAt = 1, grouped = true)
            turn.id to TimelineWindow(page = page, latest = page, current = true)
        }
        return ScreenState(selectedId = "chat", history = HistoryPage(1, "chat", turns, revision = "h", observedAt = 1),
            timelines = pages)
    }

    @Test fun oneSettingsDividerPrecedesTheFirstRowOfAnAdjacentChangedTurn() {
        val a = TurnSettings("a", "high", "fast")
        val b = TurnSettings("b", "xhigh", "priority")
        val state = historyWithSettings(a, a, b)
        val rows = conversationRows(state)
        val divider = rows.single { it.settingsChanges.isNotEmpty() }
        assertEquals("turn-settings:turn-2", divider.key)
        assertEquals(listOf(HistorySettingChange(HistorySetting.Model, "a", "b"),
            HistorySettingChange(HistorySetting.Effort, "high", "xhigh")), divider.settingsChanges)
        val next = rows[rows.indexOf(divider) + 1]
        assertEquals("user", next.event?.message?.role)
        assertEquals(102L, next.timestamp)
        assertEquals(conversationRows(historyWithSettings(null, null, null)).map { it.key },
            rows.filter { it.settingsChanges.isEmpty() }.map { it.key })
        val catalog = ComposerOptions(models = listOf(ComposerModel("b", "B display name")))
        val ui = state.copy(composer = catalog, selectedModel = "unrelated").historyRowUi(divider)
        assertEquals(mapOf("b" to "B display name"), ui.historyModelNames)
        assertTrue(ui.messages.isEmpty())
    }

    @Test fun missingSettingsAndUnloadedIntervalsNeverImplyAChange() {
        val a = TurnSettings("a", "high", null)
        val b = TurnSettings("b", "medium", "default")
        val state = historyWithSettings(a, null, b, b.copy(serviceTier = null))
        assertTrue(conversationRows(state).none { it.settingsChanges.isNotEmpty() })
        val partial = historyWithSettings(a, b)
        val page = partial.timelines.getValue("turn-1").page!!.copy(olderCursor = "more")
        val window = partial.copy(timelines = partial.timelines + ("turn-1" to TimelineWindow(page = page)))
        assertTrue(conversationRows(window).none { it.settingsChanges.isNotEmpty() })
        assertEquals("turn-settings:turn-1", conversationRows(partial).single { it.settingsChanges.isNotEmpty() }.key)
    }

    @Test fun observedSpeedFollowsVisibleMessageOrTurnEndWithoutRepeatingAtNextBoundary() {
        val a = TurnSettings("a", "high", "default")
        val b = TurnSettings("a", "high", "priority")
        val base = historyWithSettings(a, b)
        val inferred = conversationRows(base).single { it.settingsChanges.isNotEmpty() }
        assertEquals(listOf(HistorySettingChange(HistorySetting.Speed, "default", "priority")), inferred.settingsChanges)
        val change = ChatSpeedChange("observed", "turn-0", "default", "fast", afterMessageId = "user")
        val state = base.copy(speedChanges = listOf(change, change, change.copy(id = "other", turnId = "other")))
        val visible = conversationRows(state)
        val speed = visible.single { it.settingsChanges.isNotEmpty() }
        assertEquals("speed-change:turn-0:observed", speed.key)
        assertEquals(inferred.settingsChanges, speed.settingsChanges)
        assertEquals(1, visible.indexOf(speed))
        val hidden = conversationRows(state.copy(speedChanges = listOf(change.copy(afterMessageId = "hidden"))))
        assertEquals(speed.key, hidden[2].key)
        assertEquals("turn-1", hidden[3].turn.id)
    }

    @Test fun speedMarkersSkipUnknownAndEquivalentTiersAndStayAnchoredDuringPaging() {
        val a = TurnSettings("a", "high", "default")
        val base = historyWithSettings(a, a.copy(serviceTier = "unknown"), a)
        val unknown = ChatSpeedChange("unknown", "turn-1", "unavailable", "default")
        val unchanged = ChatSpeedChange("alias", "turn-1", "fast", "priority")
        assertTrue(conversationRows(base.copy(speedChanges = listOf(unknown, unchanged))).none { it.settingsChanges.isNotEmpty() })
        val live = ChatSpeedChange("live", "turn-1", "default", "priority")
        val state = base.copy(timelines = base.timelines - "turn-2", speedChanges = listOf(live),
            historyPosition = HistoryPosition(followLatest = false, anchorKey = "speed-change:turn-1:live"))
        assertEquals("speed-change:turn-1:live", conversationRows(state).last().key)
    }
    @Test fun failedUnknownAndUnsupportedActivitiesStayStandaloneWithoutParsingCommands() {
        val source = listOf("failed", "unknown", "running").map { status -> TimelineEvent(status, "activity", activity = ActivityItem(status, "tool", "Terminal", "rg files", status)) } +
            TimelineEvent("mcp", "activity", activity = ActivityItem("mcp", "tool", "GitHub / fetch", "Terminal", "completed"))
        assertEquals(source.map { it.id }, conversationRows(state("failed", source)).mapNotNull { it.event?.id })
    }

    @Test fun adjacentSubagentsWithTheSameEventShareOneRowWithoutCrossingSourceBoundaries() {
        val design = subagent("design-finished", "design")
        val review = subagent("review-finished", "review")
        val later = subagent("design-started", "design", "started")
        val tool = events()[2]
        val again = subagent("review-finished-again", "review")
        val repeated = subagent("review-finished-twice", "review")
        val rows = conversationRows(state("inProgress", listOf(design, review, later, tool, again, repeated)))

        assertEquals(listOf(design.id, later.id, tool.id, again.id, repeated.id), rows.map { it.event?.id })
        assertEquals(listOf(design, review), rows.first().subagentEvents)
        assertTrue(rows.first().containsHistoryAnchor(timelineEventKey("turn", review.id)))
        assertTrue(rows.drop(1).all { it.subagentEvents.isEmpty() })
    }

    @Test fun prependingACompletedSubagentKeepsTheLoadedTailKey() {
        val design = subagent("design-finished", "design")
        val review = subagent("review-finished", "review")
        val final = events().last()
        val before = state(events = listOf(review, final))
        val expanded = setOf(conversationRows(before).first().key)
        val anchor = conversationRows(before, expanded).first { it.event == review }.key
        val group = conversationRows(state(events = listOf(design, review, final)), expanded).single { it.subagentEvents.isNotEmpty() }

        assertEquals(anchor, group.key)
        assertEquals(listOf(design, review), group.subagentEvents)
        assertTrue(group.containsHistoryAnchor(timelineEventKey("turn", design.id)))
    }

    @Test fun lazyHistoryDoesNotGroupSubagentsAcrossAnExpandedDisclosureBoundary() {
        val nested = subagent("nested-finished", "design")
        val root = subagent("root-finished", "review")
        val groupId = "a".repeat(64)
        val group = HistoryGroup(groupId, "previous:turn:final", "work", count = 1)
        val source = state("inProgress", listOf(TimelineEvent(groupId, "group", group = group), root))
        val outline = source.timelines.getValue("turn").page!!.copy(grouped = true)
        val body = outline.copy(events = listOf(nested), groupId = groupId)
        val current = source.copy(timelines = mapOf("turn" to TimelineWindow(outline, outline, current = true)),
            historyGroups = mapOf(groupId to TimelineWindow(body, body, current = true)))

        val rows = conversationRows(current, setOf(group.key))
        assertEquals(listOf(nested, root), rows.mapNotNull { it.event })
        assertTrue(rows.all { it.subagentEvents.isEmpty() })
    }

    @Test fun runningBadgeBelongsOnlyToTheLatestObservedEventForTheChild() {
        val started = subagent("started", "design", "started", phase = "running")
        val finished = subagent("finished", "design")
        val resumed = subagent("resumed", "design", "updated", phase = "running")
        val live = state("inProgress", listOf(started, finished, resumed))
        val rows = conversationRows(live)

        assertEquals(listOf(emptySet<String>(), emptySet(), setOf(resumed.id)),
            rows.map { live.historyRowUi(it).runningSubagentEvents })
        val saved = live.copy(timelines = live.timelines.mapValues { it.value.copy(current = false) })
        assertTrue(rows.all { saved.historyRowUi(it).runningSubagentEvents.isEmpty() })
        val lagging = live.copy(activityCurrent = true, activity = ActivityPage(1, "chat", "turn", "running",
            emptyList(), revision = "live", observedAt = 1, participants = listOf(requireNotNull(started.participant))))
        assertTrue(rows.all { lagging.historyRowUi(it).runningSubagentEvents.isEmpty() })
    }

    @Test fun neighboringBadgesUseDifferentPalettesEvenWhenTheirPreferredColorsMatch() {
        val first = subagentPaletteIndices(listOf("a")).single()
        assertEquals(first, subagentPaletteIndices(listOf("h")).single())

        val grouped = subagentPaletteIndices(listOf("a", "h"))
        assertEquals(first, grouped.first())
        assertEquals(2, grouped.distinct().size)
    }

    private fun subagent(eventId: String, agentId: String, event: String = "completed", phase: String = "idle") =
        TimelineEvent(eventId, "subagent", participant = ActivityParticipant(
            SubagentSummary(agentId, "chat", agentId, phase = phase, updatedAt = 1), eventId, event))
    @Test fun prependingCompletedToolPagesKeepsTheExistingGroupAndExpandedSourceKeys() {
        val a = TimelineEvent("a", "activity", activity = ActivityItem("a", "tool", "Terminal", "a", "completed"))
        val b = a.copy(id = "b", activity = a.activity!!.copy(id = "b"))
        val c = a.copy(id = "c", activity = a.activity!!.copy(id = "c"))
        val before = state(events = listOf(b, c) + events().last())
        val outer = conversationRows(before).first { it.previousCount > 0 }.key
        val old = conversationRows(before, setOf(outer))
        val group = old.single { it.work.isNotEmpty() }.key
        val opened = conversationRows(state(events = listOf(a, b, c) + events().last()), setOf(outer, group))
        assertEquals(group, opened.single { it.work.isNotEmpty() }.key)
        assertTrue(opened.single { it.work.isNotEmpty() }.expanded)
        assertEquals(listOf("a", "b", "c", "final"), opened.mapNotNull { it.event?.id })
    }
    private fun state(status: String = "completed", events: List<TimelineEvent> = events()): ScreenState {
        val page = TimelinePage(1, "chat", "turn", events, revision = "r", observedAt = 1)
        return ScreenState(selectedId = "chat", history = HistoryPage(1, "chat", listOf(Turn("turn", status, messages = emptyList())), revision = "h", observedAt = 1),
            timelines = mapOf("turn" to TimelineWindow(page = page, latest = page, current = true)))
    }
    private fun events() = listOf(
        TimelineEvent("user", "message", message = Message("user", "user", "Check this")),
        TimelineEvent("comment", "message", message = Message("comment", "assistant", "Checking")),
        TimelineEvent("command", "activity", activity = ActivityItem("command", "tool", "Terminal", "echo OK", "completed")),
        TimelineEvent("final", "message", message = Message("final", "assistant", "Verified")))

    @Test fun completedWorkStartsCollapsedWhileUserAndFinalStayVisible() {
        val rows = conversationRows(state())
        assertEquals(listOf("user", "final"), rows.mapNotNull { it.event?.id })
        assertEquals(1, rows.count { it.key.startsWith("previous:") })
    }
    @Test fun activeAndUnknownTurnsNeverHidePublishedWork() {
        listOf("inProgress", "unknown", "failed", "interrupted").forEach { status ->
            assertEquals(events().map { it.id }, conversationRows(state(status)).mapNotNull { it.event?.id })
        }
    }
    @Test fun laterUserInputIsNeverFoldedIntoEarlierWork() {
        val source = events().dropLast(1) + TimelineEvent("followup", "message", message = Message("followup", "user", "Also check this")) + events().last()
        val rows = conversationRows(state(events = source))
        assertTrue(rows.any { it.event?.id == "user" }); assertTrue(rows.any { it.event?.id == "followup" })
        assertEquals("All work in the completed turn belongs inside disclosure, including before a follow-up", listOf("user", "followup", "final"), rows.mapNotNull { it.event?.id })
        val outer = rows.single { it.previousCount > 0 }.key
        assertEquals(source.map { it.id }, conversationRows(state(events = source), setOf(outer)).mapNotNull { it.event?.id })
    }
    @Test fun expandingRestoresExactSourceOrderAndStableIdentities() {
        val collapsed = conversationRows(state())
        val key = collapsed.single { it.previousCount > 0 }.key
        val expanded = conversationRows(state(), setOf(key))
        assertEquals(events().map { it.id }, expanded.mapNotNull { it.event?.id })
        assertEquals(listOf("event:turn:user", "event:turn:comment", "event:turn:command", "event:turn:final"), expanded.filter { it.event != null }.map { it.key })
        assertEquals(1, expanded.count { it.event?.message?.role == "assistant" && it.showCopy })
        assertEquals(collapsed, conversationRows(state()))
    }
    @Test fun disclosureStaysBeforeRevealedWorkAndFinalAnswer() {
        val collapsed = conversationRows(state())
        val key = collapsed.single { it.previousCount > 0 }.key
        val expanded = conversationRows(state(), setOf(key))
        val header = expanded.indexOfFirst { it.key == key }
        assertTrue("Expanded messages must appear below their disclosure", header < expanded.indexOfFirst { it.event?.id == "comment" })
        assertTrue(header < expanded.indexOfFirst { it.event?.id == "command" })
        assertTrue(expanded.indexOfFirst { it.event?.id == "command" } < expanded.indexOfFirst { it.event?.id == "final" })
        assertEquals(collapsed.filter { it.key != key }, expanded.filter { it.key != key && it.event?.id !in setOf("comment", "command") })
    }
    @Test fun partialWindowDoesNotClaimAnExactOriginalCount() {
        val full = state()
        val window = full.timelines.getValue("turn")
        val partial = full.copy(timelines = mapOf("turn" to window.copy(page = window.page!!.copy(olderCursor = "more"))))
        assertTrue(conversationRows(partial).single { it.previousCount > 0 }.partial)
    }
    @Test fun partialTailDoesNotShowEarlierTurnsAcrossAnUnloadedGap() {
        val full = state()
        val old = Turn("older-turn", "completed", messages = listOf(Message("old-final", "assistant", "Older summary")))
        val window = full.timelines.getValue("turn")
        val partial = full.copy(history = full.history!!.copy(turns = listOf(old) + full.history.turns),
            timelines = mapOf("turn" to window.copy(page = window.page!!.copy(olderCursor = "more"))))
        assertFalse("Earlier turns must not appear above a missing source interval", conversationRows(partial).any { it.turn.id == old.id })
    }
    @Test fun sourcePagingControlsNeverSplitConversationRows() {
        assertFalse("Paging belongs at the single top boundary", conversationRows(state()).any { it.controls })
    }
    @Test fun oneTopBoundaryMovesFromEventsToPreviousTurnThenHistoryMetadata() {
        val latest = state(); val turn = latest.history!!.turns.single()
        val old = Turn("older", "completed", messages = listOf(Message("old", "assistant", "Earlier")))
        val full = latest.copy(history = latest.history.copy(turns = listOf(old, turn), nextCursor = "older-turns"))
        assertEquals(EarlierHistory("older"), historySlice(full).earlier)
        assertEquals(listOf(turn.id), historySlice(full).turns.map { it.id })
        val olderPage = TimelinePage(1, "chat", "older", listOf(TimelineEvent("old", "message", message = old.messages.single())), olderCursor = "older-events", revision = "o", observedAt = 1)
        val partial = full.copy(timelines = full.timelines + ("older" to TimelineWindow(page = olderPage)))
        assertEquals(listOf("older", turn.id), historySlice(partial).turns.map { it.id })
        assertEquals(EarlierHistory("older", "older-events"), historySlice(partial).earlier)
        val complete = partial.copy(timelines = partial.timelines + ("older" to TimelineWindow(page = olderPage.copy(olderCursor = null))))
        assertEquals(EarlierHistory(cursor = "older-turns"), historySlice(complete).earlier)
        assertEquals(conversationRows(partial).map { it.key }, conversationRows(complete).map { it.key })
    }
    @Test fun aLiveTurnMissingFromSummaryMetadataDoesNotInventAnAdjacentPredecessor() {
        val previous = state()
        val live = TimelinePage(1, "chat", "live", listOf(TimelineEvent("newest", "message", message = Message("newest", "assistant", "Working"))), revision = "l", observedAt = 1)
        val state = previous.copy(activity = ActivityPage(1, "chat", "live", "running", emptyList(), revision = "a", observedAt = 1), timelines = previous.timelines + ("live" to TimelineWindow(page = live)))
        assertEquals(listOf("live"), historySlice(state).turns.map { it.id })
        assertEquals(EarlierHistory(refreshLatest = true), historySlice(state).earlier)
        assertEquals(listOf("newest"), conversationRows(state).mapNotNull { it.event?.id })
        val reading = state.copy(historyPosition = HistoryPosition(followLatest = false, anchorKey = "event:turn:final"))
        assertEquals(listOf("turn"), historySlice(reading).turns.map { it.id })
    }
    @Test fun readingInsideUnlistedLiveTurnRetainsItsOwnAnchorWithoutInventingPredecessors() {
        val previous = state()
        val live = TimelinePage(1, "chat", "live", listOf(TimelineEvent("request", "message", message = Message("request", "user", "Current request"))),
            revision = "l", observedAt = 1, olderCursor = "previous-events")
        val reading = previous.copy(activity = ActivityPage(1, "chat", "live", "running", emptyList(), revision = "a", observedAt = 1),
            timelines = previous.timelines + ("live" to TimelineWindow(page = live)), historyPosition = HistoryPosition(followLatest = false, anchorKey = "event:live:request"))
        assertEquals(listOf("live"), historySlice(reading).turns.map { it.id })
        assertEquals(EarlierHistory("live", "previous-events"), historySlice(reading).earlier)
        assertEquals(listOf("request"), conversationRows(reading).mapNotNull { it.event?.id })
    }
    @Test fun aNewUnloadedTailDoesNotReplaceTheWindowContainingTheReader() {
        val old = state()
        val arrived = old.copy(history = old.history!!.copy(turns = old.history.turns + Turn("new", "inProgress", messages = emptyList())),
            historyPosition = HistoryPosition(followLatest = false, anchorKey = "event:turn:final"))
        assertEquals(conversationRows(old), conversationRows(arrived))
        assertEquals(EarlierHistory("new"), historySlice(arrived.copy(historyPosition = HistoryPosition())).earlier)
        val newerPage = TimelinePage(1, "chat", "new", listOf(TimelineEvent("newest", "message", message = Message("newest", "assistant", "New response"))), olderCursor = "new-gap", revision = "n", observedAt = 2)
        val partial = arrived.copy(timelines = arrived.timelines + ("new" to TimelineWindow(page = newerPage)))
        assertEquals(conversationRows(old), conversationRows(partial))
        val joined = partial.copy(timelines = partial.timelines + ("new" to TimelineWindow(page = newerPage.copy(olderCursor = null))))
        assertEquals(listOf("turn", "new"), historySlice(joined).turns.map { it.id })
    }
    @Test fun anUnloadedTurnPreviewsOnlyItsStableTailInsteadOfAnInternalGap() {
        val source = events()
        val turn = Turn("turn", "completed", messages = source.mapNotNull { it.message })
        val before = state().copy(history = state().history!!.copy(turns = listOf(turn)), timelines = emptyMap())
        val preview = conversationRows(before)
        assertEquals(listOf("final"), preview.mapNotNull { it.event?.id })
        val page = TimelinePage(1, "chat", "turn", source, revision = "r", observedAt = 1)
        val loaded = before.copy(timelines = mapOf("turn" to TimelineWindow(page = page)))
        assertEquals(preview.single(), conversationRows(loaded).last())
        assertEquals(EarlierHistory("turn"), historySlice(before).earlier)
    }

    @Test fun oneIndexedProjectionSharesRootSearchDisclosureAndExactVisibleAnchors() {
        val group = HistoryGroup("a".repeat(64), "previous:turn:final", "work", 2)
        val user = TimelineEvent("request", "message", message = Message("request", "user", "Visible Needle"), foldedBy = group.id)
        val hidden = TimelineEvent("hidden", "message", message = Message("hidden", "assistant", "Inside work"))
        val final = TimelineEvent("final", "message", message = Message("final", "assistant", "Done"))
        val root = TimelinePage(1, "chat", "turn", listOf(TimelineEvent(group.id, "group", group = group), user, final), revision = "root", observedAt = 1, grouped = true)
        val body = TimelinePage(1, "chat", "turn", listOf(user.copy(foldedBy = null), hidden), olderCursor = "older-body", revision = "body", observedAt = 1, grouped = true, groupId = group.id)
        val state = state().copy(freshness = "Up to date", timelines = mapOf("turn" to TimelineWindow(root, root, current = true)),
            historyGroups = mapOf(group.id to TimelineWindow(body, body, current = true)))
        val source = HistorySourceIndex(state)
        val closed = historyProjection(state, source = source)
        val userKey = timelineEventKey("turn", user.id)
        assertEquals(group, source.group("turn", group.id))
        assertTrue(source.isCurrent("turn", hidden.id))
        assertNull(closed.indexOf(timelineEventKey("turn", hidden.id)))
        assertEquals(userKey, closed.nearestRootAnchor(requireNotNull(closed.indexOf(userKey))))
        assertEquals(LatestPromptTarget("turn", user.id), visibleHistorySearch(state, closed, HistorySeek("needle"))?.target)
        assertEquals(VisibleHistorySearch(null), visibleHistorySearch(state, closed, HistorySeek("Inside work")))
        val open = historyProjection(state, setOf(group.key), source)
        assertSame(closed.source, open.source)
        assertEquals(1, open.rows.count { it.key == userKey })
        assertNotNull(open.indexOf(timelineEventKey("turn", hidden.id)))
        assertEquals(listOf(group.id), open.openGroups.map { it.remoteGroup!!.id })
        assertEquals(requireNotNull(open.indexOf(userKey)), open.restoredIndex(userKey))
        assertEquals(LatestPromptTarget("turn", user.id), visibleHistorySearch(state, open, HistorySeek("needle"))?.target)
        val reading = state.copy(historyPosition = HistoryPosition(followLatest = false, anchorKey = "group-controls:${group.id}"))
        assertEquals(HistoryReadAnchor(false, "turn"), reading.historyReadAnchor(source))
    }
}
