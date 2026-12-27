package dev.codex.mobile

import android.content.ContextWrapper
import androidx.compose.runtime.collectAsState
import androidx.compose.runtime.getValue
import androidx.compose.ui.test.*
import androidx.compose.ui.test.junit4.createAndroidComposeRule
import androidx.test.platform.app.InstrumentationRegistry
import androidx.test.uiautomator.UiDevice
import java.io.File
import java.util.concurrent.atomic.AtomicBoolean
import kotlinx.coroutines.*
import org.junit.Assert.*
import org.junit.Rule
import org.junit.Test

/** Shipped screen/controller and real Keystore, with two controlled API owners. */
class SessionBoundaryScenarioTest {
    @get:Rule val compose = createAndroidComposeRule<MainActivity>()
    private val capabilities = Capabilities(composer = true, commands = true, messageQueue = true)

    private fun session(name: String) = Session(1, "$name-server", "$name-host", capabilities, "$name-device", "$name-access", "$name-refresh", Long.MAX_VALUE, Long.MAX_VALUE)
    private suspend fun seeded(name: String, original: Session): EncryptedStore {
        val base = InstrumentationRegistry.getInstrumentation().targetContext
        val context = object : ContextWrapper(base) { override fun getNoBackupFilesDir() = File(base.noBackupFilesDir, "session-boundary-$name").apply { mkdirs() } }
        return EncryptedStore(context).also { it.save(SavedState(serverUrl = "https://old.example.invalid", session = original, selectedId = "reference-chat", drafts = mapOf("reference-chat" to "Keep the independent draft"))) }
    }
    private fun show(controller: MobileController) = compose.setFixtureContent {
        val state by controller.state.collectAsState()
        ChatTheme("dark") { MobileScreen(state, controller) }
    }
    private fun failure(name: String, controller: MobileController) {
        val instrumentation = InstrumentationRegistry.getInstrumentation(); val state = controller.state.value
        val directory = instrumentation.targetContext.getExternalFilesDir(null)
        File(directory, "session-boundary-$name-failure.txt").writeText("ready=${state.ready}\npaired=${state.session != null}\npairing=${state.pairing}\npairError=${state.pairError != null}\nselected=${state.selectedId != null}\nsending=${state.sending}\n")
        UiDevice.getInstance(instrumentation).takeScreenshot(File(directory, "session-boundary-$name-failure.png"))
    }

    private fun crossOwner(revocation: Boolean) = runBlocking {
        val original = session("old"); val fresh = session("new")
        val oldReference = ComposerReferenceApi(); val nextReference = ComposerReferenceApi()
        val entered = CompletableDeferred<Unit>(); val release = CompletableDeferred<Unit>(); var oldJob: Job? = null
        suspend fun oldFailure(code: String?): Nothing {
            oldJob = currentCoroutineContext().job; entered.complete(Unit)
            withContext(NonCancellable) { release.await() }
            throw ApiFailure(401, "Synthetic old owner failure", code = code)
        }
        val old = object : MobileApi by oldReference {
            override suspend fun identity(token: String): Identity {
                if (revocation) oldFailure("device_revoked")
                return Identity(1, original.serverId, original.accountEpoch, capabilities)
            }
            override suspend fun send(token: String, id: String, body: MessageRequest): CommandResult = oldFailure(null)
        }
        val next = object : MobileApi by nextReference {
            override suspend fun pair(secret: String, operationId: String) = fresh
            override suspend fun identity(token: String) = Identity(1, fresh.serverId, fresh.accountEpoch, capabilities)
        }
        val store = seeded(if (revocation) "revocation" else "retry", original)
        val scope = CoroutineScope(SupervisorJob() + Dispatchers.Main.immediate)
        val controller = MobileController({ if (it.contains("new")) next else old }, store, scope)
        try {
            compose.waitUntil(5000) { controller.state.value.ready }; show(controller)
            if (!revocation) {
                compose.openRetainedChat()
                compose.waitUntil(5000) { controller.state.value.composer?.canSend == true }
                compose.onNodeWithTag("draft-input").assertIsEnabled().performTextReplacement("Synthetic original request")
                // Text replacement opens the IME and moves the send button.
                // Settle that system transition before resolving its touch bounds.
                compose.waitUntil(5000) { compose.activity.window.decorView.rootWindowInsets?.isVisible(android.view.WindowInsets.Type.ime()) == true }
                UiDevice.getInstance(InstrumentationRegistry.getInstrumentation()).pressBack()
                compose.waitUntil(5000) { compose.activity.window.decorView.rootWindowInsets?.isVisible(android.view.WindowInsets.Type.ime()) == false }
                compose.waitForIdle()
                compose.onNodeWithTag("draft-input").assertTextEquals("Synthetic original request")
                compose.onNodeWithTag("send-message").assertIsDisplayed().assertIsEnabled().performClick()
            }
            compose.waitUntil(5000) { entered.isCompleted }
            compose.runOnIdle { controller.logout() }
            // The form appears before the previous device's local cleanup finishes.
            compose.waitUntil(5000) {
                controller.state.value.let { it.session == null && !it.privateClearBusy && !it.privateClearPending }
            }
            compose.onNodeWithTag("pair-mode-link").assertIsDisplayed().assertIsEnabled()
            compose.runOnIdle { controller.pair("https://new.example.invalid", "synthetic-enrollment") }
            compose.waitUntil(5000) { controller.state.value.session?.serverId == fresh.serverId }
            compose.runOnIdle { controller.select("reference-chat") }
            compose.openRetainedChat()
            compose.waitUntil(5000) { controller.state.value.composer?.canSend == true }
            compose.onNodeWithTag("draft-input").assertIsEnabled().performTextReplacement("Keep the new draft")
            release.complete(Unit); compose.waitUntil(5000) { oldJob?.isCompleted == true }
            compose.onNodeWithTag("pair-mode-link").assertDoesNotExist()
            compose.onNodeWithTag("draft-input").assertTextEquals("Keep the new draft")
            assertEquals(fresh, controller.state.value.session); assertEquals(fresh, store.load().session)
            assertTrue("The original payload must never reach the new host", nextReference.sent.isEmpty())
        } catch (error: Throwable) { runCatching { failure(if (revocation) "revocation" else "retry", controller) }; throw error }
        finally { release.complete(Unit); compose.runOnIdle { controller.background() }; scope.coroutineContext.job.cancelAndJoin() }
    }

    @Test fun lateUnauthorizedSendCannotReachTheNewHostOrChangeItsDraft() = crossOwner(false)
    @Test fun lateOldRevocationCannotRemoveTheNewHostFromTheScreenOrDisk() = crossOwner(true)

    @Test fun failedPairSaveKeepsTheWorkingScreenAndExactEnrollmentRetry() = runBlocking {
        val original = session("old"); val fresh = session("new"); val reference = ComposerReferenceApi(); var pairCalls = 0
        val old = object : MobileApi by reference { override suspend fun identity(token: String) = Identity(1, original.serverId, original.accountEpoch, capabilities) }
        val next = object : MobileApi by reference {
            override suspend fun pair(secret: String, operationId: String): Session { pairCalls++; return fresh }
            override suspend fun identity(token: String) = Identity(1, fresh.serverId, fresh.accountEpoch, capabilities)
        }
        val disk = seeded("commit", original); val refusing = AtomicBoolean(true)
        val committing = CompletableDeferred<Unit>(); val continueCommit = CompletableDeferred<Unit>()
        val store = object : PrivateStore {
            override suspend fun load() = disk.load()
            override suspend fun save(value: SavedState) {
                if (value.session?.serverId == fresh.serverId) {
                    if (refusing.get()) throw java.io.IOException("Synthetic private-store refusal")
                    if (!committing.isCompleted) { committing.complete(Unit); continueCommit.await() }
                }
                disk.save(value)
            }
        }
        val scope = CoroutineScope(SupervisorJob() + Dispatchers.Main.immediate)
        val controller = MobileController({ if (it.contains("new")) next else old }, store, scope)
        try {
            compose.waitUntil(5000) { controller.state.value.ready }; show(controller)
            compose.openRetainedChat()
            compose.waitUntil(5000) { controller.state.value.composer?.canSend == true }
            compose.runOnIdle { controller.pair("https://new.example.invalid", "synthetic-enrollment") }
            compose.waitUntil(5000) { controller.state.value.pairError != null && !controller.state.value.pairing }
            compose.onNodeWithTag("pair-mode-link").assertDoesNotExist()
            compose.onNodeWithTag("draft-input").assertTextEquals("Keep the independent draft")
            assertEquals(original, controller.state.value.session); assertEquals(original, disk.load().session)
            compose.runOnIdle { controller.foreground() }; compose.waitUntil(5000) { controller.state.value.freshness == "Up to date" }
            assertEquals(original, controller.state.value.session)
            refusing.set(false); compose.runOnIdle { controller.pair("https://new.example.invalid", "synthetic-enrollment") }
            compose.waitUntil(5000) { committing.isCompleted }
            compose.runOnIdle { controller.theme("light"); controller.keepAwake(false) }
            continueCommit.complete(Unit)
            compose.waitUntil(5000) { controller.state.value.session?.serverId == fresh.serverId }
            assertEquals(fresh, disk.load().session); assertEquals(1, pairCalls)
            assertEquals("light", disk.load().theme); assertFalse(disk.load().keepAwake)
            assertEquals("light", controller.state.value.theme); assertFalse(controller.state.value.keepAwake)
        } catch (error: Throwable) { runCatching { failure("commit", controller) }; throw error }
        finally { continueCommit.complete(Unit); compose.runOnIdle { controller.background() }; scope.coroutineContext.job.cancelAndJoin() }
    }
}
