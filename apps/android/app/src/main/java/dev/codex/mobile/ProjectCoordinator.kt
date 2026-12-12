package dev.codex.mobile

import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Job
import kotlinx.coroutines.delay
import kotlinx.coroutines.launch
import java.util.UUID

internal fun Exception.isProjectUnavailable() = this is ApiFailure && status == 404 && code == "project_unavailable"

// These checks finish before thread/start. Reusing the operation would replay the saved refusal.
private fun ApiFailure.isProjectCreationRefusal() = when (status) {
    404 -> isProjectUnavailable()
    409 -> code in setOf("project_membership_unverified", "project_changed", "desktop_project_changed", "project_folder_unavailable")
    503 -> code in setOf("projects_unavailable", "project_roots_unavailable", "project_budget_exceeded")
    else -> false
}

internal interface ProjectStorage {
    var projects: ProjectPage?
    var selectedProjectId: String?
    var pendingCreation: CreateThreadRequest?
    val catalog: ChatPage?
    fun projectChats(projectId: String): CatalogSnapshot?
    fun rememberProjectChats(projectId: String, snapshot: CatalogSnapshot)
    fun acceptCreation(projectId: String, catalog: ChatPage, folder: CatalogSnapshot)
}

internal data class ProjectContext(
    val selection: Int,
    val visible: Boolean,
    val connected: Boolean,
    val canList: Boolean,
    val canCreate: Boolean
)

internal data class ProjectView(
    val projects: ProjectPage? = null,
    val projectsBusy: Boolean = false,
    val projectsError: String? = null,
    val projectQuery: String = "",
    val selectedProjectId: String? = null,
    val projectChats: ChatPage? = null,
    val projectChatsBusy: Boolean = false,
    val projectChatsError: String? = null,
    val projectChatsCurrent: Boolean = false,
    val chatCreation: ChatCreationState? = null
)

internal class ProjectCoordinator(
    private val sessions: AuthorizedSession,
    private val storage: ProjectStorage,
    private val scope: CoroutineScope,
    private val now: () -> Long,
    private val context: () -> ProjectContext,
    private val persistLatest: suspend () -> Unit,
    private val scheduleSave: () -> Unit,
    private val revoked: suspend (String?) -> Unit,
    private val rememberChat: (ChatPage) -> Unit,
    private val catalogChanged: (ChatPage) -> Unit,
    private val openChat: (String) -> Unit,
    private val createdChat: (String) -> Unit,
    private val changed: (ProjectView) -> Unit
) {
    private var owner = 0
    private var lifecycle = 0
    private var projectGeneration = 0
    private var projectSearchGeneration = 0
    private var projectSearchJob: Job? = null
    private var projectsJob: Job? = null
    private var projectChatsJob: Job? = null
    private var creationJob: Job? = null
    private val projectRetry = ReadRetryBackoff()
    private var view = ProjectView()
        set(value) { field = value; changed(value) }

    fun restore() {
        val projectId = storage.selectedProjectId
        view = ProjectView(projects = storage.projects, selectedProjectId = projectId,
            projectChats = projectId?.let(storage::projectChats)?.page,
            chatCreation = storage.pendingCreation?.let { ChatCreationState(it, uncertain = true) })
    }

    fun stopObservation(except: Job? = null) {
        lifecycle++
        projectGeneration++
        listOfNotNull(projectSearchJob, projectsJob, projectChatsJob).filter { it != except }.forEach { it.cancel() }
        projectSearchJob = null
        projectsJob = null
        projectChatsJob = null
        view = view.copy(projectsBusy = false, projectChatsBusy = false, projectChatsCurrent = false)
    }

    fun clear(except: Job?) {
        owner++
        stopObservation(except)
        val retired = creationJob
        creationJob = null
        if (retired != except) retired?.cancel()
        view = ProjectView()
    }

    fun refreshProjects() = loadProjects(older = false)
    fun chatRenamed(id: String, name: String) {
        view = view.copy(projectChats = view.projectChats?.renamed(id, name))
    }
    fun moreProjects() = loadProjects(older = true)
    fun searchProjects(value: String) {
        val query = value.take(160)
        if (query == view.projectQuery) return
        projectSearchGeneration++; projectSearchJob?.cancel(); projectsJob?.cancel(); projectsJob = null
        view = view.copy(projectQuery = query, projects = null, projectsBusy = true, projectsError = null)
        projectSearchJob = scope.launch { delay(300); loadProjects(older = false) }
    }
    private fun loadProjects(older: Boolean, refreshCatalog: Boolean = false) {
        if (!context().visible || !context().canList || projectsJob?.isActive == true) return
        val current = view.projects; val cursor = if (older) current?.nextCursor ?: return else null
        val epoch = owner; val readLifecycle = lifecycle; val generation = projectSearchGeneration; val query = view.projectQuery.trim()
        projectsJob = scope.launch {
            view = view.copy(projectsBusy = true)
            try {
                val cached = storage.projects.takeIf { query.isEmpty() && !refreshCatalog }
                val revision = if (older) null else cached?.revision
                val response = sessions.authorized { this.projects(it, cursor, revision, query.takeIf { it.isNotEmpty() }) }
                if (epoch != owner || readLifecycle != lifecycle || generation != projectSearchGeneration) return@launch
                val next = response.body ?: cached ?: throw ApiFailure(502, "Server returned no project catalog.")
                val displayed = if (older && current != null) next.copy(projects = (current.projects + next.projects).distinctBy { it.id })
                    else if (response.notModified && current != null) current else next
                if (!older && query.isEmpty()) storage.projects = next
                view = view.copy(projects = displayed, projectsError = null)
                persistLatest()
            } catch (error: Exception) {
                if (error is CancellationException) throw error
                if (epoch != owner || readLifecycle != lifecycle || generation != projectSearchGeneration) return@launch
                if (error is ApiFailure && error.status == 401) revoked(error.message)
                else view = view.copy(projectsError = error.message ?: "Projects could not be refreshed.")
            } finally {
                if (epoch == owner && readLifecycle == lifecycle && generation == projectSearchGeneration) view = view.copy(projectsBusy = false)
            }
        }
    }
    fun selectProject(id: String?) {
        projectGeneration++; projectChatsJob?.cancel()
        storage.selectedProjectId = id
        view = view.copy(selectedProjectId = id, projectChats = id?.let(storage::projectChats)?.page, projectChatsBusy = false, projectChatsError = null, projectChatsCurrent = false)
        scheduleSave(); loadProjectChats(reset = true)
    }
    private fun returnToProjects() {
        projectGeneration++
        projectSearchGeneration++
        projectSearchJob?.cancel(); projectSearchJob = null
        projectsJob?.cancel(); projectsJob = null
        storage.selectedProjectId = null
        view = view.copy(selectedProjectId = null, projectChats = null, projectChatsBusy = false,
            projectChatsError = null, projectChatsCurrent = false, projects = null, projectsBusy = false, projectsError = null)
        scheduleSave()
        loadProjects(older = false, refreshCatalog = true)
    }
    fun createProjectChat(projectId: String, fromThreadId: String? = null) {
        if (!context().canCreate || creationJob?.isActive == true) return
        val projectless = projectId == PROJECTLESS_FILTER
        val targetId = projectId.takeUnless { projectless }
        val pending = storage.pendingCreation
        if (pending != null && (pending.projectId != targetId || pending.projectless != projectless || pending.fromThreadId != fromThreadId)) {
            view = view.copy(chatCreation = ChatCreationState(pending, uncertain = true)); return
        }
        val request = pending ?: CreateThreadRequest(UUID.randomUUID().toString(), targetId, fromThreadId, projectless)
        storage.pendingCreation = request
        runChatCreation(request)
    }
    fun retryChatCreation() { storage.pendingCreation?.let { if (creationJob?.isActive != true) runChatCreation(it) } }
    fun dismissChatCreation(forget: Boolean = false) {
        if (creationJob?.isActive == true) return
        if (forget) { storage.pendingCreation = null; scheduleSave() }
        view = view.copy(chatCreation = null)
    }
    fun openCreatedChat() {
        val created = view.chatCreation?.created ?: return
        selectProject(created.projectId ?: PROJECTLESS_FILTER); openChat(created.id)
        view = view.copy(chatCreation = null)
        createdChat(created.id)
    }
    private fun runChatCreation(request: CreateThreadRequest) {
        if (creationJob?.isActive == true) return
        val epoch = owner; val origin = context().selection
        fun current() = epoch == owner && context().connected
        view = view.copy(chatCreation = ChatCreationState(request, busy = true))
        creationJob = scope.launch {
            try {
                persistLatest() // Save the same operation ID before any network dispatch.
                if (!current()) return@launch
                val result = try {
                    sessions.authorized { this.createThread(it, request) }
                } catch (failure: ApiFailure) {
                    if (!failure.isProjectCreationRefusal()) throw failure
                    if (!current() || storage.pendingCreation != request) return@launch
                    storage.pendingCreation = null
                    try { persistLatest() }
                    catch (cancelled: CancellationException) { throw cancelled }
                    catch (_: Exception) { if (current()) scheduleSave() }
                    if (current()) view = view.copy(chatCreation = ChatCreationState(request, error = failure.message))
                    return@launch
                }
                if (!current()) return@launch
                if (result.status != "accepted") {
                    view = view.copy(chatCreation = ChatCreationState(request, uncertain = true)); return@launch
                }
                val chat = result.thread ?: throw ApiFailure(502, "The server did not confirm the created chat.")
                require(result.operationId == request.operationId && chat.projectId == request.projectId && (!request.projectless || chat.project == null))
                val folderId = request.projectId ?: PROJECTLESS_FILTER
                fun insert(page: ChatPage?) = (page ?: ChatPage(1, emptyList(), emptyList(), revision = "created", observedAt = now(), activityCoverage = "observed")).let {
                    it.copy(priority = it.priority.filterNot { row -> row.id == chat.id }, recent = listOf(chat) + it.recent.filterNot { row -> row.id == chat.id }, revision = "created:${chat.id}")
                }
                val folder = insert(storage.projectChats(folderId)?.page)
                val catalog = insert(storage.catalog)
                storage.acceptCreation(folderId, catalog, CatalogSnapshot(folder, now()))
                catalogChanged(catalog)
                if (view.selectedProjectId == folderId) view = view.copy(projectChats = folder)
                if (context().selection == origin) {
                    selectProject(folderId); openChat(chat.id)
                    view = view.copy(chatCreation = null)
                    createdChat(chat.id)
                } else view = view.copy(chatCreation = ChatCreationState(request, created = chat))
                persistLatest()
            } catch (error: Exception) {
                if (error is CancellationException) throw error
                if (!current()) return@launch
                val uncertain = error !is ApiFailure || error.status == 0 || error.status >= 500 || error.code in setOf("source_changed", "command_outcome_unknown")
                view = view.copy(chatCreation = ChatCreationState(request, error = error.message ?: "Chat creation could not be confirmed.", uncertain = uncertain))
            }
        }
    }
    fun refreshProjectChats() = loadProjectChats(reset = true)
    fun moreProjectChats() = loadProjectChats(reset = false, older = true)
    fun loadProjectChats(reset: Boolean, older: Boolean = false) {
        val filter = view.selectedProjectId ?: return
        if (reset || older) projectRetry.reset()
        if (!context().visible || !context().canList || projectChatsJob?.isActive == true) return
        if (!projectRetry.canRead(now())) return
        val current = view.projectChats; val cursor = if (older) current?.nextCursor ?: return else null
        val generation = projectGeneration; val epoch = owner
        fun currentFolder() = generation == projectGeneration && epoch == owner && view.selectedProjectId == filter
        projectChatsJob = scope.launch {
            view = view.copy(projectChatsBusy = true)
            try {
                val response = try {
                    sessions.authorized { this.projectChats(it, filter.takeUnless { it == PROJECTLESS_FILTER }, filter == PROJECTLESS_FILTER, cursor,
                        if (older) null else storage.projectChats(filter)?.page?.revision) }
                } catch (error: ApiFailure) {
                    if (filter == PROJECTLESS_FILTER || !error.isProjectUnavailable()) throw error
                    if (currentFolder()) returnToProjects()
                    return@launch
                }
                if (!currentFolder()) return@launch
                val next = response.body ?: storage.projectChats(filter)?.page ?: throw ApiFailure(502, "Server returned no project chats.")
                val priority = next.priority.map { it.id }.toSet()
                val displayed = when {
                    older && current != null -> next.copy(recent = (current.recent + next.recent).distinctBy { it.id }.filter { it.id !in priority })
                    !reset && current != null && current.recent.size > 10 -> next.copy(recent = (next.recent + current.recent).distinctBy { it.id }.filter { it.id !in priority }, nextCursor = current.nextCursor)
                    else -> next
                }
                if (!older) storage.rememberProjectChats(filter, CatalogSnapshot(next, now()))
                projectRetry.reset()
                view = view.copy(projectChats = displayed, projectChatsCurrent = true, projectChatsError = null)
                rememberChat(displayed)
                persistLatest()
            } catch (error: Exception) {
                if (error is CancellationException) throw error
                if (!currentFolder()) return@launch
                if (error is ApiFailure && error.status == 401) revoked(error.message)
                else {
                    projectRetry.failed(error, now())
                    view = view.copy(projectChatsCurrent = false, projectChatsError = error.message ?: "Project chats could not be refreshed.")
                }
            } finally {
                if (currentFolder()) view = view.copy(projectChatsBusy = false)
            }
        }
    }
}
