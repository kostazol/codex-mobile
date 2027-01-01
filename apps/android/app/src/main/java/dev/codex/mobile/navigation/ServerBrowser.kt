package dev.codex.mobile

import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.coroutineScope
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.update
import kotlinx.coroutines.launch
import kotlinx.coroutines.sync.Semaphore
import kotlinx.coroutines.sync.withPermit

/** Reads the saved PC selected by the browser without switching the active conversation. */
internal class ServerBrowser(
    private val sessions: SessionRepository,
    private val persistence: PrivateStateRepository,
    private val state: MutableStateFlow<ScreenState>,
    private val currentServer: () -> Int,
    private val canChangeServer: () -> Boolean,
    private val scheduleSave: () -> Unit,
) {
    private var saved by persistence::value
    private val serverSelectionGeneration get() = currentServer()
    val activity = CrossServerActiveCatalog { origin ->
        sessions.authorizedOn(origin) { token -> checkNotNull(chats(token).body) }
    }

    internal suspend fun observeQuickServerActivity(connections: List<FeedConnection>,
        updated: (FeedConnection, FeedRead) -> Unit) = activity.observe(connections) { connection, page ->
        if (browseConnection(connection.origin) == connection) updated(connection, page)
    }

    internal suspend fun observeComputerReachability(
        origins: List<String>,
        updated: (String, ComputerReachability) -> Unit
    ) = coroutineScope {
        val generation = serverSelectionGeneration
        val probes = Semaphore(3)
        for (origin in origins.distinct()) launch {
            val result = probes.withPermit {
                try { sessions.computerReachability(origin) }
                catch (cancelled: CancellationException) { throw cancelled }
                catch (_: Exception) { ComputerReachability.Unverified }
            }
            if (generation == serverSelectionGeneration) updated(origin, result)
        }
    }

    internal suspend fun quickServerChats(origin: String, project: String?, cursor: String?): ChatPage =
        sessions.authorizedOn(origin) { token ->
            val result = if (project == null) chats(token, cursor)
            else projectChats(token, project.takeUnless { it == PROJECTLESS_FILTER }, project == PROJECTLESS_FILTER, cursor, null)
            checkNotNull(result.body)
        }

    internal suspend fun quickServerSearch(origin: String, project: String?, query: String, cursor: String?): ChatPage =
        sessions.authorizedOn(origin) { token ->
            searchChats(token, query, project.takeUnless { it == PROJECTLESS_FILTER }, project == PROJECTLESS_FILTER, cursor)
        }

    internal suspend fun quickServerLookup(connection: FeedConnection, ids: List<String>): ChatPage? {
        if (browseConnection(connection.origin) != connection) return null
        val result = sessions.authorizedOn(connection.origin) { token -> (this as? ChatLookupApi)?.lookupChats(token, ids) }
        return result.takeIf { browseConnection(connection.origin) == connection }
    }

    private suspend fun <T> onScheduler(origin: String, work: suspend MobileApi.(String) -> T): T =
        sessions.authorizedOnWithIdentity(origin) { token, identity ->
            if (!identity.capabilities.scheduledTasks) scheduledTasksUnavailable()
            work(token)
        }

    internal suspend fun scheduledTasks(origin: String): ScheduledTaskList =
        onScheduler(origin) { scheduledTasks(it) }

    internal suspend fun scheduledTask(origin: String, id: String, cursor: String? = null): ScheduledTaskDetailPage =
        onScheduler(origin) { scheduledTask(it, id, cursor) }

    internal suspend fun changeScheduledTask(origin: String, request: ScheduledTaskRequest): CreateThreadResult =
        onScheduler(origin) { changeScheduledTask(it, request) }

    internal suspend fun usageLimitAutoSettings(connection: FeedConnection, enabled: Boolean? = null): UsageLimitAutoSettings? {
        fun requirePairing() {
            if (browseConnection(connection.origin) != connection) throw ApiFailure(409, "The selected PC pairing changed.")
        }
        requirePairing()
        val result = sessions.authorizedOnWithIdentity(connection.origin) { token, identity ->
            requirePairing()
            when {
                !identity.capabilities.usageLimitAutoSettings -> null
                enabled == null -> usageLimitAutoSettings(token)
                !canChangeServer() -> throw ApiFailure(409, "The selected PC is changing.")
                else -> setUsageLimitAutoSettings(token, enabled)
            }
        }
        requirePairing()
        return result
    }

    internal suspend fun quickServerProjects(origin: String, cursor: String?, query: String? = null): ProjectPage =
        sessions.authorizedOn(origin) { token -> checkNotNull(projects(token, cursor, query = query).body) }

    internal fun browseConnection(origin: String): FeedConnection? {
        val profile = saved.takeIf { it.serverUrl == origin }
            ?: saved.inactiveServers.find { it.serverUrl == origin }
        return profile?.session?.let { FeedConnection(origin, it.serverId, it.deviceId, it.accountEpoch) }
    }

    internal fun browsePins(connection: FeedConnection): List<Project> =
        saved.takeIf { it.serverUrl == connection.origin }?.pinnedProjects
            ?: saved.inactiveServers.find { it.serverUrl == connection.origin }?.pinnedProjects.orEmpty()

    internal fun setBrowsePin(connection: FeedConnection, project: Project, pinned: Boolean): List<Project> {
        val pins = browsePins(connection)
        if (!canChangeServer() || browseConnection(connection.origin) != connection) return pins
        val updated = if (pinned) {
            if (!project.canPin() || pins.size >= MAX_PINNED_PROJECTS || pins.any { it.id == project.id }) return pins
            listOf(project) + pins
        } else pins.filterNot { it.id == project.id }
        return savePins(connection, updated)
    }

    internal fun refreshPinNames(connection: FeedConnection, projects: List<Project>): List<Project> {
        val known = projects.filter(Project::canPin).associateBy(Project::id)
        val updated = browsePins(connection).map { known[it.id] ?: it }
        return savePins(connection, updated)
    }

    private fun savePins(connection: FeedConnection, updated: List<Project>): List<Project> {
        if (browseConnection(connection.origin) != connection) return emptyList()
        val pins = browsePins(connection)
        if (!canChangeServer() || pins == updated) return pins
        if (saved.serverUrl == connection.origin) {
            saved = saved.copy(pinnedProjects = updated)
            state.update { it.copy(pinnedProjects = updated) }
        } else {
            saved = saved.copy(inactiveServers = saved.inactiveServers.map {
                if (it.serverUrl == connection.origin) it.copy(pinnedProjects = updated) else it
            })
        }
        scheduleSave()
        return updated
    }
}
