package dev.codex.mobile

import kotlinx.coroutines.CompletableDeferred
import kotlinx.coroutines.ExperimentalCoroutinesApi
import kotlinx.coroutines.NonCancellable
import kotlinx.coroutines.test.runCurrent
import kotlinx.coroutines.test.runTest
import kotlinx.coroutines.withContext
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test

@OptIn(ExperimentalCoroutinesApi::class)
class ProjectCoordinatorRecoveryTest {
    private val tester = "https://tester.example.invalid"
    private val office = "https://office.example.invalid"
    private val retiredId = "retired-id"
    private val currentId = "current-id"

    @Test fun expiredProjectSnapshotRestartsWithoutMixingPreviouslySavedRows() = runTest {
        val api = ProjectApi("tester", projects(currentId, "catalog")).apply {
            loadFolder = { id ->
                when (folderIds.size) {
                    1 -> folder(id, "old").copy(nextCursor = "expired", catalogState = "refreshing")
                    2 -> throw ApiFailure(409, "Expired", code = "project_snapshot_expired")
                    else -> folder(id, "fresh").copy(catalogState = "current")
                }
            }
        }
        val store = ProjectStore(profile(tester, api, currentId))
        val controller = MobileController({ api }, store, backgroundScope) { 1_000 }
        runCurrent()
        controller.foreground()
        runCurrent()
        assertFalse(controller.state.value.projectChatsCurrent)
        controller.moreProjectChats()
        runCurrent()
        assertEquals(listOf(currentId, currentId, currentId), api.folderIds)
        assertEquals("fresh", controller.state.value.projectChats?.recent?.single()?.id)
        assertTrue(controller.state.value.projectChatsCurrent)
        assertNull(controller.state.value.projectChatsError)
        controller.background()
    }

    @Test fun reopeningTheSameSelectedIdOnAnotherPcUsesTheFreshFolderMetadata() = runTest {
        val testerApi = ProjectApi("tester", projects(currentId, "tester-projects"))
        val officeApi = ProjectApi("office", projects(currentId, "office-projects"))
        val stale = Chat("draft-chat", "Task", 5, "idle", project = "Old", projectId = retiredId)
        val officeProfile = profile(office, officeApi, currentId).copy(selectedChatSummary = stale)
        val store = ProjectStore(profile(tester, testerApi, currentId).copy(inactiveServers = listOf(officeProfile)))
        val controller = MobileController(mapOf(tester to testerApi, office to officeApi)::getValue, store, backgroundScope) { 1000 }
        runCurrent()
        controller.foreground()
        runCurrent()
        val fresh = stale.copy(project = "Moved", projectId = currentId)
        controller.openServerChat(office, fresh)
        runCurrent()
        assertEquals(office, controller.state.value.serverUrl)
        assertEquals(fresh, controller.state.value.selectedChat)
        assertEquals("$office draft", controller.state.value.draft)
        controller.background()
    }

    @Test fun restoredStaleFolderReloadsOnlyItsOwnCatalogAndRequiresReselection() = runTest {
        val oldCatalog = projects(retiredId, "old-revision")
        val newCatalog = projects(currentId, "new-revision")
        val oldReadStarted = CompletableDeferred<Unit>()
        val oldReadReleased = CompletableDeferred<Unit>()
        val testerApi = ProjectApi("tester", newCatalog).apply {
            loadProjects = { revision ->
                if (revision != oldCatalog.revision) newCatalog
                else {
                    oldReadStarted.complete(Unit)
                    withContext(NonCancellable) { oldReadReleased.await() }
                    oldCatalog
                }
            }
            loadFolder = { id ->
                if (id == retiredId) {
                    oldReadStarted.await()
                    throw staleProject()
                }
                folder(id, "tester-project-chat")
            }
        }
        val officeApi = ProjectApi("office", projects("office-id", "office-revision"))
        val officeProfile = profile(office, officeApi, "office-id")
        val pendingCreation = CreateThreadRequest("preserved-operation", projectId = retiredId)
        val testerProfile = profile(tester, testerApi, retiredId).copy(projects = oldCatalog,
            pendingCreation = pendingCreation, inactiveServers = listOf(officeProfile))
        val store = ProjectStore(testerProfile)
        val controller = MobileController(mapOf(tester to testerApi, office to officeApi)::getValue, store, backgroundScope) { 1000 }
        runCurrent()
        assertEquals(retiredId, controller.state.value.selectedProjectId)

        try {
            controller.foreground(); runCurrent()
            assertNull(controller.state.value.selectedProjectId)
            assertNull(controller.state.value.projectChats)
            assertNull(controller.state.value.projectChatsError)
            assertEquals(newCatalog, controller.state.value.projects)
            assertEquals(listOf(oldCatalog.revision, null), testerApi.projectRevisions)
            assertEquals(listOf(retiredId), testerApi.folderIds)
            assertNull(store.value.selectedProjectId)
            assertEquals(pendingCreation, store.value.pendingCreation)
            assertEquals(testerProfile.drafts, store.value.drafts)
            assertEquals(testerProfile.session, store.value.session)
            assertEquals(officeProfile, store.value.inactiveServers.single())
            assertTrue(officeApi.folderIds.isEmpty())
        } finally {
            oldReadReleased.complete(Unit)
        }
        runCurrent()
        assertEquals(newCatalog, controller.state.value.projects)
        controller.selectProject(currentId); runCurrent()
        assertEquals(listOf(retiredId, currentId), testerApi.folderIds)
        assertEquals("tester-project-chat", controller.state.value.projectChats?.recent?.single()?.id)
        controller.background()
    }

    @Test fun lateStaleFolderResponseCannotClearSelectionOnTheOtherPairedServer() = runTest {
        val requestStarted = CompletableDeferred<Unit>()
        val releaseRequest = CompletableDeferred<Unit>()
        val testerApi = ProjectApi("tester", projects(retiredId, "tester-revision")).apply {
            loadFolder = {
                requestStarted.complete(Unit)
                withContext(NonCancellable) { releaseRequest.await() }
                throw staleProject()
            }
        }
        // The same raw ID belongs to a live folder under the other HTTPS origin.
        val officeApi = ProjectApi("office", projects(retiredId, "office-revision"))
        val testerProfile = profile(tester, testerApi, retiredId)
        val officeProfile = profile(office, officeApi, retiredId)
        val store = ProjectStore(testerProfile.copy(inactiveServers = listOf(officeProfile)))
        val controller = MobileController(mapOf(tester to testerApi, office to officeApi)::getValue, store, backgroundScope) { 1000 }
        runCurrent(); controller.foreground(); runCurrent()
        assertTrue(requestStarted.isCompleted)

        try {
            controller.switchServer(office); runCurrent()
            assertEquals(office, controller.state.value.serverUrl)
            assertEquals(retiredId, controller.state.value.selectedProjectId)
            assertEquals("office-project-chat", controller.state.value.projectChats?.recent?.single()?.id)
        } finally {
            releaseRequest.complete(Unit)
        }
        runCurrent()
        assertEquals(retiredId, store.value.selectedProjectId)
        assertEquals(retiredId, store.value.inactiveServers.single().selectedProjectId)
        assertEquals("office-project-chat", controller.state.value.projectChats?.recent?.single()?.id)
        assertFalse(controller.state.value.projectChatsBusy)
        assertEquals(listOf(retiredId), officeApi.folderIds)
        controller.background()
    }

    @Test fun otherFolderErrorsKeepTheirSelectionAndErrorMessage() = runTest {
        val failures = listOf(ApiFailure(404, "Different failure", code = "thread_unavailable"),
            ApiFailure(503, "Membership unavailable", code = "projects_unavailable"))
        for (failure in failures) {
            val api = ProjectApi("tester", projects(currentId, "tester-revision")).apply { loadFolder = { throw failure } }
            val store = ProjectStore(profile(tester, api, currentId))
            val controller = MobileController({ api }, store, backgroundScope) { 1000 }
            runCurrent(); controller.foreground(); runCurrent()
            assertEquals(currentId, controller.state.value.selectedProjectId)
            assertEquals(currentId, store.value.selectedProjectId)
            assertEquals(failure.message, controller.state.value.projectChatsError)
            controller.background()
        }
    }

    private fun profile(origin: String, api: ProjectApi, projectId: String) = SavedState(
        serverUrl = origin, session = api.session, selectedProjectId = projectId, selectedId = "draft-chat",
        drafts = mapOf("draft-chat" to "$origin draft"), projects = api.catalog
    )

    private class ProjectStore(var value: SavedState) : PrivateStore {
        override suspend fun load() = value
        override suspend fun save(value: SavedState) { this.value = value }
    }

    private class ProjectApi(name: String, val catalog: ProjectPage) : MobileApi {
        val session = Session(1, "$name-server", "$name-owner", Capabilities(projects = true, createThreads = true),
            "$name-device", "$name-access", "$name-refresh", Long.MAX_VALUE, Long.MAX_VALUE)
        val projectRevisions = mutableListOf<String?>()
        val folderIds = mutableListOf<String>()
        var loadProjects: suspend (String?) -> ProjectPage = { catalog }
        var loadFolder: suspend (String) -> ChatPage = { folder(it, "$name-project-chat") }

        override suspend fun pair(secret: String, operationId: String): Session = error("Unexpected pairing")
        override suspend fun refresh(token: String, operationId: String): Session = error("Unexpected token refresh")
        override suspend fun identity(token: String) = Identity(1, session.serverId, session.accountEpoch, session.capabilities)
        override suspend fun chats(token: String, cursor: String?, revision: String?) = Reply(folder(null))
        override suspend fun history(token: String, id: String, cursor: String?, revision: String?) =
            Reply(HistoryPage(1, id, emptyList(), revision = "history", observedAt = 1000))
        override suspend fun logout(token: String): Unit = error("Unexpected logout")
        override suspend fun projects(token: String, cursor: String?, revision: String?, query: String?): Reply<ProjectPage> {
            projectRevisions += revision
            return Reply(loadProjects(revision))
        }
        override suspend fun projectChats(token: String, projectId: String?, projectless: Boolean, cursor: String?, revision: String?): Reply<ChatPage> {
            val id = requireNotNull(projectId)
            folderIds += id
            return Reply(loadFolder(id))
        }
    }

    private companion object {
        fun projects(id: String, revision: String) = ProjectPage(1, listOf(Project(id, "Workspace")), revision = revision, observedAt = 1000)
        fun folder(id: String?, chat: String? = null) = ChatPage(1, emptyList(), listOfNotNull(chat?.let { Chat(it, it, 1, "idle", projectId = id) }),
            revision = "folder-$id", observedAt = 1000, activityCoverage = "complete")
        fun staleProject() = ApiFailure(404, "This project is unavailable. Refresh the project list.", code = "project_unavailable")
    }
}
