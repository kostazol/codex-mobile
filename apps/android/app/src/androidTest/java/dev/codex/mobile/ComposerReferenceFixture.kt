package dev.codex.mobile

import androidx.compose.foundation.layout.*
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.Surface
import androidx.compose.runtime.collectAsState
import androidx.compose.runtime.getValue
import androidx.compose.runtime.CompositionLocalProvider
import androidx.compose.ui.platform.LocalConfiguration
import androidx.compose.ui.platform.LocalResources
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.unit.Density
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.test.junit4.ComposeContentTestRule
import androidx.compose.ui.unit.dp
import kotlinx.coroutines.CompletableDeferred
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.cancel
import android.content.res.Configuration
import androidx.test.platform.app.InstrumentationRegistry
import java.util.Locale

/** The shipped composables and controller, with synthetic state and no network transport. */
internal class ComposerReferenceFixture(selectedPlugins: List<String> = emptyList(), sessionConnect: Boolean = false,
    usageLimitAutoSettings: Boolean = false) {
    private val scope = CoroutineScope(SupervisorJob() + Dispatchers.Main.immediate)
    val api = ComposerReferenceApi(sessionConnect, usageLimitAutoSettings)
    private val store = object : PrivateStore {
        var value = SavedState(serverUrl = "https://reference.invalid", session = api.session,
            selectedId = "reference-chat", drafts = mapOf("reference-chat" to "Keep this independent draft"),
            composerSelections = mapOf("reference-chat" to ComposerSelection("reference-model-1", "medium", pluginIds = selectedPlugins)))
        override suspend fun load() = value
        override suspend fun save(value: SavedState) { this.value = value }
    }
    val controller = MobileController({ api }, store, scope)

    fun show(compose: ComposeContentTestRule, locale: String? = null, fontScale: Float? = null) {
        compose.waitUntil(5000) { controller.state.value.ready }
        compose.runOnIdle { controller.refreshComposer() }
        compose.waitUntil(5000) { controller.state.value.composer != null }
        if (api.queueItems.isNotEmpty()) {
            val expectedItems = api.queueItems.toList()
            // Queue observation deliberately requires a visible foreground session.
            // Enter the real lifecycle instead of bypassing that controller guard.
            compose.runOnIdle { controller.foreground() }
            compose.waitUntil(5000) {
                val state = controller.state.value
                state.queueCurrent && !state.queueBusy && state.queue?.threadId == "reference-chat" && state.queue?.items == expectedItems
            }
        }
        val baseContext = InstrumentationRegistry.getInstrumentation().targetContext
        val configuration = Configuration(baseContext.resources.configuration).apply { if (locale != null) setLocale(Locale.forLanguageTag(locale)); if (fontScale != null) this.fontScale = fontScale }
        val resourceContext = baseContext.createConfigurationContext(configuration)
        compose.setFixtureContent {
            // Localize resources without replacing the Activity context used by
            // activity-result launchers, dialog windows and the input connection.
            CompositionLocalProvider(LocalResources provides resourceContext.resources, LocalConfiguration provides configuration, LocalDensity provides Density(LocalDensity.current.density, configuration.fontScale)) {
            val state by controller.state.collectAsState()
            val imeVisible = rememberImeVisibility()
            ChatTheme("dark") {
                Surface(Modifier.fillMaxSize()) {
                    Box(Modifier.fillMaxSize().safeDrawingPadding().imePadding()) {
                        Column(Modifier.align(Alignment.BottomCenter).widthIn(max = 412.dp).fillMaxWidth()) {
                            // The queue is part of the shipped composer, including its
                            // bounded viewport while the keyboard is visible.
                            ChatComposer(state, controller)
                        }
                    }
                }
            }
            }
        }
    }

    fun close() { controller.background(); scope.cancel() }
}

internal class ComposerReferenceApi(sessionConnect: Boolean = false, usageLimitAutoSettings: Boolean = false) : MobileApi {
    private val capabilities = Capabilities(composer = true, commands = true, messageQueue = true, activity = true,
        sessionConnect = sessionConnect, usageLimitAutoSettings = usageLimitAutoSettings)
    var goal: ThreadGoal? = null
    var goalControls = true
    var goalContract: GoalPage? = null
    var goalContractTransitions = emptyMap<String, GoalPage>()
    val goalMutations = mutableListOf<GoalMutation>()
    var phase = "idle"
    var stoppedTurnId: String? = null
    var quotaFailedTurnId: String? = null
    var quotaRecovered = false
    var continuationGate: CompletableDeferred<Unit>? = null
    val continuations = mutableListOf<Pair<String, String>>()
    val quotaContinuations = mutableListOf<Pair<String, String>>()
    override suspend fun activity(token: String, id: String, revision: String?) = Reply(ActivityPage(1, id,
        turnId = stoppedTurnId ?: quotaFailedTurnId, phase = phase, items = emptyList(),
        revision = "$phase-${goalMutations.size}-${stoppedTurnId.orEmpty()}-${quotaFailedTurnId.orEmpty()}-$quotaRecovered",
        observedAt = 1, goalKnown = true, goal = goal, failure = quotaFailedTurnId?.let { TurnFailure(it, "usage_limit") },
        canContinue = phase == "idle" && stoppedTurnId != null || quotaFailedTurnId != null && quotaRecovered))
    override suspend fun continueInterruptedTurn(token: String, id: String, turnId: String): CommandResult {
        check(id == "reference-chat" && turnId == stoppedTurnId && phase == "idle")
        continuations += id to turnId
        continuationGate?.await()
        stoppedTurnId = null
        phase = "running"
        canStop = true
        return CommandResult("reference-continuation", "accepted", "retry_turn")
    }
    override suspend fun continueAfterUsageLimit(token: String, id: String, turnId: String): CommandResult {
        check(id == "reference-chat" && turnId == quotaFailedTurnId && quotaRecovered)
        quotaContinuations += id to turnId
        continuationGate?.await()
        quotaFailedTurnId = null
        phase = "running"
        canStop = true
        return CommandResult("reference-quota-continuation", "accepted", "retry_turn")
    }
    override suspend fun goal(token: String, id: String) = goalContract?.copy(threadId = id) ?: GoalPage(id, "goal-${goalMutations.size}", goal,
        if (!goalControls || goal == null) emptyList() else listOf("edit", "remove", if (goal!!.status == "active") "pause" else "resume"),
        if (goalControls) null else "Unsupported session connection", canCreate = goalControls && goal == null)
    override suspend fun mutateGoal(token: String, id: String, body: GoalMutation): CommandResult {
        check(goalControls && body.expectedRevision == (goalContract?.revision ?: "goal-${goalMutations.size}"))
        goalMutations += body
        goalContractTransitions[body.action]?.let { goalContract = it; goal = it.goal; return CommandResult(body.operationId, "accepted", "settings") }
        goal = if (body.action == "remove") null else if (body.action == "create") ThreadGoal(body.objective!!, status = "active") else goal?.copy(objective = body.objective ?: goal!!.objective, status = if (body.action == "pause") "paused" else "active")
        return CommandResult(body.operationId, "accepted", "settings")
    }
    val session = Session(1, "reference-server", "reference-account", capabilities, "reference-device", "synthetic-access", "synthetic-refresh", Long.MAX_VALUE, Long.MAX_VALUE)
    val sent = mutableListOf<MessageRequest>()
    var pluginsAvailable = true
    var fileUpload: FileUploadPolicy? = null
    var queueItems = emptyList<QueueItem>()
    var queueContract: QueuePage? = null
    val queueMutations = mutableListOf<QueueMutation>()
    val delivered = mutableListOf<MessageRequest>()
    private var queueRevision = 0
    var models = (1..40).map { index ->
        ComposerModel("reference-model-$index", "Reference model $index", "Synthetic catalog entry $index",
            efforts = if (index == 40) listOf("low", "high") else listOf("medium", "xhigh"),
            defaultEffort = if (index == 40) "low" else "medium")
    } + ComposerModel("reference-no-effort", "Reference without reasoning")
    var canSend = true
    var canStop = false
    var queueOnly = false
    var offersDesktopHandoff = false
    var desktopHandoffRefusal: ApiFailure? = null
    val desktopHandoffs = mutableListOf<String>()
    var lastSavedDesktopSettings: SavedDesktopComposerSettings? = null
    var speed: ComposerSpeed? = null
    var permissions = ComposerPermissions(true, "default", PERMISSION_PRESETS.toList(), true)
    val speedChanges = mutableListOf<ComposerSpeedChange>()
    override suspend fun changeSpeed(token: String, id: String, body: ComposerSpeedChange): CommandResult {
        speedChanges += body
        speed = ComposerSpeed(true, body.tier)
        return CommandResult(body.operationId, "accepted", "settings")
    }

    override suspend fun pair(secret: String, operationId: String) = session
    override suspend fun refresh(token: String, operationId: String) = session
    override suspend fun identity(token: String) = Identity(1, session.serverId, session.accountEpoch, capabilities)
    override suspend fun chats(token: String, cursor: String?, revision: String?) = Reply(ChatPage(1, emptyList(), listOf(Chat("reference-chat", "Reference conversation", 1, phase)), revision = "reference-list-$phase", observedAt = 1, activityCoverage = "observed"))
    override suspend fun history(token: String, id: String, cursor: String?, revision: String?) = Reply(HistoryPage(1, id, emptyList(), revision = "reference-history", observedAt = 1))
    override suspend fun composer(token: String, id: String) = ComposerOptions(models = models, selectedModel = models.first().id, selectedEffort = "medium", canSend = canSend, canStop = canStop, speed = speed, permissions = permissions,
        fileUpload = fileUpload, queueOnly = queueOnly, lastSavedDesktopSettings = lastSavedDesktopSettings,
        canAttemptDesktopHandoff = offersDesktopHandoff,
        plugins = if (pluginsAvailable) listOf(ComposerPlugin("reference-tools", "Reference tools")) else emptyList(),
        pluginsAvailable = pluginsAvailable, pluginsUnavailableReason = if (pluginsAvailable) null else "Synthetic plugin catalog is unavailable.")
    private fun queuePage(id: String) = queueContract?.copy(threadId = id, items = queueItems, revision = "reference-queue-$queueRevision") ?: QueuePage(1, id, queueItems, "reference-queue-$queueRevision", 1)
    override suspend fun queue(token: String, id: String, revision: String?) = Reply(queuePage(id))
    override suspend fun connectSession(token: String, id: String) {}
    override suspend fun connectDesktopHandoff(token: String, id: String) {
        check(phase == "idle" && queueOnly && offersDesktopHandoff)
        desktopHandoffs += id
        desktopHandoffRefusal?.let { throw it }
        queueOnly = false
        offersDesktopHandoff = false
        queueItems = queueItems.map { it.copy(canSendNow = true) }
        queueRevision++
    }
    override suspend fun changeQueue(token: String, id: String, mutation: QueueMutation): QueuePage {
        check(mutation.expectedRevision == queuePage(id).revision)
        val item = queueItems.single { it.id == mutation.itemId }
        queueMutations += mutation
        when (mutation.action) {
            "edit" -> queueItems = queueItems.map { if (it.id == item.id) it.copy(message = it.message.copy(text = mutation.text!!)) else it }
            "move" -> queueItems = queueItems.toMutableList().apply { remove(item); add(mutation.index!!, item) }
            "remove" -> queueItems = queueItems.filter { it.id != item.id }
            "send_now" -> { delivered += item.message; queueItems = queueItems.filter { it.id != item.id } }
            else -> error("This synthetic scenario does not implement ${mutation.action}")
        }
        queueRevision++
        return queuePage(id)
    }
    override suspend fun send(token: String, id: String, body: MessageRequest): CommandResult {
        sent += body
        return CommandResult(body.operationId, "accepted", "send")
    }
    override suspend fun logout(token: String) {}
}
