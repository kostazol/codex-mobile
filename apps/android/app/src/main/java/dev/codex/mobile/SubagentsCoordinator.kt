package dev.codex.mobile

import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.CoroutineStart
import kotlinx.coroutines.Job
import kotlinx.coroutines.currentCoroutineContext
import kotlinx.coroutines.delay
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.launch

internal data class SubagentsReadContext(val threadId: String?, val visible: Boolean, val capabilities: Capabilities?)
internal data class SubagentsObservation(val page: SubagentPage? = null, val visible: Boolean = false,
    val busy: Boolean = false, val current: Boolean = false, val error: String? = null)
internal data class AgentNavigationContext(val threadId: String?, val chat: Chat?, val subagent: SubagentSummary?,
    val parents: List<ParentChat>, val history: HistoryPage?, val timelines: Map<String, TimelineWindow>,
    val groups: Map<String, TimelineWindow>, val participants: List<SubagentSummary>, val timelineChildren: List<SubagentSummary>)
internal data class AgentNavigation(val chat: Chat, val subagent: SubagentSummary?, val parents: List<ParentChat>, val history: HistoryPage? = null)

/** Explicit agent discovery owns polling/pages; child routes preserve retained parent windows. */
internal class SubagentsCoordinator(
    private val sessions: AuthorizedSession,
    private val scope: CoroutineScope,
    private val now: () -> Long,
    private val context: () -> SubagentsReadContext,
    private val navigationContext: () -> AgentNavigationContext,
    private val eventChild: (String, String) -> SubagentSummary?,
    private val windows: RetainedHistoryWindows,
    private val navigate: (AgentNavigation) -> Unit,
    private val revoked: suspend (String?) -> Unit,
    private val changed: (SubagentsObservation) -> Unit
) {
    private class Owner {
        var read: Job? = null
        var poll: Job? = null
        val retry = ReadRetryBackoff()
    }
    private var owner = Owner()
    private val mutable = MutableStateFlow(SubagentsObservation())
    val state = mutable.asStateFlow()
    private var view: SubagentsObservation
        get() = mutable.value
        set(value) { mutable.value = value; changed(value) }

    fun open() {
        if (context().threadId == null || view.visible) return
        view = view.copy(visible = true)
        refresh()
        if (context().capabilities?.subagents != true) return
        val requestOwner = owner
        val job = scope.launch(start = CoroutineStart.LAZY) {
            while (requestOwner === owner && context().visible && view.visible) {
                delay(5000)
                if (requestOwner === owner) load(older = false)
            }
        }
        requestOwner.poll = job; job.start()
    }
    fun close(except: Job? = null) {
        val prior = owner; owner = Owner()
        listOfNotNull(prior.read, prior.poll).filter { it != except }.forEach { it.cancel() }
        view = view.copy(visible = false, busy = false, current = false)
    }
    fun clear(except: Job? = null) { close(except); view = SubagentsObservation() }
    fun refresh() { owner.retry.reset(); load(older = false, reset = true) }
    fun more() = load(older = true)
    private fun load(older: Boolean, reset: Boolean = false) {
        val reading = context(); val id = reading.threadId ?: return; val requestOwner = owner
        if (!reading.visible || !view.visible || requestOwner.read?.isActive == true || !requestOwner.retry.canRead(now())) return
        if (reading.capabilities?.subagents != true) { view = view.copy(error = "Update the PC backend to browse agents.", current = false); return }
        val current = view.page?.takeIf { it.threadId == id }
        val cursor = if (older) current?.nextCursor ?: return else null
        val job = scope.launch(start = CoroutineStart.LAZY) {
            val runningJob = currentCoroutineContext()[Job]
            fun currentOwner() = requestOwner === owner && requestOwner.read == runningJob && runningJob?.isActive == true && context().threadId == id
            view = view.copy(busy = true)
            try {
                val response = sessions.authorized { subagents(it, id, cursor, if (older || reset) null else current?.revision) }
                if (!currentOwner()) return@launch
                val next = response.body ?: current ?: throw ApiFailure(502, "Server returned no agent list.")
                require(next.schemaVersion == 1 && next.threadId == id && (response.notModified || next.agents.size <= 20))
                require(next.agents.all { it.parentThreadId == id && it.id != id && it.readOnly })
                if (!response.notModified) require(WireJson.encodeToString(next).toByteArray(Charsets.UTF_8).size <= 64 * 1024)
                val displayed = when {
                    older && current != null -> next.copy(agents = (current.agents + next.agents).distinctBy { it.id })
                    !reset && current != null && current.agents.size > 20 -> next.copy(agents = (next.agents + current.agents).distinctBy { it.id }, nextCursor = current.nextCursor)
                    else -> next
                }
                if (displayed.agents.size > 100 || WireJson.encodeToString(displayed).toByteArray(Charsets.UTF_8).size > 256 * 1024) throw ApiFailure(413, "This agent list reached its mobile limit. Refresh to return to the first page.")
                requestOwner.retry.reset()
                view = view.copy(page = displayed, current = true, error = null)
            } catch (error: Exception) {
                if (error is CancellationException) throw error
                if (!currentOwner()) return@launch
                if (error is ApiFailure && error.status == 401) revoked(error.message)
                else {
                    requestOwner.retry.failed(error, now())
                    view = view.copy(current = false, error = error.message ?: "Agents could not be refreshed.")
                }
            } finally {
                if (requestOwner.read == currentCoroutineContext()[Job]) {
                    requestOwner.read = null
                    if (requestOwner === owner) view = view.copy(busy = false)
                }
            }
        }
        requestOwner.read = job; job.start()
    }

    fun openChild(id: String) {
        val reading = navigationContext(); val parentId = reading.threadId ?: return
        val capabilities = context().capabilities
        val participants = reading.participants.takeIf { capabilities?.activity == true }.orEmpty()
        val timeline = reading.timelineChildren.takeIf { capabilities?.timeline == true }.orEmpty()
        val children = view.page?.takeIf { it.threadId == parentId }?.agents.orEmpty() + participants + timeline
        children.find { it.id == id && it.parentThreadId == parentId && it.readOnly }?.let { openChild(it, reading) }
    }
    fun openTimelineChild(turnId: String, eventId: String) {
        if (context().capabilities?.timeline != true) return
        val reading = navigationContext()
        val child = eventChild(turnId, eventId) ?: return
        openChild(child, reading)
    }
    private fun openChild(child: SubagentSummary, reading: AgentNavigationContext) {
        val parentId = reading.threadId ?: return
        if (child.parentThreadId != parentId || !child.readOnly || child.id == parentId || reading.parents.any { it.chat.id == child.id }) return
        if (reading.parents.size >= 4) { view = view.copy(error = "Four agent levels are open. Go back to a parent before opening another level."); return }
        val history = reading.history?.takeIf { it.threadId == parentId }
        if (history != null && !windows.rememberChild(parentId, history, reading.timelines, reading.groups)) {
            view = view.copy(error = "The retained reading windows reached their memory limit. Go back before opening another agent."); return
        }
        val parent = ParentChat(reading.chat ?: Chat(parentId, "Conversation", 0, "unknown"), reading.subagent)
        navigate(AgentNavigation(Chat(child.id, child.title, child.updatedAt, child.phase), child, reading.parents + parent))
    }
    fun backToParent() {
        val reading = navigationContext(); val parent = reading.parents.lastOrNull() ?: return
        navigate(AgentNavigation(parent.chat, parent.subagent, reading.parents.dropLast(1), windows.takeHistory(parent.chat.id)))
    }
}
