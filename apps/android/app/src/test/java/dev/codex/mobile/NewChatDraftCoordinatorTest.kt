package dev.codex.mobile

import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.CompletableDeferred
import kotlinx.coroutines.ExperimentalCoroutinesApi
import kotlinx.coroutines.NonCancellable
import kotlinx.coroutines.test.StandardTestDispatcher
import kotlinx.coroutines.test.runCurrent
import kotlinx.coroutines.test.runTest
import kotlinx.coroutines.withContext
import org.junit.Assert.*
import org.junit.Rule
import org.junit.Test
import org.junit.rules.TemporaryFolder

@OptIn(ExperimentalCoroutinesApi::class)
class NewChatDraftCoordinatorTest {
    @get:Rule val folder = TemporaryFolder()

    @Test fun oversizedFirstMessageNeverCreatesAChatOrOverwritesTheSavedDraft() = runTest {
        val fixture = Fixture()
        val drafts = fixture.start(backgroundScope)
        drafts.start(fixture.destination(fixture.home)); runCurrent()
        val id = requireNotNull(drafts.state.value.activeId)
        val pasted = "a".repeat(15_999) + "\uD83C\uDF0D"
        drafts.updateText("Keep this")
        drafts.updateText(pasted)
        drafts.selectModelAndEffort()
        assertEquals(pasted, drafts.state.value.editorText)
        drafts.submit(); runCurrent()
        assertTrue(fixture.homePeer.creations.isEmpty() && fixture.homePeer.messages.isEmpty())
        drafts.close(); runCurrent()
        assertEquals("Keep this", fixture.disk.saved.newChatDrafts.getValue(id).text)
        drafts.resume(id); runCurrent()
        drafts.updateText(pasted)
        drafts.updateText(pasted.drop(1))
        drafts.submit(); runCurrent()
        assertEquals(pasted.drop(1), fixture.homePeer.messages.single().text)
    }

    private fun NewChatDraftCoordinator.selectModelAndEffort(model: String = "model-a", effort: String = "high") {
        selectModel(model)
        selectEffort(effort)
    }

    @Test fun newDraftModelChangeRetainsTheSupportedEffortOrNearestLowerChoice() = runTest {
        val fixture = Fixture()
        fixture.homePeer.models = listOf(
            ComposerModel("model-a", "Astra", efforts = listOf("low", "ultra", "persist"), defaultEffort = "low"),
            ComposerModel("model-b", "Sol", efforts = listOf("low", "ultra", "xhigh"), defaultEffort = "low"))
        val drafts = fixture.start(backgroundScope)
        drafts.start(fixture.destination(fixture.home)); runCurrent()
        drafts.selectModelAndEffort("model-a", "ultra")
        drafts.selectModel("model-b")
        assertEquals(NewChatModelChoice("model-b", "ultra"), drafts.state.value.active?.modelChoice)
        drafts.selectModelAndEffort("model-a", "persist")
        drafts.selectModel("model-b")
        assertEquals(NewChatModelChoice("model-b", "ultra"), drafts.state.value.active?.modelChoice)
        drafts.updateText("First message"); drafts.submit(); runCurrent()
        assertEquals("model-b", fixture.homePeer.messages.single().model)
        assertEquals("ultra", fixture.homePeer.messages.single().effort)
    }

    @Test fun openingAndAbandoningRemainLocalAndIndependentOfThreadDrafts() = runTest {
        val fixture = Fixture()
        val drafts = fixture.start(backgroundScope)
        drafts.start(fixture.destination(fixture.home))
        val first = drafts.state.value.activeId
        runCurrent()
        assertEquals(NewChatModelChoice("model-a", "low"), drafts.state.value.active?.modelChoice)
        drafts.close()
        runCurrent()
        assertTrue(fixture.disk.saved.newChatDrafts.isEmpty())

        drafts.start(fixture.destination(fixture.home))
        val second = requireNotNull(drafts.state.value.activeId)
        assertNotEquals(first, second)
        drafts.updateText("Keep this local draft")
        drafts.close()
        runCurrent()

        val restored = fixture.start(backgroundScope)
        restored.resume(second)
        runCurrent()
        assertEquals("Keep this local draft", restored.state.value.active?.text)
        assertEquals(mapOf("existing" to "Existing draft"), fixture.disk.saved.drafts)
        assertTrue(fixture.homePeer.creations.isEmpty() && fixture.homePeer.messages.isEmpty())
        assertTrue(fixture.officePeer.creations.isEmpty())
    }

    @Test fun closingDuringCreationKeepsTheLocalChatAndBackgroundAcceptanceDoesNotReplaceAnotherDraft() = runTest {
        val fixture = Fixture()
        val gate = CompletableDeferred<Unit>()
        fixture.homePeer.beforeCreation = { gate.await() }
        val drafts = fixture.start(backgroundScope)
        drafts.start(fixture.destination(fixture.home)); runCurrent()
        drafts.updateText("First background conversation")
        val firstId = requireNotNull(drafts.state.value.activeId)
        drafts.submit(); runCurrent()
        assertTrue(drafts.state.value.submitting)
        assertNotNull(fixture.disk.saved.newChatDrafts.getValue(firstId).creation)
        assertTrue(drafts.close())
        runCurrent()
        assertNull(drafts.state.value.activeId)
        assertTrue(firstId in drafts.state.value.submittingIds)
        assertEquals(firstId, drafts.state.value.matchingDrafts(null, null, "First background", emptyMap()).single().id)

        drafts.start(fixture.destination(fixture.office)); runCurrent()
        val secondId = requireNotNull(drafts.state.value.activeId)
        // An empty second editor is not persisted until it gets content.
        assertFalse(secondId in fixture.disk.saved.newChatDrafts)
        gate.complete(Unit); runCurrent()
        assertEquals(secondId, drafts.state.value.activeId)
        assertEquals("", drafts.state.value.active?.text)
        assertFalse(drafts.state.value.busy)
        assertTrue(fixture.opened.isEmpty())
        assertEquals(1, fixture.homePeer.messages.size)
        assertFalse(firstId in fixture.disk.saved.newChatDrafts)
        val shortcut = fixture.disk.saved.newChatShortcuts.getValue(firstId)
        assertEquals(fixture.home, shortcut.destination.origin)
        assertEquals("created", shortcut.chat.id)
        assertEquals("First background conversation", shortcut.chat.title)

        // The accepted summary survives a phone restart before the catalog catches up.
        val restored = fixture.start(backgroundScope)
        assertEquals(firstId, restored.state.value.matchingShortcuts(null, null, "First background", emptyMap(), emptySet()).single().key)
        assertTrue(restored.state.value.matchingShortcuts(fixture.office, null, "", emptyMap(), emptySet()).isEmpty())
        val target = shortcut.destination
        restored.catalogObserved(FeedConnection(target.origin, target.serverId, target.deviceId, "other-account"), setOf(shortcut.chat.id))
        assertTrue(firstId in restored.state.value.shortcuts)
        restored.catalogObserved(FeedConnection(target.origin, target.serverId, target.deviceId, target.accountEpoch), setOf(shortcut.chat.id))
        runCurrent()
        assertFalse(firstId in restored.state.value.shortcuts)
        restored.close(); runCurrent()
        assertFalse(firstId in fixture.disk.saved.newChatShortcuts)
    }

    @Test fun backgroundFirstSendRefusalKeepsTheCreatedThreadAndAllowsAnExplicitRetry() = runTest {
        val fixture = Fixture()
        val peer = fixture.homePeer
        val gate = CompletableDeferred<Unit>()
        peer.beforeMessage = { gate.await() }
        peer.refuseMessage = true
        val drafts = fixture.start(backgroundScope)
        drafts.start(fixture.destination(fixture.home)); runCurrent()
        drafts.updateText("Keep this first message")
        val id = requireNotNull(drafts.state.value.activeId)
        drafts.submit(); runCurrent()
        assertNotNull(fixture.disk.saved.newChatDrafts[id]?.message)
        assertEquals(id, drafts.boundDraft(fixture.home, "created")?.id)
        assertTrue(drafts.close())
        gate.complete(Unit); runCurrent()
        assertNull(drafts.state.value.activeId)
        assertEquals("Settings changed.", drafts.state.value.submissionErrors[id])
        assertNull(fixture.disk.saved.newChatDrafts[id]?.message)
        assertEquals("created", fixture.disk.saved.newChatDrafts[id]?.thread?.id)
        assertTrue(fixture.opened.isEmpty())
        assertTrue(drafts.resume(id)); runCurrent()
        assertEquals("Settings changed.", drafts.state.value.error)
        assertEquals("Keep this first message", drafts.state.value.active?.text)
        peer.refuseMessage = false
        drafts.updateText("Corrected first message"); drafts.submit(); runCurrent()
        assertEquals(listOf("Keep this first message", "Corrected first message"), peer.messages.map { it.text })
        assertEquals(1, peer.creations.size)
        assertEquals(listOf(fixture.home to "created"), fixture.opened)
    }

    @Test fun twoBackgroundNewChatsKeepIndependentDestinationsAndCompleteInEitherOrder() = runTest {
        val fixture = Fixture()
        val homeGate = CompletableDeferred<Unit>()
        val officeGate = CompletableDeferred<Unit>()
        fixture.homePeer.beforeMessage = { homeGate.await() }
        fixture.officePeer.beforeMessage = { officeGate.await() }
        val drafts = fixture.start(backgroundScope)
        drafts.start(fixture.destination(fixture.home)); runCurrent()
        drafts.updateText("Home conversation")
        val homeId = requireNotNull(drafts.state.value.activeId)
        drafts.submit(); runCurrent()
        assertTrue(drafts.close())
        drafts.start(fixture.destination(fixture.office)); runCurrent()
        drafts.updateText("Office conversation")
        val officeId = requireNotNull(drafts.state.value.activeId)
        drafts.submit(); runCurrent()
        assertTrue(drafts.close())
        assertEquals(setOf(homeId, officeId), drafts.state.value.submittingIds)
        officeGate.complete(Unit); runCurrent()
        assertEquals(setOf(homeId), drafts.state.value.submittingIds)
        assertEquals(fixture.office, drafts.state.value.shortcuts.getValue(officeId).destination.origin)
        assertEquals(homeId, drafts.boundDraft(fixture.home, "created")?.id)
        assertNull(drafts.boundDraft(fixture.office, "created"))
        homeGate.complete(Unit); runCurrent()
        assertTrue(drafts.state.value.submittingIds.isEmpty())
        assertEquals(setOf(homeId, officeId), drafts.state.value.shortcuts.keys)
        assertTrue(fixture.opened.isEmpty())
        assertEquals("Home conversation", fixture.homePeer.messages.single().text)
        assertEquals("Office conversation", fixture.officePeer.messages.single().text)
    }

    @Test fun confirmedFirstMessageSeedsTheCreatedChatEvenWhenTheComputerStillShowsItsDefault() = runTest {
        val fixture = Fixture()
        val peer = fixture.homePeer
        peer.models = listOf(ComposerModel("model-b", "Model B", efforts = listOf("xhigh", "ultra"), defaultEffort = "xhigh"))
        peer.lastSettings["created"] = NewChatModelChoice("model-b", "xhigh")
        val drafts = fixture.start(backgroundScope)
        drafts.start(fixture.destination(fixture.home)); runCurrent()
        drafts.selectModelAndEffort("model-b", "ultra")
        drafts.updateText("First message")
        drafts.submit(); runCurrent()

        assertEquals("ultra", peer.messages.single().effort)
        assertEquals(ComposerSelection(model = "model-b", effort = "ultra", pendingModelChoice = false), fixture.disk.saved.composerSelections["created"])
        assertTrue(fixture.disk.saved.inactiveServers.single().composerSelections.isEmpty())
        assertEquals(listOf(fixture.home to "created"), fixture.opened)
    }

    @Test fun lateFirstMessageReceiptKeepsTheNewerManualChoiceForTheCreatedChat() = runTest {
        val fixture = Fixture()
        val peer = fixture.homePeer
        peer.loseMessage = true
        val drafts = fixture.start(backgroundScope)
        drafts.start(fixture.destination(fixture.home)); runCurrent()
        drafts.selectModelAndEffort()
        drafts.updateText("First message")
        drafts.submit(); runCurrent()
        val id = fixture.disk.saved.newChatDrafts.keys.single()
        assertTrue(fixture.disk.saved.composerSelections.isEmpty())

        val manual = ComposerSelection(model = "model-b", effort = "medium")
        fixture.disk.save(fixture.disk.saved.copy(composerSelections = mapOf("created" to manual)))
        peer.receiptVisible = true
        val restored = fixture.start(backgroundScope)
        restored.resume(id); runCurrent()
        restored.submit(); runCurrent()
        assertEquals(peer.messages.single(), peer.receiptQueries.single())
        assertEquals(manual, fixture.disk.saved.composerSelections["created"])
        assertTrue(fixture.disk.saved.newChatDrafts.isEmpty())
    }

    @Test fun lostCreationAndMessageRepliesReconcileAcrossRestartWithoutReplayingTheMessage() = runTest {
        val fixture = Fixture()
        val peer = fixture.officePeer
        val sameIdAtHome = ComposerSelection(model = "model-b", effort = "medium")
        fixture.disk.save(fixture.disk.saved.copy(composerSelections = mapOf("created" to sameIdAtHome)))
        peer.loseCreation = true
        peer.loseMessage = true
        val drafts = fixture.start(backgroundScope)
        drafts.start(fixture.destination(fixture.office))
        drafts.updateText("First message")
        val id = requireNotNull(drafts.state.value.activeId)
        peer.inspectCreation = { assertEquals(it, fixture.disk.saved.newChatDrafts.getValue(id).creation) }
        peer.inspectMessage = {
            val durable = fixture.disk.saved.newChatDrafts.getValue(id)
            assertNull(durable.creation)
            assertEquals("created", durable.thread?.id)
            assertEquals(it, durable.message)
        }
        runCurrent()
        drafts.selectModelAndEffort()
        drafts.submit()
        drafts.submit()
        runCurrent()
        assertEquals(1, peer.creations.size)
        assertTrue(peer.messages.isEmpty())
        assertTrue(fixture.homePeer.creations.isEmpty())

        val continued = fixture.start(backgroundScope)
        continued.resume(id); runCurrent()
        continued.submit(); runCurrent()
        assertEquals(listOf(peer.creations.first(), peer.creations.first()), peer.creations)
        assertEquals(1, peer.messages.size)
        assertEquals(peer.messages.single(), fixture.disk.saved.newChatDrafts.getValue(id).message)
        assertEquals("model-a", peer.messages.single().model)
        assertEquals("high", peer.messages.single().effort)
        assertNull(fixture.disk.saved.lastMobileDestinations[fixture.office])
        assertTrue(fixture.disk.saved.inactiveServers.single().composerSelections.isEmpty())

        val recovery = fixture.start(backgroundScope)
        recovery.resume(id); runCurrent()
        recovery.submit(); runCurrent()
        assertEquals(listOf(peer.messages.single()), peer.receiptQueries)
        assertEquals(1, peer.messages.size)
        assertTrue(fixture.opened.isEmpty())
        assertTrue(fixture.disk.saved.inactiveServers.single().composerSelections.isEmpty())
        peer.receiptVisible = true
        recovery.submit(); runCurrent()
        assertEquals(listOf(fixture.office to "created"), fixture.opened)
        assertTrue(fixture.disk.saved.newChatDrafts.isEmpty())
        assertEquals(PROJECTLESS_FILTER, fixture.disk.saved.lastMobileDestination(fixture.office)?.projectFilter)
        assertEquals(NewChatModelChoice("model-a", "high"), fixture.disk.saved.lastMobileDestinations[fixture.office]?.modelChoice)
        assertEquals(ComposerSelection(model = "model-a", effort = "high", pendingModelChoice = false),
            fixture.disk.saved.inactiveServers.single().composerSelections["created"])
        assertEquals(sameIdAtHome, fixture.disk.saved.composerSelections["created"])
        assertEquals(1, peer.messages.size)
    }

    @Test fun queueOnlyAfterCreationAndSafeRejectionKeepTheCreatedThread() = runTest {
        val fixture = Fixture()
        val peer = fixture.homePeer
        peer.queueOnly = true
        val drafts = fixture.start(backgroundScope)
        drafts.start(fixture.destination(fixture.home))
        drafts.updateText("Keep this draft")
        runCurrent()
        drafts.selectModelAndEffort()
        drafts.submit(); runCurrent()
        assertEquals("created", drafts.state.value.active?.thread?.id)
        assertTrue(peer.messages.isEmpty())
        assertTrue(drafts.state.value.active?.destinationLocked == true)

        peer.queueOnly = false
        peer.refuseMessage = true
        drafts.submit(); runCurrent()
        assertNull(drafts.state.value.active?.message)
        assertEquals("created", drafts.state.value.active?.thread?.id)
        assertTrue(fixture.disk.saved.composerSelections.isEmpty())
        assertTrue(drafts.state.value.active?.destinationLocked == true)
        assertFalse(drafts.state.value.busy)
        drafts.selectPc(fixture.office)
        assertEquals(fixture.home, drafts.state.value.active?.destination?.origin)

        peer.refuseMessage = false
        drafts.submit(); runCurrent()
        assertEquals(1, peer.creations.size)
        assertEquals(2, peer.messages.size)
        assertNotEquals(peer.messages[0].operationId, peer.messages[1].operationId)
        assertEquals(listOf(fixture.home to "created"), fixture.opened)
    }

    @Test fun fileOnlyDraftSurvivesPcChangeAndUploadsOnlyOnSendToTheChosenPc() = runTest {
        val fixture = Fixture()
        val files = NewChatFiles(folder.newFolder(), StandardTestDispatcher(testScheduler))
        val drafts = fixture.start(backgroundScope, files)
        drafts.start(fixture.destination(fixture.home)); runCurrent()
        val bytes = "local document".toByteArray()
        drafts.stage(listOf(AttachmentSource("note.txt", "text/plain", bytes.size.toLong()) { bytes.inputStream() }))
        runCurrent()
        val id = requireNotNull(drafts.state.value.activeId)
        assertEquals("note.txt", fixture.disk.saved.newChatDrafts[id]?.files?.single()?.name)
        drafts.selectPc(fixture.office); runCurrent()
        drafts.selectProject(Project(PROJECTLESS_FILTER, "")); runCurrent()
        drafts.selectModel("model-b")
        assertEquals(NewChatModelChoice("model-b", "medium"), drafts.state.value.active?.modelChoice)
        drafts.selectEffort("xhigh")
        drafts.close(); runCurrent()
        assertTrue(fixture.homePeer.uploads.isEmpty() && fixture.officePeer.uploads.isEmpty())

        fixture.officePeer.folders[PROJECTLESS_FILTER] =
            folder(Chat("office-latest", "Latest work", 350, "idle", projectMembershipKnown = true))
        fixture.officePeer.lastSettings["office-latest"] = NewChatModelChoice("model-a", "high")
        val afterRestart = fixture.start(backgroundScope, files)
        afterRestart.resume(id); runCurrent()
        afterRestart.submit(); runCurrent()
        assertTrue(fixture.homePeer.creations.isEmpty() && fixture.homePeer.uploads.isEmpty())
        assertEquals(listOf("local document"), fixture.officePeer.uploads)
        val message = fixture.officePeer.messages.single()
        assertEquals("", message.text)
        assertEquals(listOf("office-upload"), message.attachmentIds)
        assertEquals("model-b", message.model)
        assertEquals("xhigh", message.effort)
        assertEquals(listOf(fixture.office to "created"), fixture.opened)
    }

    @Test fun missingOrIncompleteModelChoiceCannotUploadOrCreateAThread() = runTest {
        val fixture = Fixture()
        val peer = fixture.homePeer
        peer.models = listOf(ComposerModel("no-effort", "Model without advertised effort"))
        val files = NewChatFiles(folder.newFolder(), StandardTestDispatcher(testScheduler))
        val drafts = fixture.start(backgroundScope, files)
        drafts.start(fixture.destination(fixture.home)); runCurrent()
        val bytes = "local document".toByteArray()
        drafts.stage(listOf(AttachmentSource("note.txt", "text/plain", bytes.size.toLong()) { bytes.inputStream() }))
        runCurrent()

        assertNull(drafts.state.value.active?.modelChoice)
        drafts.selectModel("no-effort")
        drafts.submit(); runCurrent()

        assertTrue(peer.uploads.isEmpty())
        assertTrue(peer.creations.isEmpty())
        assertTrue(peer.messages.isEmpty())
        assertNull(drafts.state.value.active?.creation)
        assertEquals("note.txt", drafts.state.value.active?.files?.single()?.name)
        assertNull(fixture.disk.saved.lastMobileDestinations[fixture.home])
    }

    @Test fun lastSuccessfulPairSeedsNewDraftsOnlyForTheSamePairing() = runTest {
        val fixture = Fixture()
        val drafts = fixture.start(backgroundScope)
        drafts.start(fixture.destination(fixture.home)); runCurrent()
        drafts.selectModelAndEffort("model-b", "xhigh")
        drafts.updateText("Successful first message")
        drafts.submit(); runCurrent()
        assertEquals(NewChatModelChoice("model-b", "xhigh"), fixture.disk.saved.lastMobileDestinations[fixture.home]?.modelChoice)

        val restored = fixture.start(backgroundScope)
        restored.start(fixture.destination(fixture.home)); runCurrent()
        assertEquals("model-b", restored.state.value.active?.selection?.model)
        assertEquals("xhigh", restored.state.value.active?.selection?.effort)
        restored.selectProject(Project("another-project", "Another project")); runCurrent()
        assertEquals(NewChatModelChoice("model-a", "low"), restored.state.value.active?.modelChoice)
        restored.selectPc(fixture.office); runCurrent()
        assertEquals(NewChatModelChoice("model-a", "low"), restored.state.value.active?.modelChoice)
        restored.selectPc(fixture.home); runCurrent()
        assertEquals("model-b", restored.state.value.active?.selection?.model)
        assertEquals("xhigh", restored.state.value.active?.selection?.effort)

        val savedWithProjectEvidence = fixture.disk.saved
        val remembered = savedWithProjectEvidence.lastMobileDestinations.getValue(fixture.home)
        fixture.disk.save(savedWithProjectEvidence.copy(lastMobileDestinations =
            mapOf(fixture.home to remembered.copy(modelChoiceProject = null))))
        val previousVersion = fixture.start(backgroundScope)
        previousVersion.start(fixture.destination(fixture.home)); runCurrent()
        assertEquals(NewChatModelChoice("model-a", "low"), previousVersion.state.value.active?.modelChoice)

        fixture.disk.saved = savedWithProjectEvidence.copy(session = fixture.homePeer.session.copy(deviceId = "replacement-device"))
        val rePaired = fixture.start(backgroundScope)
        rePaired.start(fixture.destination(fixture.home)); runCurrent()
        assertEquals(NewChatModelChoice("model-a", "low"), rePaired.state.value.active?.modelChoice)
    }

    @Test fun autoChoiceUsesTheNewestThreadInTheExactPcAndProjectThenReadsDesktopSettings() = runTest {
        val fixture = Fixture()
        val home = fixture.homePeer
        val office = fixture.officePeer
        fixture.setDefault(fixture.home, NewChatModelChoice("model-a", "high"))
        home.folders["alpha"] = ChatPage(1,
            priority = listOf(Chat("latest", "Latest", 300, "running", projectId = "alpha")),
            recent = listOf(Chat("earlier", "Earlier", 100, "idle", projectId = "alpha"),
                Chat("previous", "Previous", 200, "idle", projectId = "alpha")),
            revision = "alpha", observedAt = 1000, activityCoverage = "observed")
        home.lastSettings["latest"] = NewChatModelChoice("model-b", "xhigh")
        home.folders[PROJECTLESS_FILTER] = folder(Chat("projectless", "No project", 400, "idle", projectMembershipKnown = true))
        home.desktopSettings["projectless"] = SavedDesktopComposerSettings("model-b", "medium")
        office.folders["alpha"] = folder(Chat("latest", "Office thread with the same ID", 650, "idle", projectId = "alpha"))
        office.lastSettings["latest"] = NewChatModelChoice("model-a", "high")

        val drafts = fixture.start(backgroundScope)
        drafts.start(fixture.destination(fixture.home).withProject("alpha", null)); runCurrent()
        assertEquals(NewChatModelChoice("model-b", "xhigh"), drafts.state.value.active?.modelChoice)
        assertEquals(listOf("alpha" to false), home.projectReads)
        assertEquals(listOf("latest"), home.composerReads)
        assertTrue(office.projectReads.isEmpty())

        drafts.updateText("Keep this request")
        drafts.selectProject(Project(PROJECTLESS_FILTER, "")); runCurrent()
        assertEquals(NewChatModelChoice("model-b", "medium"), drafts.state.value.active?.modelChoice)
        assertEquals(null to true, home.projectReads.last())

        drafts.selectPc(fixture.office); runCurrent()
        drafts.selectProject(Project("alpha", "Alpha")); runCurrent()
        assertEquals(NewChatModelChoice("model-a", "high"), drafts.state.value.active?.modelChoice)
        assertEquals("alpha" to false, office.projectReads.last())
        assertEquals(listOf("latest"), office.composerReads)
        assertEquals("Keep this request", drafts.state.value.active?.text)
        assertTrue(home.creations.isEmpty() && office.creations.isEmpty())
    }

    @Test fun anUnavailableRecentPairFallsBackToTheProfileDefaultThenToUsableCatalogOptions() = runTest {
        val fixture = Fixture()
        val peer = fixture.homePeer
        peer.folders[PROJECTLESS_FILTER] = folder(Chat("latest", "Latest", 200, "idle", projectMembershipKnown = true))
        peer.lastSettings["latest"] = NewChatModelChoice("model-b", "no-longer-available")
        peer.newComposerSettings = NewChatModelChoice("model-a", "high")
        fixture.setDefault(fixture.home, NewChatModelChoice("model-b", "medium"))
        val drafts = fixture.start(backgroundScope)
        drafts.start(fixture.destination(fixture.home)); runCurrent()
        assertEquals(NewChatModelChoice("model-b", "medium"), drafts.state.value.active?.modelChoice)

        fixture.setDefault(fixture.home, NewChatModelChoice("retired-model", "high"))
        val restored = fixture.start(backgroundScope)
        restored.start(fixture.destination(fixture.home)); runCurrent()
        assertEquals(NewChatModelChoice("model-a", "high"), restored.state.value.active?.modelChoice)

        peer.newComposerSettings = null
        peer.models = listOf(ComposerModel("no-effort", "No effort"),
            ComposerModel("model-a", "Model A", efforts = listOf("high", "low"), defaultEffort = "invalid"))
        val fresh = fixture.start(backgroundScope)
        fresh.start(fixture.destination(fixture.home)); runCurrent()
        assertEquals(NewChatModelChoice("model-a", "high"), fresh.state.value.active?.modelChoice)
        assertTrue(peer.creations.isEmpty())
    }

    @Test fun lateProjectComposerReadCannotReplaceAnotherScopesOptionsOrManualChoice() = runTest {
        val fixture = Fixture()
        val peer = fixture.homePeer
        peer.folders["alpha"] = folder(Chat("earlier", "Alpha thread", 100, "idle", projectId = "alpha"))
        peer.lastSettings["earlier"] = NewChatModelChoice("model-b", "xhigh")
        val reading = CompletableDeferred<Unit>()
        val release = CompletableDeferred<Unit>()
        peer.beforeComposer = { id ->
            if (id == "earlier") {
                reading.complete(Unit)
                withContext(NonCancellable) { release.await() }
            }
        }
        val drafts = fixture.start(backgroundScope)
        drafts.start(fixture.destination(fixture.home).withProject("alpha", null)); runCurrent()
        assertTrue(reading.isCompleted)
        try {
            drafts.selectProject(Project("beta", "Beta")); runCurrent()
            drafts.selectModelAndEffort()
        } finally {
            release.complete(Unit)
        }
        runCurrent()
        assertEquals("beta", drafts.state.value.active?.destination?.projectFilter)
        assertEquals(NewChatModelChoice("model-a", "high"), drafts.state.value.active?.modelChoice)
        assertTrue(peer.creations.isEmpty())
    }

    @Test fun changedCatalogBlocksTheStalePairBeforeCreation() = runTest {
        val fixture = Fixture()
        val peer = fixture.homePeer
        val drafts = fixture.start(backgroundScope)
        drafts.start(fixture.destination(fixture.home)); runCurrent()
        drafts.selectModelAndEffort("model-b", "xhigh")
        drafts.updateText("Keep this request")
        peer.models = peer.models.map { model -> if (model.id == "model-b") model.copy(efforts = listOf("medium")) else model }
        drafts.submit(); runCurrent()

        assertTrue(peer.creations.isEmpty())
        assertTrue(peer.messages.isEmpty())
        assertEquals("Keep this request", drafts.state.value.active?.text)
        assertNull(drafts.state.value.active?.creation)
        val shown = requireNotNull(drafts.state.value.active?.modelChoice)
        assertNotEquals(NewChatModelChoice("model-b", "xhigh"), shown)
        assertTrue(drafts.state.value.options?.supportsDraftChoice(shown) == true)
        drafts.submit(); runCurrent()
        assertEquals(1, peer.creations.size)
        assertEquals(shown.model, peer.messages.single().model)
        assertEquals(shown.effort, peer.messages.single().effort)
    }

    @Test fun legacyPendingMessageWithNullModelAndEffortStillUsesItsExactReceipt() = runTest {
        val olderSelections = listOf(ComposerSelection(), ComposerSelection(model = "model-a", effort = "low"))
        for (selection in olderSelections) {
            val fixture = Fixture()
            val peer = fixture.homePeer
            val destination = fixture.destination(fixture.home)
            val message = MessageRequest("113f6091-0e3b-466e-b3cc-16839aab701a", "Previously submitted",
                model = selection.model, effort = selection.effort, delivery = "now")
            val draft = NewChatDraft("legacy-draft", destination, 1000, text = message.text, selection = selection,
                thread = Chat("created", "New chat", 1000, "idle"), message = message)
            fixture.disk.save(fixture.disk.saved.copy(newChatDrafts = mapOf(draft.id to draft)))
            peer.receiptVisible = true
            val drafts = fixture.start(backgroundScope)
            drafts.resume(draft.id); runCurrent()
            drafts.submit(); runCurrent()

            assertEquals(listOf(message), peer.receiptQueries)
            assertTrue(peer.messages.isEmpty())
            assertTrue(peer.creations.isEmpty())
            assertTrue(fixture.disk.saved.newChatDrafts.isEmpty())
            assertNull(fixture.disk.saved.lastMobileDestinations[fixture.home]?.modelChoice)
            assertEquals(selection.takeIf { it.model != null && it.effort != null }?.copy(pendingModelChoice = false),
                fixture.disk.saved.composerSelections["created"])
            assertEquals(listOf(fixture.home to "created"), fixture.opened)
        }
    }

    @Test fun legacyCreationRecoversItsThreadBeforeRequiringAnExplicitEffortForTheMessage() = runTest {
        val fixture = Fixture()
        val peer = fixture.homePeer
        val destination = fixture.destination(fixture.home)
        val request = destination.request("113f6091-0e3b-466e-b3cc-16839aab701a")
        val draft = NewChatDraft("legacy-draft", destination, 1000, text = "Keep this request",
            selection = ComposerSelection(model = "model-a", effort = "low"), creation = request)
        fixture.disk.save(fixture.disk.saved.copy(newChatDrafts = mapOf(draft.id to draft)))
        val drafts = fixture.start(backgroundScope)
        drafts.resume(draft.id); runCurrent()
        drafts.submit(); runCurrent()

        assertEquals(listOf(request), peer.creations)
        assertTrue(peer.messages.isEmpty())
        val recovered = fixture.disk.saved.newChatDrafts.getValue(draft.id)
        assertNull(recovered.creation)
        assertEquals("created", recovered.thread?.id)
        assertEquals("Keep this request", recovered.text)

        val shown = requireNotNull(drafts.state.value.active?.modelChoice)
        assertTrue(drafts.state.value.options?.supportsDraftChoice(shown) == true)
        drafts.submit(); runCurrent()
        assertEquals(listOf(request), peer.creations)
        assertEquals(shown.effort, peer.messages.single().effort)
        assertEquals(listOf(fixture.home to "created"), fixture.opened)
    }

    private fun folder(vararg chats: Chat) = ChatPage(1, priority = emptyList(), recent = chats.toList(),
        revision = "folder", observedAt = 1000, activityCoverage = "observed")

    private class Fixture {
        val home = "https://home.example.invalid"
        val office = "https://office.example.invalid"
        val homePeer = Peer("home")
        val officePeer = Peer("office")
        val disk = Disk(SavedState(serverUrl = home, session = homePeer.session, drafts = mapOf("existing" to "Existing draft"),
            inactiveServers = listOf(SavedState(serverUrl = office, session = officePeer.session))))
        val opened = mutableListOf<Pair<String, String>>()

        fun destination(origin: String) = requireNotNull(disk.saved.newChatDestination(origin))
            .withProject(PROJECTLESS_FILTER, null)

        fun setDefault(origin: String, choice: NewChatModelChoice) {
            val preference = NewChatDefault(destination(origin), choice)
            val saved = disk.saved
            disk.saved = if (saved.serverUrl == origin) saved.copy(newChatDefault = preference)
            else saved.copy(inactiveServers = saved.inactiveServers.map {
                if (it.serverUrl == origin) it.copy(newChatDefault = preference) else it
            })
        }

        fun start(scope: CoroutineScope, files: NewChatFiles? = null): NewChatDraftCoordinator {
            val local = PrivateStateRepository(disk, { 1000 }).also { it.value = disk.saved }
            val sessions = SessionRepository(mapOf(home to homePeer, office to officePeer)::getValue, local, { 1000 }).also { it.restore() }
            return NewChatDraftCoordinator(sessions, local, scope, { 1000 }, files, {},
                { origin, chat -> opened.add(origin to chat.id) }).also { it.restore() }
        }
    }

    private class Disk(var saved: SavedState) : PrivateStore {
        override suspend fun load() = saved
        override suspend fun save(value: SavedState) { saved = decodePrivateState(encodePrivateState(value)) }
    }

    private class Peer(private val name: String) : MobileApi {
        val session = Session(1, "$name-server", "$name-account", Capabilities(projects = true, createThreads = true),
            "$name-device", "$name-access", "$name-refresh", Long.MAX_VALUE, Long.MAX_VALUE)
        val creations = mutableListOf<CreateThreadRequest>()
        val messages = mutableListOf<MessageRequest>()
        val receiptQueries = mutableListOf<MessageRequest>()
        val uploads = mutableListOf<String>()
        val projectReads = mutableListOf<Pair<String?, Boolean>>()
        val composerReads = mutableListOf<String>()
        val folders = mutableMapOf<String, ChatPage>()
        val lastSettings = mutableMapOf<String, NewChatModelChoice>()
        val desktopSettings = mutableMapOf<String, SavedDesktopComposerSettings>()
        var newComposerSettings: NewChatModelChoice? = null
        var beforeComposer: suspend (String) -> Unit = {}
        var beforeCreation: suspend () -> Unit = {}
        var beforeMessage: suspend () -> Unit = {}
        var queueOnly = false
        var loseCreation = false
        var loseMessage = false
        var receiptVisible = false
        var refuseMessage = false
        var models = listOf(
            ComposerModel("model-a", "Model A", efforts = listOf("low", "high"), defaultEffort = "low"),
            ComposerModel("model-b", "Model B", efforts = listOf("medium", "xhigh"), defaultEffort = "medium"),
        )
        var inspectCreation: (CreateThreadRequest) -> Unit = {}
        var inspectMessage: (MessageRequest) -> Unit = {}

        override suspend fun pair(secret: String, operationId: String): Session = error("Unexpected pairing.")
        override suspend fun refresh(token: String, operationId: String): Session = error("Unexpected refresh.")
        override suspend fun logout(token: String): Unit = error("Unexpected logout.")
        override suspend fun identity(token: String) = Identity(1, session.serverId, session.accountEpoch, session.capabilities)
        override suspend fun chats(token: String, cursor: String?, revision: String?) = Reply<ChatPage>()
        override suspend fun history(token: String, id: String, cursor: String?, revision: String?) = Reply<HistoryPage>()
        override suspend fun projectChats(token: String, projectId: String?, projectless: Boolean, cursor: String?, revision: String?): Reply<ChatPage> {
            projectReads += projectId to projectless
            val filter = if (projectless) PROJECTLESS_FILTER else requireNotNull(projectId)
            return Reply(folders[filter] ?: ChatPage(1, emptyList(), emptyList(), revision = "empty",
                observedAt = 1000, activityCoverage = "observed"))
        }
        override suspend fun newComposer(token: String) = ComposerOptions(models = models,
            selectedModel = newComposerSettings?.model, selectedEffort = newComposerSettings?.effort,
            fileUpload = FileUploadPolicy("chunks-v1", 1024))
        override suspend fun composer(token: String, id: String): ComposerOptions {
            composerReads += id
            beforeComposer(id)
            val observed = lastSettings[id]
            return newComposer(token).copy(selectedModel = observed?.model, selectedEffort = observed?.effort,
                lastSavedDesktopSettings = desktopSettings[id], queueOnly = queueOnly || id in desktopSettings, canSend = true)
        }

        override suspend fun createThread(token: String, request: CreateThreadRequest): CreateThreadResult {
            assertEquals(session.accessToken, token)
            inspectCreation(request)
            creations += request
            beforeCreation()
            if (loseCreation && creations.size == 1) throw ApiFailure(0, "Creation acknowledgement lost.")
            return CreateThreadResult(request.operationId, "accepted", "create",
                Chat("created", "New chat", 1000, "idle", projectId = request.projectId))
        }

        override suspend fun send(token: String, id: String, body: MessageRequest): CommandResult {
            assertEquals(session.accessToken, token)
            assertEquals("created", id)
            inspectMessage(body)
            messages += body
            beforeMessage()
            if (refuseMessage) throw ApiFailure(409, "Settings changed.", code = "composer_settings_conflict")
            if (loseMessage) throw ApiFailure(0, "Message acknowledgement lost.")
            return CommandResult(body.operationId, "accepted", "send")
        }

        override suspend fun messageReceipt(token: String, id: String, body: MessageRequest): CommandResult? {
            assertEquals("created", id)
            receiptQueries += body
            return if (receiptVisible) CommandResult(body.operationId, "accepted", "send") else null
        }

        override suspend fun uploadSource(token: String, source: AttachmentSource, operationId: String, progress: (Long) -> Unit): Attachment {
            assertEquals(session.accessToken, token)
            uploads += source.open().bufferedReader().use { it.readText() }
            return Attachment("$name-upload", source.name, source.mimeType, requireNotNull(source.size), Long.MAX_VALUE)
        }
    }
}
