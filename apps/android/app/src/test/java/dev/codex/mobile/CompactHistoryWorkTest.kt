package dev.codex.mobile

import org.junit.Assert.*
import org.junit.Test

class CompactHistoryWorkTest {
    private fun group(id: Char, key: String, computer: Boolean = false, running: Boolean = false): TimelineEvent {
        val hash = id.toString().repeat(64)
        return TimelineEvent(hash, "group", group = HistoryGroup(hash, "work:turn:$key", "actions", 2,
            categories = if (computer) listOf("tools") else listOf("commands"), running = running,
            actionKind = if (computer) "computerUse" else null))
    }

    private fun agent(id: String, child: String, event: String = "updated") = TimelineEvent(id, "subagent",
        participant = ActivityParticipant(SubagentSummary(child, "chat", child,
            phase = if (event == "updated") "running" else "idle", updatedAt = 1), id, event))

    private fun item(id: String, kind: String? = null, status: String = "completed", title: String = "Terminal") =
        TimelineEvent(id, "activity", activity = ActivityItem(id, "tool", title, "", status, actionKind = kind))

    private fun state(events: List<TimelineEvent>, status: String = "inProgress", current: Boolean = true): ScreenState {
        val page = TimelinePage(1, "chat", "turn", events, revision = "events", observedAt = 1, grouped = true)
        val turn = Turn("turn", status, messages = emptyList(), outline = page)
        return ScreenState(selectedId = "chat", history = HistoryPage(1, "chat", listOf(turn), revision = "history", observedAt = 1),
            timelines = mapOf("turn" to TimelineWindow(page, page, current = current)))
    }

    @Test fun alternatingGroupsAndRepeatedAgentsHaveOneDisclosureAndStableSourceAnchors() {
        val source = listOf(group('a', "edit"), agent("one", "Calendar"), group('b', "check"),
            agent("two", "Reference", "completed"), agent("three", "Reference"), group('c', "test"))
        val live = state(source)
        val header = conversationRows(live).single()
        assertTrue(header.lastInTurn)
        assertTrue(isHistoryDisclosureKey(header.key))
        assertEquals(source, header.work)
        assertEquals(setOf("one", "three"), live.historyRowUi(header).runningSubagentEvents)
        assertTrue(state(source, current = false).historyRowUi(header).runningSubagentEvents.isEmpty())
        val open = conversationRows(live, setOf(header.key))
        assertEquals(source.map { it.group?.key ?: timelineEventKey("turn", it.id) }, open.drop(1).map { it.key })
        for (row in open.drop(1)) {
            assertTrue(header.containsHistoryAnchor(row.key))
            assertEquals(row, open.single { it.containsHistoryAnchor(row.key) })
        }
        val closedProjection = historyProjection(live)
        val openProjection = historyProjection(live, setOf(header.key), closedProjection.source)
        for (row in open.drop(1)) {
            assertEquals(closedProjection.indexOf(header.key), closedProjection.restoredIndex(row.key))
            assertEquals(openProjection.indexOf(row.key), openProjection.restoredIndex(row.key))
        }
        // The server replaces an evolving group id without changing its logical edge.
        val changed = listOf(group('d', "edit")) + source.drop(1) + agent("four", "Calendar")
        assertEquals(header.key, conversationRows(state(changed)).single().key)
        val finished = conversationRows(state(source, status = "completed")).single()
        assertEquals(finished.key, conversationRows(state(listOf(item("older")) + source, status = "completed")).single().key)
    }

    @Test fun messagesQuestionsErrorsAndCurrentBrowserStepsSeparateWork() {
        val before = listOf(item("a"), agent("b", "one"), item("c"))
        val after = listOf(item("d"), agent("e", "two"), item("f"))
        val boundaries = listOf(
            TimelineEvent("user", "message", message = Message("user", "user", "Check this")),
            TimelineEvent("note", "message", message = Message("note", "assistant", "Checking")),
            TimelineEvent("question", "message", message = Message("question", "assistant", "",
                questions = listOf(MessageQuestion("q", "Proceed?")))),
            item("context", "contextCompaction"), item("error", status = "failed"), item("unknown", status = "unknown"),
            agent("stop", "three", "interrupted"), item("step", "computerUse", "running", "cua_repl / js"),
            group('d', "browser", computer = true, running = true))
        for (boundary in boundaries) {
            val rows = conversationRows(state(before + boundary + after))
            assertEquals(boundary.id, 3, rows.size)
            assertEquals(before, rows.first().work)
            assertEquals(boundary.id, rows[1].event?.id ?: rows[1].remoteGroup?.id)
            assertEquals(after, rows.last().work)
        }
    }

    @Test fun individualBrowserStepsCollapseOnceAndAnOpenedRemoteBodyNeverRefolds() {
        val steps = (1..10).map { item("step-$it", if (it % 2 == 0) "computerUse" else null, title = "cua_repl / js") }
        val root = state(steps)
        val key = conversationRows(root).single().key
        assertEquals(steps, conversationRows(root, setOf(key)).drop(1).map { it.event })
        val browser = group('a', "browser", computer = true)
        val body = TimelinePage(1, "chat", "turn", steps, revision = "body", observedAt = 1, grouped = true, groupId = browser.id)
        val remote = state(listOf(browser)).copy(historyGroups = mapOf(browser.id to TimelineWindow(body, body, current = true)))
        assertTrue(conversationRows(remote).single().work.isEmpty())
        val opened = conversationRows(remote, setOf(browser.group!!.key))
        assertEquals(steps, opened.drop(1).map { it.event })
        assertTrue(opened.drop(1).all { it.nested && it.work.isEmpty() })
    }

    @Test fun shortRunsAndIndependentAgentDestinationsStayInPlace() {
        val three = listOf(agent("start", "a"), group('b', "cmd"), agent("finish", "b", "completed"))
        assertTrue(conversationRows(state(three)).all { it.work.isEmpty() })
        assertEquals(2, conversationRows(state(three.take(2))).size)
        val repeated = listOf(agent("first", "a"), group('b', "cmd"), agent("second", "a", "completed"))
        assertEquals(repeated, conversationRows(state(repeated)).single().work)
    }
}
