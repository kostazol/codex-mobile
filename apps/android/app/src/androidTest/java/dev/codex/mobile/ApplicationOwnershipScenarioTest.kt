package dev.codex.mobile

import android.content.ContextWrapper
import androidx.compose.runtime.collectAsState
import androidx.compose.runtime.getValue
import androidx.compose.ui.test.*
import androidx.compose.ui.test.junit4.createAndroidComposeRule
import androidx.lifecycle.ViewModel
import androidx.lifecycle.ViewModelProvider
import androidx.lifecycle.ViewModelStore
import androidx.test.platform.app.InstrumentationRegistry
import androidx.test.uiautomator.UiDevice
import java.io.File
import java.util.concurrent.CopyOnWriteArrayList
import java.util.concurrent.Executors
import java.util.concurrent.atomic.AtomicInteger
import java.util.concurrent.atomic.AtomicReference
import kotlin.coroutines.CoroutineContext
import kotlinx.coroutines.*
import org.junit.Assert.*
import org.junit.Rule
import org.junit.Test

class ApplicationOwnershipScenarioTest {
    @get:Rule val compose = createAndroidComposeRule<MainActivity>()
    @Test fun desktopCompatibilityWarningIsVisibleWithoutOpeningDetails() = runBlocking<Unit> {
        val reference = ComposerReferenceApi()
        val peer = object : MobileApi by reference {
            override suspend fun composer(token: String, id: String): ComposerOptions =
                throw ApiFailure(503, "Opaque compatibility detail", code = "desktop_incompatible", requiredAction = "adapt_pc_server")
        }
        var saved = SavedState(serverUrl = "https://reference.invalid", session = reference.session, selectedId = "reference-chat",
            drafts = mapOf("reference-chat" to "Independent compatibility draft"))
        val disk = object : PrivateStore {
            override suspend fun load() = saved
            override suspend fun save(value: SavedState) { saved = value }
        }
        val scope = CoroutineScope(SupervisorJob() + Dispatchers.Main.immediate)
        val c = MobileController({ peer }, disk, scope)
        try {
            compose.waitUntil(5000) { c.state.value.ready }
            compose.setFixtureContent { val state by c.state.collectAsState(); ChatTheme("dark") { MobileScreen(state, c) } }
            compose.openRetainedChat()
            compose.runOnIdle { c.foreground() }
            compose.waitUntil(8000) { c.state.value.conversationProblemsUi().requiresPcServerChanges }
            val context = InstrumentationRegistry.getInstrumentation().targetContext
            compose.onNodeWithTag("desktop-compatibility-title", useUnmergedTree = true).assertIsDisplayed()
                .assertTextEquals(context.getString(R.string.desktop_compatibility_title))
            compose.onNodeWithTag("desktop-compatibility-body", useUnmergedTree = true).assertIsDisplayed()
                .assertTextEquals(context.getString(R.string.desktop_compatibility_body))
            compose.onNodeWithTag("conversation-problem-close").assertDoesNotExist()
            compose.onNodeWithTag("draft-input").assertTextContains("Independent compatibility draft")
            assertEquals(reference.session.deviceId, saved.session?.deviceId)
            assertTrue(reference.sent.isEmpty())
            capture("desktop-compatibility", c, false)
        } catch (failure: Throwable) { runCatching { capture("desktop-compatibility", c) }; throw failure }
        finally { compose.runOnIdle { c.background() }; scope.coroutineContext.job.cancelAndJoin() }
    }
    @Test fun temporaryReadOutageRecoversTheMountedChatWithoutPressingRetry() = runBlocking<Unit> {
        val reference = ComposerReferenceApi()
        val attempts = AtomicInteger()
        var offline = true
        var failNextRead = false
        val page = HistoryPage(1, "reference-chat", listOf(Turn("turn", "completed", messages = listOf(
            Message("result", "assistant", "Retained source response")))), revision = "reconnected", observedAt = 1)
        val peer = object : MobileApi by reference {
            override suspend fun history(token: String, id: String, cursor: String?, revision: String?): Reply<HistoryPage> {
                attempts.incrementAndGet()
                if (offline || failNextRead) {
                    failNextRead = false
                    throw transportFailure(java.net.SocketException("Synthetic lost connection"))
                }
                return Reply(page)
            }
        }
        var saved = SavedState(serverUrl = "https://reference.invalid", session = reference.session, selectedId = "reference-chat",
            drafts = mapOf("reference-chat" to "Independent recovery draft"), snapshots = mapOf("reference-chat" to Snapshot(page, System.currentTimeMillis())))
        val disk = object : PrivateStore {
            override suspend fun load() = saved
            override suspend fun save(value: SavedState) { saved = value }
        }
        val scope = CoroutineScope(SupervisorJob() + Dispatchers.Main.immediate)
        val c = MobileController({ peer }, disk, scope)
        try {
            compose.waitUntil(5000) { c.state.value.ready }
            compose.setFixtureContent { val state by c.state.collectAsState(); ChatTheme("dark") { MobileScreen(state, c) } }
            compose.openRetainedChat()
            compose.runOnIdle { c.foreground() }
            compose.waitUntil(5000) { c.state.value.historyError != null }
            compose.onNodeWithTag("conversation-problems").assertDoesNotExist()
            // Read attempts can arrive from more than one trigger. Count them and
            // independently allow the footer its full presentation grace period.
            compose.waitUntil(12000) {
                attempts.get() >= 4 && compose.onAllNodesWithTag("conversation-retry").fetchSemanticsNodes().isNotEmpty()
            }
            compose.onNodeWithTag("conversation-retry").assertIsDisplayed()
            compose.onNodeWithTag("history-message-result").assertIsDisplayed()
            // Recover the peer without touching Retry or any other UI control.
            compose.runOnIdle { offline = false }
            compose.waitUntil(12000) { c.state.value.freshness == "Up to date" && conversationReadFailures(c.state.value).isEmpty() }
            compose.onNodeWithTag("conversation-problems").assertDoesNotExist()
            compose.onNodeWithTag("draft-input").assertTextContains("Independent recovery draft")
            compose.onNodeWithTag("history-message-result").assertIsDisplayed()
            assertEquals(reference.session.deviceId, saved.session?.deviceId)
            // A new transient failure gets a fresh grace period after the outage clears.
            compose.runOnIdle { failNextRead = true }
            compose.waitUntil(8000) { c.state.value.historyError != null }
            compose.onNodeWithTag("conversation-problems").assertDoesNotExist()
            compose.waitUntil(5000) { c.state.value.historyError == null }
            compose.onNodeWithTag("conversation-problems").assertDoesNotExist()
            capture("automatic-recovery", c, false)
        } catch (failure: Throwable) { runCatching { capture("automatic-recovery", c) }; throw failure }
        finally { compose.runOnIdle { c.background() }; scope.coroutineContext.job.cancelAndJoin() }
    }
    @Test fun catalogFailureDoesNotMarkFreshMountedHistoryOfflineAndClearsWithoutRetry() = runBlocking<Unit> {
        val reference = ComposerReferenceApi()
        val catalog = reference.chats(reference.session.accessToken, null, null).body!!
        val catalogRecovered = AtomicReference(false)
        val catalogRevisions = CopyOnWriteArrayList<String?>()
        val unchangedCatalogReads = AtomicInteger()
        val historyReads = AtomicInteger()
        val cause = "Synthetic chat catalog unavailable"
        val initial = HistoryPage(1, "reference-chat", listOf(Turn("turn", "completed", messages = listOf(
            Message("saved", "assistant", "Saved source response")))), revision = "saved", observedAt = 1)
        val peer = object : MobileApi by reference {
            override suspend fun chats(token: String, cursor: String?, revision: String?): Reply<ChatPage> {
                catalogRevisions += revision
                if (!catalogRecovered.get()) throw ApiFailure(503, cause, retryable = true)
                unchangedCatalogReads.incrementAndGet()
                return Reply(notModified = true)
            }
            override suspend fun history(token: String, id: String, cursor: String?, revision: String?): Reply<HistoryPage> {
                val attempt = historyReads.incrementAndGet()
                return Reply(initial.copy(turns = listOf(Turn("turn", "completed", messages = listOf(
                    Message("live", "assistant", "Fresh source response $attempt")))), revision = "fresh-$attempt", observedAt = attempt.toLong()))
            }
        }
        var saved = SavedState(serverUrl = "https://reference.invalid", session = reference.session, catalog = catalog,
            selectedId = "reference-chat", drafts = mapOf("reference-chat" to "Independent catalog recovery draft"),
            snapshots = mapOf("reference-chat" to Snapshot(initial, System.currentTimeMillis())))
        val disk = object : PrivateStore {
            override suspend fun load() = saved
            override suspend fun save(value: SavedState) { saved = value }
        }
        val scope = CoroutineScope(SupervisorJob() + Dispatchers.Main.immediate)
        val c = MobileController({ peer }, disk, scope)
        try {
            compose.waitUntil(5000) { c.state.value.ready }
            compose.setFixtureContent { val state by c.state.collectAsState(); ChatTheme("dark") { MobileScreen(state, c) } }
            compose.openRetainedChat()
            compose.runOnIdle { c.foreground() }
            compose.waitUntil(8000) { historyReads.get() >= 2 && !c.state.value.historyBusy && !c.state.value.listBusy }
            compose.runOnIdle {
                assertNull(c.state.value.historyError)
                assertEquals("Up to date", c.state.value.freshness)
                assertEquals(listOf(ConversationReadArea.Catalog), conversationReadFailures(c.state.value).map { it.area })
            }
            compose.onNodeWithTag("history-message-live").assertIsDisplayed()
            compose.onNodeWithText("Fresh source response", substring = true).assertIsDisplayed()
            compose.waitUntil(10000) { compose.onAllNodesWithTag("conversation-retry").fetchSemanticsNodes().isNotEmpty() }
            compose.onNodeWithTag("conversation-retry").assertIsDisplayed()
            compose.onNodeWithTag("conversation-problem-details").assertIsEnabled().performClick()
            compose.onNodeWithText(cause).assertIsDisplayed()
            compose.onNodeWithTag("conversation-problem-close").assertIsEnabled().performClick()
            // Restore only the failed source; automatic observation must accept
            // its unchanged response and remove the mounted recovery surface.
            compose.runOnIdle {
                // Initial feed browsing has its own unconditional catalog reads.
                // Measure revisions after the conversation is visibly mounted.
                catalogRevisions.clear()
                catalogRecovered.set(true)
            }
            compose.waitUntil(35000) { unchangedCatalogReads.get() > 0 && c.state.value.catalogCurrent && conversationReadFailures(c.state.value).isEmpty() }
            compose.onNodeWithTag("conversation-problems").assertDoesNotExist()
            compose.onNodeWithTag("history-message-live").assertIsDisplayed()
            compose.onNodeWithTag("draft-input").assertTextContains("Independent catalog recovery draft")
            assertTrue(catalogRevisions.isNotEmpty() && catalogRevisions.all { it == catalog.revision })
            assertEquals(reference.session, saved.session)
            assertEquals("Independent catalog recovery draft", saved.drafts["reference-chat"])
            assertTrue(reference.sent.isEmpty())
            capture("catalog-recovery", c, false)
        } catch (failure: Throwable) { runCatching { capture("catalog-recovery", c) }; throw failure }
        finally { compose.runOnIdle { c.background() }; scope.coroutineContext.job.cancelAndJoin() }
    }
    private val capabilities = Capabilities(commands = true, composer = true, questions = true, sessionStatus = true)
    private inner class Peer(name: String, private val retired: Boolean = false) : MobileApi by ComposerReferenceApi() {
        val session = Session(1, "$name-server", "$name-account", capabilities, "$name-device", "synthetic-access", "synthetic-refresh", Long.MAX_VALUE, Long.MAX_VALUE)
        val entered = CompletableDeferred<Unit>(); val release = CompletableDeferred<Unit>(); val job = AtomicReference<Job?>()
        val answers = CopyOnWriteArrayList<AnswerRequest>()
        override suspend fun pair(secret: String, operationId: String) = session
        override suspend fun refresh(token: String, operationId: String) = session
        val identityReads = AtomicInteger()
        override suspend fun identity(token: String): Identity {
            identityReads.incrementAndGet()
            return Identity(1, session.serverId, session.accountEpoch, capabilities)
        }
        override suspend fun chats(token: String, cursor: String?, revision: String?) = Reply(ChatPage(1, emptyList(), listOf(Chat("shared-chat", "Synthetic application work", 1, "idle"), Chat("other", "Other synthetic work", 1, "idle")), revision = "catalog", observedAt = 1000, activityCoverage = "complete"))
        override suspend fun history(token: String, id: String, cursor: String?, revision: String?) = Reply(HistoryPage(1, id, emptyList(), revision = "history", observedAt = 1000))
        override suspend fun composer(token: String, id: String) = ComposerOptions(models = listOf(ComposerModel("model-a", "Synthetic model", efforts = listOf("low"), defaultEffort = "low")), selectedModel = "model-a", selectedEffort = "low", canSend = true)
        override suspend fun questions(token: String, id: String, revision: String?) = Reply(QuestionPage(1, id, listOf(Question("q", "turn", "Choose a synthetic answer", emptyList())), revision = "questions", observedAt = 1000, canAnswer = true))
        override suspend fun sessionStatus(token: String, id: String) = SessionStatusPage(threadId = id, context = ContextUsage(100, 1000, 900, 10.0), observedAt = 1000)
        override suspend fun answer(token: String, id: String, body: AnswerRequest): CommandResult {
            job.set(currentCoroutineContext().job); answers += body; entered.complete(Unit)
            if (retired) withContext(NonCancellable) { release.await() } else release.await()
            return CommandResult(body.operationId, "accepted", "answer")
        }
        override suspend fun logout(token: String) {}
    }
    private suspend fun store(name: String, peer: Peer, io: CoroutineDispatcher = MobileExecution().io): EncryptedStore {
        val base = InstrumentationRegistry.getInstrumentation().targetContext
        val context = object : ContextWrapper(base) { override fun getNoBackupFilesDir() = File(base.noBackupFilesDir, "application-owner-$name").apply { mkdirs() } }
        return EncryptedStore(context, io).also { it.save(SavedState(serverUrl = "https://old.example.invalid", session = peer.session, selectedId = "shared-chat", drafts = mapOf("shared-chat" to "Original draft"))) }
    }
    private fun capture(name: String, c: MobileController?, failed: Boolean = true) {
        val instrumentation = InstrumentationRegistry.getInstrumentation(); val directory = instrumentation.targetContext.getExternalFilesDir(null)
        val suffix = if (failed) "$name-failure" else name
        if (failed) {
            val state = c?.state?.value
            File(directory, "application-owner-$suffix.txt").writeText("ready=${state?.ready}\npaired=${state?.session != null}\nanswering=${state?.answering}\npendingAnswer=${state?.pendingAnswer}\nquestionsCurrent=${state?.questionsCurrent}\nstatusVisible=${state?.sessionStatusVisible}\n")
        }
        UiDevice.getInstance(instrumentation).takeScreenshot(File(directory, "application-owner-$suffix.png"))
    }
    private fun show(c: MobileController) {
        compose.waitUntil(5000) { c.state.value.ready }
        compose.setFixtureContent { val state by c.state.collectAsState(); ChatTheme("dark") { MobileScreen(state, c) } }
        compose.openRetainedChat()
        compose.waitUntil(5000) { c.state.value.composer?.canSend == true && c.state.value.questionsCurrent }
    }
    private fun answer(text: String) {
        compose.onNodeWithTag("answer-question").assertIsEnabled().performClick()
        compose.onNodeWithTag("question-answer-input").performTextReplacement(text)
        compose.onNodeWithTag("question-send").assertIsEnabled().performClick()
    }

    @Test fun retiredAnswerCannotUnlockTheCurrentQuestionAcrossChatNavigation() = runBlocking<Unit> {
        val old = Peer("old", true); val fresh = Peer("new"); val disk = store("answer", old)
        val scope = CoroutineScope(SupervisorJob() + Dispatchers.Main.immediate)
        val c = MobileController({ if (it.contains("new")) fresh else old }, disk, scope)
        try {
            show(c); answer("Old held answer"); compose.waitUntil(5000) { old.entered.isCompleted }
            compose.runOnIdle { c.logout() }
            compose.waitUntil(5000) { c.state.value.let { it.session == null && !it.privateClearBusy && !it.privateClearPending } }
            compose.runOnIdle { c.pair("https://new.example.invalid", "synthetic-enrollment") }
            compose.waitUntil(5000) { c.state.value.session?.serverId == fresh.session.serverId }
            compose.runOnIdle { c.select("shared-chat") }
            compose.openRetainedChat()
            compose.waitUntil(5000) { c.state.value.questionsCurrent && c.state.value.composer?.canSend == true }
            compose.onNodeWithTag("draft-input").performTextReplacement("Independent current draft")
            answer("New held answer"); compose.waitUntil(5000) { fresh.entered.isCompleted }
            old.release.complete(Unit); compose.waitUntil(5000) { old.job.get()?.isCompleted == true }
            compose.runOnIdle { c.select("other") }; compose.waitUntil(5000) { c.state.value.selectedId == "other" && c.state.value.questionsCurrent }
            compose.runOnIdle { c.select("shared-chat") }; compose.waitUntil(5000) { c.state.value.selectedId == "shared-chat" && c.state.value.questionsCurrent }
            compose.runOnIdle { c.retryAnswer() }
            assertEquals(1, fresh.answers.size); assertTrue(c.state.value.answering)
            assertNull("An active answer must not present a delivery-recovery warning", c.state.value.answerError)
            assertEquals("Independent current draft", c.state.value.draft); assertEquals("New held answer", c.state.value.questionDrafts["q"])
            compose.onNodeWithTag("answer-question").assertIsEnabled().performClick()
            compose.onNodeWithTag("question-send").assertIsNotEnabled(); compose.onNodeWithTag("question-modal-retry").assertDoesNotExist()
            val durable = disk.load(); assertEquals(fresh.session, durable.session)
            assertEquals(fresh.answers.single(), durable.pendingAnswers["shared-chat"]?.request)
            capture("answer-pending", c, false)
        } catch (failure: Throwable) { runCatching { capture("answer", c) }; throw failure }
        finally { old.release.complete(Unit); fresh.release.complete(Unit); compose.runOnIdle { c.background() }; scope.coroutineContext.job.cancelAndJoin() }
    }

    @Test fun clearedViewModelRetainsItsLastUiAndReleasesOnlyItsInjectedSubscription() = runBlocking<Unit> {
        val executor = Executors.newSingleThreadExecutor { task -> Thread(task, "native-application-io") }.asCoroutineDispatcher()
        val dispatches = AtomicInteger(); val mainIo = AtomicInteger()
        val io = object : CoroutineDispatcher() {
            override fun dispatch(context: CoroutineContext, block: Runnable) {
                executor.dispatch(context) { dispatches.incrementAndGet(); if (android.os.Looper.myLooper() == android.os.Looper.getMainLooper()) mainIo.incrementAndGet(); block.run() }
            }
        }
        val peer = Peer("vm"); val disk = store("viewmodel", peer, io); val initialIo = dispatches.get()
        val models = ViewModelStore(); val available = AtomicReference<() -> Unit>(); val closes = AtomicInteger(); val owned = AtomicReference<Job?>()
        var c: MobileController? = null
        try {
            val dependencies = object : ControllerDependencies {
                override fun create(scope: CoroutineScope): MobileController { owned.set(scope.coroutineContext.job); return MobileController({ peer }, disk, scope) }
                override suspend fun prepare() {}
            }
            val network = NetworkAvailability { callback -> available.set(callback); AutoCloseable { closes.incrementAndGet() } }
            val vm = withContext(Dispatchers.Main.immediate) {
                ViewModelProvider(models, object : ViewModelProvider.Factory {
                    override fun <T : ViewModel> create(modelClass: Class<T>): T {
                        require(modelClass == MobileViewModel::class.java)
                        @Suppress("UNCHECKED_CAST")
                        return MobileViewModel(dependencies, network) as T
                    }
                })[MobileViewModel::class.java]
            }
            c = vm.controller; show(c)
            assertTrue(dispatches.get() > initialIo); assertEquals(0, mainIo.get())
            compose.onNodeWithTag("draft-input").performTextReplacement("Retained application draft")
            withTimeout(5000) { while (disk.load().drafts["shared-chat"] != "Retained application draft") delay(20) }
            compose.runOnIdle { vm.controller.openSessionStatus() }
            compose.onNodeWithTag("session-status-sheet").assertIsDisplayed()
            val reads = peer.identityReads.get()
            compose.runOnIdle { available.get().invoke() }
            compose.waitUntil(5000) { peer.identityReads.get() > reads }
            assertTrue(vm.state.value.sessionStatusVisible)
            compose.onNodeWithTag("session-status-sheet").assertIsDisplayed()
            compose.runOnIdle { models.clear() }; withTimeout(5000) { owned.get()!!.join() }
            assertEquals(1, closes.get())
            val retiredReads = peer.identityReads.get()
            compose.runOnIdle { available.get().invoke() }
            compose.onNodeWithTag("session-status-sheet").assertIsDisplayed()
            assertEquals(retiredReads, peer.identityReads.get())
            assertTrue(vm.state.value.sessionStatusVisible); assertEquals("Retained application draft", vm.state.value.draft)
            assertEquals("Retained application draft", disk.load().drafts["shared-chat"]); assertEquals(0, mainIo.get())
            capture("viewmodel-retired", c, false)
        } catch (failure: Throwable) { runCatching { capture("viewmodel", c) }; throw failure }
        finally { compose.runOnIdle { models.clear(); c?.background() }; owned.get()?.join(); executor.close() }
    }

    @Test fun replacedOrStoppedReadLoopSettlesItsWaiterAndPreservesTheMountedDraft() = runBlocking<Unit> {
        val peer = Peer("read-loop"); val disk = store("read-loop", peer)
        // Dispatch on Main after the current event, exercising cancellation before dispatch.
        val scope = CoroutineScope(SupervisorJob() + Dispatchers.Main)
        val c = MobileController({ peer }, disk, scope)
        try {
            show(c)
            compose.onNodeWithTag("draft-input").performTextReplacement("Independent observation draft")
            val previous = CompletableDeferred<Unit>(); val current = CompletableDeferred<Unit>()
            compose.runOnIdle {
                c.foreground(firstRead = previous); c.foreground(preserveHistory = true, firstRead = current)
                assertTrue("A cancelled Main event must settle its first-read waiter", previous.isCompleted)
            }
            compose.waitUntil(5000) { current.isCompleted && c.state.value.catalogCurrent && c.state.value.history?.threadId == "shared-chat" }
            compose.onNodeWithTag("draft-input").assertTextEquals("Independent observation draft")
            withTimeout(5000) { while (disk.load().drafts["shared-chat"] != "Independent observation draft") delay(20) }
            assertEquals(peer.session, disk.load().session); assertTrue(peer.answers.isEmpty())
            capture("read-loop", c, false)
            compose.runOnIdle {
                val stopped = CompletableDeferred<Unit>(); c.foreground(firstRead = stopped); c.background()
                assertTrue(stopped.isCompleted)
            }
        } catch (failure: Throwable) { runCatching { capture("read-loop", c) }; throw failure }
        finally { compose.runOnIdle { c.background() }; scope.coroutineContext.job.cancelAndJoin() }
    }
}
