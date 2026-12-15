package dev.codex.mobile

import android.content.ContextWrapper
import androidx.compose.runtime.*
import androidx.compose.ui.test.*
import androidx.compose.ui.test.junit4.createAndroidComposeRule
import androidx.test.platform.app.InstrumentationRegistry
import androidx.test.uiautomator.UiDevice
import java.io.File
import kotlinx.coroutines.*
import org.junit.Assert.*
import org.junit.Rule
import org.junit.Test

/** Shipped screen/controller with real Keystore storage and controlled auth failures. */
class PermanentPairingScenarioTest {
    @get:Rule val compose = createAndroidComposeRule<MainActivity>()

    @Test fun cancelledRefreshReservationIsDurableBeforeTheRetriedRequest() = runBlocking {
        val base = InstrumentationRegistry.getInstrumentation().targetContext
        val isolated = object : ContextWrapper(base) {
            override fun getNoBackupFilesDir() = File(base.noBackupFilesDir, "cancelled-refresh-regression").apply { mkdirs() }
        }
        val actualStore = EncryptedStore(isolated)
        val reference = ComposerReferenceApi()
        val original = reference.session.copy(capabilities = Capabilities(), accessExpiresAt = 1)
        actualStore.save(SavedState(serverUrl = "https://reference.invalid", session = original, selectedId = "reference-chat", drafts = mapOf("reference-chat" to "Keep this paired draft")))
        val firstSaveEntered = CompletableDeferred<Unit>()
        var firstWrite = true
        val store = object : PrivateStore {
            override suspend fun load() = actualStore.load()
            override suspend fun save(value: SavedState) {
                if (firstWrite && value.pendingRefreshId != null) {
                    firstWrite = false; firstSaveEntered.complete(Unit); awaitCancellation()
                }
                actualStore.save(value)
            }
        }
        val observed = mutableListOf<Pair<String, String?>>()
        val api = object : MobileApi by reference {
            override suspend fun refresh(token: String, operationId: String): Session {
                assertEquals(original.refreshToken, token)
                observed += operationId to actualStore.load().pendingRefreshId
                return original.copy(accessToken = "recovered-access", accessExpiresAt = Long.MAX_VALUE)
            }
            override suspend fun identity(token: String) = Identity(1, original.serverId, original.accountEpoch, original.capabilities)
        }
        val scope = CoroutineScope(SupervisorJob() + Dispatchers.Main.immediate)
        val controller = MobileController({ api }, store, scope)
        try {
            compose.waitUntil(5000) { controller.state.value.ready }
            compose.runOnIdle { controller.foreground() }
            compose.waitUntil(5000) { firstSaveEntered.isCompleted }
            assertTrue(observed.isEmpty()); assertNull(actualStore.load().pendingRefreshId)
            compose.runOnIdle { controller.foreground() }
            compose.waitUntil(5000) { controller.state.value.freshness == "Up to date" }
            val dispatch = observed.single()
            assertEquals("The retried refresh must persist its ID before dispatch", dispatch.first, dispatch.second)
            val restored = EncryptedStore(isolated).load()
            assertEquals(original.refreshToken, restored.session!!.refreshToken)
            assertEquals("Keep this paired draft", restored.drafts["reference-chat"])
            assertNull(restored.pendingRefreshId)
        } finally { compose.runOnIdle { controller.background() }; scope.coroutineContext.job.cancelAndJoin() }
    }

    @Test fun refreshFailureKeepsChatAndKeyThroughControllerRecreationThenRecovers() = runBlocking {
        val instrumentation = InstrumentationRegistry.getInstrumentation()
        val base = instrumentation.targetContext
        val isolated = object : ContextWrapper(base) {
            override fun getNoBackupFilesDir() = File(base.noBackupFilesDir, "permanent-pairing-regression").apply { mkdirs() }
        }
        val testNow = System.currentTimeMillis()
        val writes = java.util.Collections.synchronizedList(mutableListOf<String>())
        val actualStore = EncryptedStore(isolated)
        val store = object : PrivateStore {
            override suspend fun load() = actualStore.load()
            override suspend fun save(value: SavedState) {
                writes.add("save-start pending=${value.pendingRefreshId != null} thread=${Thread.currentThread().name}")
                actualStore.save(value)
                writes.add("save-return pending=${value.pendingRefreshId != null}")
            }
        }
        val reference = ComposerReferenceApi()
        val original = reference.session.copy(capabilities = Capabilities(), accessExpiresAt = 1)
        var unavailable = true
        var revoked = false
        val refreshOperations = mutableListOf<String>()
        val api = object : MobileApi by reference {
            override suspend fun refresh(token: String, operationId: String): Session {
                assertEquals(original.refreshToken, token)
                refreshOperations += operationId
                writes.add("refresh-dispatch diskPending=${actualStore.load().pendingRefreshId != null}")
                if (unavailable) throw ApiFailure(401, "Synthetic failed refresh")
                return original.copy(accessToken = "recovered-access", accessExpiresAt = Long.MAX_VALUE)
            }
            override suspend fun identity(token: String): Identity {
                if (revoked) throw ApiFailure(401, "Synthetic explicit revocation", code = "device_revoked")
                return Identity(1, original.serverId, original.accountEpoch, original.capabilities)
            }
        }
        val history = HistoryPage(1, "reference-chat", listOf(Turn("saved-turn", "completed", testNow,
            listOf(Message("saved-message", "assistant", "Saved conversation stays visible")))), revision = "saved", observedAt = testNow)
        store.save(SavedState(serverUrl = "https://reference.invalid", session = original, selectedId = "reference-chat",
            drafts = mapOf("reference-chat" to "Keep this paired draft"), snapshots = mapOf("reference-chat" to Snapshot(history, testNow))))
        var ownerScope = CoroutineScope(SupervisorJob() + Dispatchers.Main.immediate)
        var controller = MobileController({ api }, store, ownerScope) { testNow }
        val shown = mutableStateOf(controller)
        try {
            compose.waitUntil(5000) { controller.state.value.ready }
            compose.setFixtureContent {
                key(shown.value) {
                    val state by shown.value.state.collectAsState()
                    ChatTheme("dark") { MobileScreen(state, shown.value) }
                }
            }
            compose.openRetainedChat()
            compose.waitUntil(5000) { controller.state.value.historyError != null }
            compose.onNodeWithTag("pair-mode-link").assertDoesNotExist()
            compose.onNodeWithTag("draft-input").assertTextEquals("Keep this paired draft")
            compose.onNodeWithText("Saved conversation stays visible").assertExists()
            assertEquals(original, EncryptedStore(isolated).load().session)
            val operation = EncryptedStore(isolated).load().pendingRefreshId
            File(base.getExternalFilesDir(null), "pairing-refresh-diagnostic.txt").writeText(
                "historyError=${controller.state.value.historyError}\nfreshness=${controller.state.value.freshness}\nrefreshAttempts=${refreshOperations.size}\npersistedRefreshPending=${operation != null}\n" + synchronized(writes) { writes.joinToString("\n") })
            assertNotNull("Failed refresh must retain its durable operation; historyError=${controller.state.value.historyError}, attempts=${refreshOperations.size}", operation)
            UiDevice.getInstance(instrumentation).takeScreenshot(File(base.getExternalFilesDir(null), "pairing-refresh-failure.png"))
            compose.runOnIdle { controller.background() }
            ownerScope.cancel()
            unavailable = false
            ownerScope = CoroutineScope(SupervisorJob() + Dispatchers.Main.immediate)
            controller = MobileController({ api }, EncryptedStore(isolated), ownerScope) { testNow }
            compose.waitUntil(5000) { controller.state.value.ready }
            compose.runOnIdle { shown.value = controller }
            compose.openRetainedChat()
            compose.waitUntil(5000) { controller.state.value.freshness == "Up to date" }
            compose.onNodeWithTag("pair-mode-link").assertDoesNotExist()
            compose.onNodeWithTag("draft-input").assertTextEquals("Keep this paired draft")
            val recovered = EncryptedStore(isolated).load()
            assertEquals(original.refreshToken, recovered.session!!.refreshToken)
            assertNull(recovered.pendingRefreshId)
            assertEquals(listOf(operation), refreshOperations.distinct())
            UiDevice.getInstance(instrumentation).takeScreenshot(File(base.getExternalFilesDir(null), "pairing-recovered.png"))
            revoked = true
            compose.onNodeWithTag("header-overflow").performClick()
            compose.onNodeWithTag("refresh-current-view").performClick()
            compose.waitUntil(5000) { controller.state.value.session == null }
            compose.onNodeWithTag("pair-mode-link").assertIsDisplayed()
            assertNull(EncryptedStore(isolated).load().session)
        } finally { compose.runOnIdle { controller.background() }; ownerScope.coroutineContext.job.cancelAndJoin() }
    }
}
