package dev.codex.mobile

import android.content.ClipData
import android.content.ClipboardManager
import android.content.ContextWrapper
import androidx.compose.runtime.collectAsState
import androidx.compose.runtime.getValue
import androidx.compose.ui.test.assertIsDisplayed
import androidx.compose.ui.test.assertIsEnabled
import androidx.compose.ui.test.assertIsOff
import androidx.compose.ui.test.assertIsOn
import androidx.compose.ui.test.assertIsSelected
import androidx.compose.ui.test.assertTextContains
import androidx.compose.ui.test.assertTextEquals
import androidx.compose.ui.test.hasAnyAncestor
import androidx.compose.ui.test.hasTestTag
import androidx.compose.ui.test.hasText
import androidx.compose.ui.test.junit4.createAndroidComposeRule
import androidx.compose.ui.test.onNodeWithContentDescription
import androidx.compose.ui.test.onNodeWithTag
import androidx.compose.ui.test.performClick
import androidx.compose.ui.test.performScrollTo
import androidx.compose.ui.test.performScrollToNode
import androidx.compose.ui.test.performTextReplacement
import androidx.test.platform.app.InstrumentationRegistry
import java.io.File
import java.net.URLEncoder
import java.util.concurrent.ConcurrentLinkedQueue
import java.util.concurrent.atomic.AtomicBoolean
import java.util.concurrent.atomic.AtomicInteger
import java.util.concurrent.atomic.AtomicReference
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.cancelAndJoin
import kotlinx.coroutines.job
import kotlinx.coroutines.runBlocking
import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Rule
import org.junit.Test

/** The production Compose screen and encrypted store with three independent synthetic PC APIs. */
class ServerConnectionsScenarioTest {
    @get:Rule val compose = createAndroidComposeRule<MainActivity>()

    private class Pc(name: String, private val transcriptionAvailable: Boolean? = false, private val codexClosed: Boolean = false,
        usageLimitAutoSettings: Boolean = false) {
        private val reference = ComposerReferenceApi()
        val origin = "https://$name.example.invalid"
        val title = "$name conversation"
        val enrollmentCode = "$name-enrollment".padEnd(43, 'A')
        val session = reference.session.copy(serverId = "$name-server", accountEpoch = "$name-host",
            deviceId = "$name-device", accessToken = "$name-access", refreshToken = "$name-refresh",
            capabilities = reference.session.capabilities.copy(dictation = transcriptionAvailable != false,
                usageLimitAutoSettings = usageLimitAutoSettings))
        val pairCount = AtomicInteger()
        val logoutCount = AtomicInteger()
        val defaultsReads = AtomicInteger()
        val automaticContinuation = AtomicBoolean()
        val automaticContinuationWrites = AtomicInteger()
        val defaultModel = ComposerModel("$name-fallback", "$name reasoning", efforts = listOf("low", "high"), defaultEffort = "low")
        val reachability = AtomicReference(ComputerReachability.Reachable)
        val api = object : MobileApi by reference {
            override suspend fun computerReachability() = reachability.get()

            override suspend fun pair(secret: String, operationId: String): Session {
                assertEquals(enrollmentCode, secret)
                pairCount.incrementAndGet()
                return session
            }

            override suspend fun identity(token: String): Identity {
                assertEquals(session.accessToken, token)
                return Identity(1, session.serverId, session.accountEpoch, session.capabilities)
            }

            override suspend fun dictationAvailable(token: String): Boolean {
                assertEquals(session.accessToken, token)
                return transcriptionAvailable ?: throw ApiFailure(503, "Synthetic transcription check failed")
            }

            override suspend fun desktopStatus(token: String): DesktopApplicationStatus {
                assertEquals(session.accessToken, token)
                return DesktopApplicationStatus(1, supported = true, running = !codexClosed,
                    hostInstance = "00000000-0000-4000-8000-000000000003", canStart = codexClosed, unavailableReason = null)
            }

            override suspend fun chats(token: String, cursor: String?, revision: String?): Reply<ChatPage> {
                assertEquals(session.accessToken, token)
                return Reply(ChatPage(1, emptyList(), listOf(Chat(CHAT, title, 1, "idle")),
                    revision = "$title-list", observedAt = 1, activityCoverage = "complete"))
            }

            override suspend fun newComposer(token: String): ComposerOptions {
                assertEquals(session.accessToken, token)
                defaultsReads.incrementAndGet()
                if (reachability.get() == ComputerReachability.Unreachable)
                    throw ApiFailure(503, "Synthetic PC is offline")
                return ComposerOptions(models = listOf(defaultModel))
            }

            override suspend fun usageLimitAutoSettings(token: String): UsageLimitAutoSettings {
                assertEquals(session.accessToken, token)
                return UsageLimitAutoSettings(automaticContinuation.get())
            }

            override suspend fun setUsageLimitAutoSettings(token: String, enabled: Boolean): UsageLimitAutoSettings {
                assertEquals(session.accessToken, token)
                automaticContinuationWrites.incrementAndGet()
                automaticContinuation.set(enabled)
                return UsageLimitAutoSettings(enabled)
            }

            override suspend fun logout(token: String) {
                logoutCount.incrementAndGet()
            }
        }
    }

    @Test fun changeAddressForOfflineComputerWithoutSwitchingOrReplacingItsPairing() = runBlocking<Unit> {
        val active = Pc("active")
        val laptop = Pc("laptop").apply { reachability.set(ComputerReachability.Unreachable) }
        val replacement = "https://new-laptop.example.invalid"
        val operations = ConcurrentLinkedQueue<String>()
        val replacementApi = object : MobileApi by laptop.api {
            override suspend fun computerReachability() = ComputerReachability.Reachable
            override suspend fun addressProof(deviceId: String, challenge: String): String {
                assertEquals(laptop.session.deviceId, deviceId)
                operations += "prove-address"
                return serverAddressProof(replacement, laptop.session, challenge)
            }
            override suspend fun refresh(token: String, operationId: String): Session {
                assertEquals(laptop.session.refreshToken, token)
                operations += "refresh-existing"
                return laptop.session
            }
        }
        val apis = mapOf(active.origin to active.api, laptop.origin to laptop.api, replacement to replacementApi)
        val initial = SavedState(serverUrl = active.origin, session = active.session, selectedId = CHAT,
            drafts = mapOf(CHAT to FIRST_DRAFT), inactiveServers = listOf(SavedState(serverUrl = laptop.origin,
                session = laptop.session, serverName = "Laptop", drafts = mapOf(CHAT to "Laptop draft"))))
        val store = object : PrivateStore {
            var saved = initial
            override suspend fun load() = saved
            override suspend fun save(value: SavedState) { saved = decodePrivateState(encodePrivateState(value)) }
        }
        val scope = CoroutineScope(SupervisorJob() + Dispatchers.Main.immediate)
        val controller = MobileController(apis::getValue, store, scope)
        try {
            compose.waitUntil(5000) { controller.state.value.ready }
            compose.setFixtureContent {
                val state by controller.state.collectAsState()
                ChatTheme("dark") { MobileScreen(state, controller) }
            }
            openSettings(hasChat = false)
            compose.onNodeWithTag("settings-computers").performScrollTo().assertIsEnabled().performClick()
            compose.onNodeWithTag("saved-server-${laptop.origin}").performScrollTo().assertIsEnabled().performClick()
            val status = compose.onNodeWithTag("settings-computer-connectivity-${laptop.origin}")
            fun awaitStatus(text: Int) = compose.waitUntil(5000) {
                runCatching { status.assertTextEquals(compose.activity.getString(text)) }.isSuccess
            }
            awaitStatus(R.string.settings_computer_unreachable)
            compose.onNodeWithTag("server-edit-address").performScrollTo().assertIsEnabled().performClick()
            compose.onNodeWithTag("secret-input").assertDoesNotExist()
            compose.onNodeWithTag("pair-mode-link").assertDoesNotExist()
            compose.onNodeWithTag("server-address-input").assertTextContains(laptop.origin).performTextReplacement(replacement)
            compose.onNodeWithTag("server-address-save").assertIsDisplayed().assertIsEnabled().performClick()
            compose.waitUntil(5000) { controller.state.value.serverAddress(laptop.origin) == replacement }
            compose.onNodeWithTag("server-address-dialog").assertDoesNotExist()
            compose.onNode(hasText(replacement)).assertIsDisplayed()
            awaitStatus(R.string.settings_computer_reachable)
            assertEquals(listOf("prove-address", "refresh-existing"), operations.toList())
            assertEquals(0, laptop.pairCount.get())
            assertEquals(0, laptop.logoutCount.get())
            assertEquals(active.origin, controller.state.value.serverUrl)
            assertEquals(FIRST_DRAFT, controller.state.value.draft)
            assertEquals(laptop.session, store.saved.inactiveServers.single().session)
            assertEquals("Laptop draft", store.saved.inactiveServers.single().drafts[CHAT])
        } finally {
            compose.runOnIdle { controller.background() }
            scope.coroutineContext.job.cancelAndJoin()
        }
    }

    @Test fun automaticContinuationSettingsOnlyChangeTheInspectedComputer() = runBlocking<Unit> {
        val active = Pc("active", usageLimitAutoSettings = true)
        val inspected = Pc("inspected", usageLimitAutoSettings = true)
        val servers = listOf(active, inspected).associateBy { it.origin }
        val initial = SavedState(serverUrl = active.origin, session = active.session, selectedId = CHAT,
            drafts = mapOf(CHAT to FIRST_DRAFT), inactiveServers = listOf(SavedState(serverUrl = inspected.origin, session = inspected.session)))
        val store = object : PrivateStore {
            private var saved = initial
            override suspend fun load() = saved
            override suspend fun save(value: SavedState) { saved = value }
        }
        val scope = CoroutineScope(SupervisorJob() + Dispatchers.Main.immediate)
        val controller = MobileController({ servers.getValue(it).api }, store, scope)
        try {
            compose.waitUntil(5000) { controller.state.value.ready }
            compose.setFixtureContent {
                val state by controller.state.collectAsState()
                ChatTheme("dark") { MobileScreen(state, controller) }
            }
            openSettings(hasChat = false)
            compose.onNodeWithTag("settings-computers").performScrollTo().assertIsEnabled().performClick()
            val pc = compose.onNodeWithTag("saved-server-${inspected.origin}")
            pc.performScrollTo().assertIsEnabled().performClick()
            val toggle = compose.onNodeWithTag("settings-usage-limit-auto")
            compose.waitUntil(5000) { runCatching { toggle.assertIsOff() }.isSuccess }
            toggle.performScrollTo().assertIsDisplayed().assertIsEnabled().performClick()
            compose.waitUntil(5000) { inspected.automaticContinuation.get() }
            toggle.assertIsOn()
            assertEquals(1, inspected.automaticContinuationWrites.get())
            assertEquals(0, active.automaticContinuationWrites.get())

            inspected.automaticContinuation.set(false)
            compose.waitUntil(25_000) { runCatching { toggle.assertIsOff() }.isSuccess }
            assertEquals(active.origin, controller.state.value.serverUrl)
            assertEquals(FIRST_DRAFT, controller.state.value.draft)
            assertEquals(1, inspected.automaticContinuationWrites.get())
        } finally {
            compose.runOnIdle { controller.background() }
            scope.coroutineContext.job.cancelAndJoin()
        }
    }

    @Test fun canSaveAndClearTheInactivePcNewChatFallbackFromSettings() = runBlocking<Unit> {
        val active = Pc("active")
        val inspected = Pc("inspected")
        val servers = listOf(active, inspected).associateBy { it.origin }
        val base = InstrumentationRegistry.getInstrumentation().targetContext
        val isolated = object : ContextWrapper(base) {
            override fun getNoBackupFilesDir() = File(base.noBackupFilesDir, "new-chat-default-settings").apply { mkdirs() }
        }
        val disk = EncryptedStore(isolated)
        disk.save(SavedState(serverUrl = active.origin, session = active.session, selectedId = CHAT,
            drafts = mapOf(CHAT to FIRST_DRAFT), inactiveServers = listOf(SavedState(serverUrl = inspected.origin, session = inspected.session))))
        val scope = CoroutineScope(SupervisorJob() + Dispatchers.Main.immediate)
        val controller = MobileController({ servers.getValue(it).api }, disk, scope)
        try {
            compose.waitUntil(5000) { controller.state.value.ready }
            compose.setFixtureContent {
                val state by controller.state.collectAsState()
                ChatTheme("dark") { MobileScreen(state, controller) }
            }
            openSettings(hasChat = false)
            compose.onNodeWithTag("settings-computers").performScrollTo().assertIsEnabled().performClick()
            val pc = compose.onNodeWithTag("saved-server-${inspected.origin}")
            pc.performScrollTo().assertIsEnabled().performClick()
            val setting = compose.onNodeWithTag("settings-new-chat-default")
            val automatic = compose.activity.getString(R.string.new_chat_default_automatic)
            val effort = compose.activity.getString(R.string.composer_effort_high)
            val generation = controller.state.value.serverSelectionGeneration
            setting.performScrollTo().assertIsDisplayed().assertTextContains(automatic)
            assertEquals(0, inspected.defaultsReads.get())
            setting.assertIsEnabled().performClick()
            val model = inspected.defaultModel
            val modelTag = "settings-new-chat-default-model-${model.id}"
            compose.waitUntil(5000) { inspected.defaultsReads.get() == 1 }
            val sheet = compose.onNodeWithTag("settings-new-chat-default-sheet")
            sheet.performScrollToNode(hasTestTag(modelTag))
            compose.onNodeWithTag(modelTag).assertIsEnabled().performClick()
            val effortTag = "settings-new-chat-default-effort-high"
            sheet.performScrollToNode(hasTestTag(effortTag))
            compose.onNodeWithTag(effortTag).assertIsEnabled().performClick()
            setting.assertTextContains(compose.activity.getString(R.string.new_chat_default_pair, model.label, effort))
            compose.waitUntil(5000) {
                runBlocking { disk.load().newChatDefaultChoice(inspected.origin) } == NewChatModelChoice(model.id, "high")
            }
            assertEquals(null, disk.load().newChatDefaultChoice(active.origin))

            compose.onNodeWithTag("settings-back").assertIsEnabled().performClick()
            pc.performScrollTo().assertIsEnabled().performClick()
            setting.performScrollTo().assertTextContains(compose.activity.getString(R.string.new_chat_default_pair, model.id, effort))
            assertEquals(1, inspected.defaultsReads.get())
            inspected.reachability.set(ComputerReachability.Unreachable)
            setting.assertIsEnabled().performClick()
            compose.waitUntil(5000) { inspected.defaultsReads.get() == 2 }
            compose.onNodeWithTag("settings-new-chat-default-automatic").assertIsEnabled().performClick()
            setting.assertTextContains(automatic)
            compose.waitUntil(5000) { runBlocking { disk.load().newChatDefaultChoice(inspected.origin) } == null }
            assertEquals(active.origin, controller.state.value.serverUrl)
            assertEquals(generation, controller.state.value.serverSelectionGeneration)
            assertEquals(FIRST_DRAFT, disk.load().drafts[CHAT])
            assertEquals(0, active.defaultsReads.get())
        } finally {
            compose.runOnIdle { controller.background() }
            scope.coroutineContext.job.cancelAndJoin()
        }
    }

    @Test fun addTwoMoreServersAndReturnToIndependentDraftsWithoutPairingAgain() = runBlocking {
        val first = Pc("first", transcriptionAvailable = true)
        val second = Pc("second")
        val third = Pc("third", transcriptionAvailable = null, codexClosed = true)
        val servers = listOf(first, second, third).associateBy { it.origin }
        val base = InstrumentationRegistry.getInstrumentation().targetContext
        val isolated = object : ContextWrapper(base) {
            override fun getNoBackupFilesDir() = File(base.noBackupFilesDir, "server-connections-scenario").apply { mkdirs() }
        }
        val disk = EncryptedStore(isolated)
        disk.save(SavedState(serverUrl = first.origin, session = first.session,
            selectedId = CHAT, drafts = mapOf(CHAT to FIRST_DRAFT)))
        val scope = CoroutineScope(SupervisorJob() + Dispatchers.Main.immediate)
        val controller = MobileController({ servers.getValue(it).api }, disk, scope)
        try {
            compose.waitUntil(5000) { controller.state.value.ready }
            compose.setFixtureContent {
                val state by controller.state.collectAsState()
                ChatTheme("dark") { MobileScreen(state, controller) }
            }
            compose.openRetainedChat()
            compose.onNodeWithTag("draft-input").assertTextEquals(FIRST_DRAFT)

            openSettings(hasChat = true)
            assertSettingsHeader(R.string.ui_settings)
            compose.onNodeWithTag("settings-notifications").performScrollTo().assertIsDisplayed()
            for (page in listOf("settings-dictation" to R.string.settings_dictation_tab, "settings-appearance" to R.string.ui_appearance)) {
                val section = page.first.removePrefix("settings-")
                compose.onNodeWithTag("settings-section-$section").performScrollTo().assertIsDisplayed().assertIsEnabled().performClick()
                compose.onNodeWithTag("settings-notifications").assertDoesNotExist()
                compose.onNodeWithTag(page.first).performScrollTo().assertIsDisplayed().assertIsEnabled().performClick()
                assertSettingsHeader(page.second, child = true)
                compose.onNodeWithTag("settings-back").assertIsEnabled().performClick()
                compose.onNodeWithTag(page.first).performScrollTo().assertIsDisplayed()
            }
            checkQuickSettingsAndSearch(controller)
            compose.leaveSettingsForChat()
            compose.onNodeWithTag("draft-input").assertTextEquals(FIRST_DRAFT)

            addServer(second, controller, pasteLink = true)
            compose.waitUntil(5000) { controller.state.value.catalog?.recent?.singleOrNull()?.title == second.title }
            openServerChat(second)
            compose.waitUntil(5000) { controller.state.value.selectedId == CHAT && controller.state.value.composer?.canSend == true }
            assertEquals("", controller.state.value.draft)
            compose.onNodeWithTag("draft-input").assertIsEnabled().performTextReplacement(SECOND_DRAFT)
            compose.waitUntil(5000) { controller.state.value.draft == SECOND_DRAFT }

            addServer(third, controller)
            second.reachability.set(ComputerReachability.Unreachable)
            openSettings(hasChat = false)
            checkNotificationShortcuts(controller, servers.values, second)
            compose.onNodeWithTag("settings-notifications").performScrollTo().assertIsDisplayed().assertIsEnabled().performClick()
            assertSettingsHeader(R.string.push_settings_title, child = true)
            val activeProfileId = pushProfileId(third.origin, third.session.serverId, third.session.deviceId)
            val activeProfile = compose.onNodeWithTag("settings-notification-profile-$activeProfileId")
            val activeMarker = compose.onNodeWithTag("settings-notification-active-$activeProfileId", useUnmergedTree = true)
            val notificationPc = compose.onNodeWithTag("settings-notification-pc")
            val notificationComputers = compose.onNodeWithTag("settings-notification-computers")
            val settingsBack = compose.onNodeWithTag("settings-back")
            activeProfile.performScrollTo().assertIsDisplayed()
                .assertTextContains(third.origin.removePrefix("https://"), substring = false)
            activeMarker.assertIsDisplayed()
            activeProfile.assertIsEnabled().performClick()
            val notificationTitle = third.origin.removePrefix("https://")
            assertSettingsHeader(notificationTitle, child = true)
            notificationPc.assertIsDisplayed().assertTextEquals(notificationTitle)
            compose.onNodeWithTag("push-enabled").performScrollTo().assertIsDisplayed()
            compose.onNodeWithTag("push-vibration").assertDoesNotExist()
            compose.onNodeWithTag("push-vibration-sheet").assertDoesNotExist()
            settingsBack.assertIsDisplayed().assertIsEnabled().performClick()
            compose.onNodeWithTag("push-vibration").performScrollTo().assertIsDisplayed()
            notificationComputers.performScrollTo().assertIsDisplayed().assertIsEnabled().performClick()
            assertSettingsHeader(R.string.settings_computers, child = true)
            servers.keys.forEach { origin -> compose.onNodeWithTag("saved-server-$origin").performScrollTo().assertIsDisplayed() }
            compose.onNode(hasTestTag("settings-computer-active-${third.origin}") and
                hasText(compose.activity.getString(R.string.settings_active_for_chats)) and
                hasAnyAncestor(hasTestTag("saved-server-${third.origin}")), useUnmergedTree = true).assertIsDisplayed()

            val firstCard = compose.onNodeWithTag("saved-server-${first.origin}")
            assertComputerLabel("settings-computer-connectivity-${third.origin}", R.string.settings_computer_reachable)
            assertComputerLabel("settings-computer-connectivity-${second.origin}", R.string.settings_computer_unreachable)
            firstCard.performScrollTo()
            val connectivity = assertComputerLabel("settings-computer-connectivity-${first.origin}", R.string.settings_computer_reachable)
            val dictation = assertComputerLabel("settings-computer-dictation-${first.origin}", R.string.settings_computer_supports_dictation)
            assertTrue("Reachability should be shown before dictation",
                connectivity.bottom <= dictation.top || connectivity.right <= dictation.left)
            compose.waitUntil(5000) {
                val statuses = controller.state.value.dictationServerStatuses
                statuses[second.origin] == DictationServerStatus.Unavailable &&
                    statuses[third.origin] == DictationServerStatus.Unknown
            }
            for (pc in listOf(second, third)) {
                compose.onNodeWithTag("settings-computer-dictation-${pc.origin}", useUnmergedTree = true)
                    .assertDoesNotExist()
            }

            compose.onNodeWithTag("saved-server-${third.origin}").performScrollTo()
                .assertIsDisplayed().assertIsEnabled().performClick()
            assertSettingsHeader(R.string.settings_computer, child = true)
            assertComputerLabel("settings-computer-connectivity-${third.origin}", R.string.settings_computer_reachable)
            assertComputerLabel("settings-computer-active-${third.origin}", R.string.settings_active_for_chats)
            assertComputerLabel("desktop-status", R.string.desktop_application_stopped)
            compose.onNodeWithTag("desktop-start").performScrollTo().assertIsDisplayed().assertIsEnabled()
            assertEquals(third.origin, controller.state.value.serverUrl)
            settingsBack.assertIsDisplayed().assertIsEnabled().performClick()

            firstCard.performScrollTo().assertIsDisplayed().assertIsEnabled().performClick()
            assertSettingsHeader(R.string.settings_computer, child = true)
            val activate = compose.onNodeWithTag("settings-activate-server")
            activate.performScrollTo().assertIsDisplayed().assertIsEnabled()
            assertEquals(third.origin, controller.state.value.serverUrl)
            settingsBack.assertIsDisplayed().assertIsEnabled().performClick()
            firstCard.performScrollTo().assertIsDisplayed()
            settingsBack.assertIsDisplayed().assertIsEnabled().performClick()
            activeProfile.performScrollTo().assertIsDisplayed()
                .assertTextContains(third.origin.removePrefix("https://"), substring = false)
            activeMarker.assertIsDisplayed()
            notificationComputers.performScrollTo().assertIsDisplayed().assertIsEnabled().performClick()
            firstCard.performScrollTo().assertIsDisplayed().assertIsEnabled().performClick()
            activate.performScrollTo().assertIsDisplayed().assertIsEnabled().performClick()
            compose.waitUntil(5000) { controller.state.value.serverUrl == first.origin && controller.state.value.selectedId == CHAT }
            compose.onNodeWithTag("draft-input").assertTextEquals(FIRST_DRAFT)

            second.reachability.set(ComputerReachability.Reachable)
            openOverview(hasChat = true)
            openServerChat(second)
            compose.waitUntil(5000) { controller.state.value.serverUrl == second.origin && controller.state.value.selectedId == CHAT }
            compose.onNodeWithTag("draft-input").assertTextEquals(SECOND_DRAFT)

            val restored = disk.load()
            assertEquals(second.session.refreshToken, restored.session?.refreshToken)
            assertEquals(mapOf(first.origin to first.session.refreshToken, third.origin to third.session.refreshToken),
                restored.inactiveServers.associate { it.serverUrl to it.session?.refreshToken })
            assertEquals(listOf(0, 1, 1), servers.values.map { it.pairCount.get() })
            assertEquals(listOf(0, 0, 0), servers.values.map { it.logoutCount.get() })
        } finally {
            compose.runOnIdle { controller.background() }
            scope.coroutineContext.job.cancelAndJoin()
        }
    }

    private fun checkQuickSettingsAndSearch(controller: MobileController) {
        val before = controller.state.value
        val awake = compose.onNodeWithTag("settings-quick-awake")
        for (enabled in listOf(!before.keepAwake, before.keepAwake)) {
            awake.performScrollTo().assertIsDisplayed().assertIsEnabled().performClick()
            compose.waitUntil(5000) { controller.state.value.keepAwake == enabled }
        }
        compose.onNodeWithTag("settings-search-open").assertIsDisplayed().assertIsEnabled().performClick()
        val search = compose.onNodeWithTag("settings-search-input")
        search.assertIsDisplayed().performTextReplacement("no-matching-setting")
        compose.onNodeWithTag("settings-search-empty").assertIsDisplayed()
        compose.onNodeWithTag("settings-search-clear").assertIsDisplayed().assertIsEnabled().performClick()
        compose.onNodeWithTag("settings-search-empty").assertDoesNotExist()
        search.performTextReplacement(compose.activity.getString(R.string.ui_appearance))
        compose.onNodeWithTag("settings-search-appearance").assertIsDisplayed().assertIsEnabled().performClick()
        assertSettingsHeader(R.string.ui_appearance, child = true)
        compose.onNodeWithTag("settings-back").assertIsDisplayed().assertIsEnabled().performClick()
        compose.onNodeWithTag("settings-search-input").assertDoesNotExist()
        assertSettingsHeader(R.string.ui_settings)
        val after = controller.state.value
        assertEquals(before.serverUrl, after.serverUrl)
        assertEquals(before.selectedId, after.selectedId)
        assertEquals(before.draft, after.draft)
    }

    private fun checkNotificationShortcuts(controller: MobileController, computers: Collection<Pc>, inactive: Pc) {
        fun profile(pc: Pc) = pushProfileId(pc.origin, pc.session.serverId, pc.session.deviceId)
        val before = controller.state.value
        for (pc in computers) {
            compose.onNodeWithTag("settings-quick-profile-${profile(pc)}").performScrollTo().assertIsDisplayed()
                .assertTextContains(pc.origin.removePrefix("https://"), substring = false)
            compose.onNodeWithTag("settings-quick-delivery-${profile(pc)}").performScrollTo().assertIsDisplayed()
        }
        compose.onNodeWithTag("settings-quick-profile-${profile(inactive)}").performScrollTo().assertIsEnabled().performClick()
        assertSettingsHeader(inactive.origin.removePrefix("https://"), child = true)
        compose.onNodeWithTag("settings-back").assertIsEnabled().performClick()
        assertSettingsHeader(R.string.ui_settings)
        compose.onNodeWithTag("settings-quick-quiet-hours").performScrollTo().assertIsDisplayed().assertIsEnabled().performClick()
        compose.onNodeWithTag("push-quiet-hours-sheet").assertIsDisplayed()
        compose.onNodeWithTag("push-quiet-hours-cancel").performScrollTo().assertIsEnabled().performClick()
        compose.onNodeWithTag("push-quiet-hours-sheet").assertDoesNotExist()
        assertEquals(before.serverSelectionGeneration, controller.state.value.serverSelectionGeneration)
        assertEquals(before.serverUrl, controller.state.value.serverUrl)
    }

    private fun addServer(pc: Pc, controller: MobileController, pasteLink: Boolean = false) {
        openSettings(hasChat = true)
        compose.onNodeWithTag("settings-computers").performScrollTo().assertIsDisplayed().assertIsEnabled().performClick()
        compose.onNodeWithTag("server-add").performScrollTo().assertIsDisplayed().assertIsEnabled().performClick()
        compose.onNodeWithTag("pair-mode-link").assertIsDisplayed().assertIsSelected()
        compose.onNodeWithTag("server-input").assertDoesNotExist()
        compose.onNodeWithTag("secret-input").assertDoesNotExist()
        compose.onNodeWithTag("pair-button").assertDoesNotExist()
        compose.onNodeWithTag("pair-qr-scan").performScrollTo().assertIsDisplayed().assertIsEnabled()
        if (pasteLink) {
            val clip = checkNotNull(compose.activity.getSystemService(ClipboardManager::class.java))
            val previous = compose.runOnIdle { clip.primaryClip }
            val origin = URLEncoder.encode(pc.origin, "UTF-8")
            try {
                compose.runOnIdle { clip.setPrimaryClip(ClipData.newPlainText("Pairing", "codexmobile://pair?v=2")) }
                compose.onNodeWithTag("pair-link-paste").performScrollTo().assertIsEnabled().performClick()
                compose.onNodeWithTag("pair-error").assertTextContains(compose.activity.getString(R.string.servers_invalid_pairing_link))
                compose.onNodeWithTag("pair-link-origin").assertDoesNotExist()
                compose.onNodeWithTag("pair-button").assertDoesNotExist()
                compose.runOnIdle {
                    clip.setPrimaryClip(ClipData.newPlainText("Pairing", "codexmobile://pair?v=1&origin=$origin&secret=${pc.enrollmentCode}"))
                }
                compose.onNodeWithTag("pair-link-paste").performScrollTo().assertIsDisplayed().assertIsEnabled().performClick()
                compose.onNodeWithTag("pair-link-origin").assertTextEquals(pc.origin)
                compose.onNodeWithTag("secret-input").assertDoesNotExist()
                assertEquals(0, pc.pairCount.get())
            } finally {
                compose.runOnIdle {
                    if (previous == null) clip.clearPrimaryClip() else clip.setPrimaryClip(previous)
                }
            }
        } else {
            compose.onNodeWithTag("pair-mode-manual").assertIsEnabled().performClick().assertIsSelected()
            compose.onNodeWithTag("pair-link-paste").assertDoesNotExist()
            compose.onNodeWithTag("server-input").performTextReplacement(pc.origin)
            compose.onNodeWithTag("pair-mode-link").performScrollTo().performClick()
            compose.onNodeWithTag("pair-mode-manual").performScrollTo().performClick()
            compose.onNodeWithTag("server-input").assertTextContains(pc.origin)
            compose.onNodeWithTag("secret-input").performTextReplacement(pc.enrollmentCode)
        }
        compose.onNodeWithTag("pair-button").performScrollTo().assertIsDisplayed().assertIsEnabled().performClick()
        compose.waitUntil(5000) { controller.state.value.session?.serverId == pc.session.serverId }
    }

    private fun openSettings(hasChat: Boolean) {
        openOverview(hasChat)
        compose.onNodeWithTag("drawer-settings").assertIsDisplayed().assertIsEnabled().performClick()
    }

    private fun assertComputerLabel(tag: String, labelId: Int): androidx.compose.ui.geometry.Rect {
        val label = compose.activity.getString(labelId)
        val matcher = hasTestTag(tag) and hasText(label)
        compose.waitUntil(5000) {
            compose.onAllNodes(matcher, useUnmergedTree = true).fetchSemanticsNodes().isNotEmpty()
        }
        return compose.onNode(matcher, useUnmergedTree = true).performScrollTo()
            .assertIsDisplayed().assertTextEquals(label).fetchSemanticsNode().boundsInRoot
    }

    private fun assertSettingsHeader(titleId: Int, child: Boolean = false) =
        assertSettingsHeader(compose.activity.getString(titleId), child)

    private fun assertSettingsHeader(title: String, child: Boolean) {
        val canvas = compose.onNodeWithTag("chat-canvas").fetchSemanticsNode().boundsInRoot
        val text = compose.onNode(hasText(title) and hasAnyAncestor(hasTestTag("remote-header")), useUnmergedTree = true)
            .assertIsDisplayed().fetchSemanticsNode().boundsInRoot
        assertEquals("$title title should be centered on the screen", canvas.center.x, text.center.x, 1f)
        val back = if (child) compose.onNodeWithTag("settings-back")
        else compose.onNodeWithContentDescription(compose.activity.getString(R.string.ui_back_chats))
        val control = back.assertIsDisplayed().assertIsEnabled().fetchSemanticsNode().boundsInRoot
        assertTrue("$title Back button should be left of the title", control.right <= text.left)
    }

    private fun openServerChat(pc: Pc) {
        val tag = "quick-chat-${pc.origin}-$CHAT"
        compose.onNodeWithTag("quick-active-list").performScrollToNode(hasTestTag(tag))
        compose.onNodeWithTag(tag).assertIsDisplayed().assertTextContains(pc.title).assertIsEnabled().performClick()
    }

    private fun openOverview(hasChat: Boolean) {
        if (hasChat) {
            compose.onNodeWithContentDescription(compose.activity.getString(R.string.ui_back_chats))
                .assertIsDisplayed().assertIsEnabled().performClick()
        }
        compose.onNodeWithTag("navigation-drawer").assertIsDisplayed()
    }

    private companion object {
        const val CHAT = "reference-chat"
        const val FIRST_DRAFT = "Original PC draft"
        const val SECOND_DRAFT = "Second PC draft"
    }
}
