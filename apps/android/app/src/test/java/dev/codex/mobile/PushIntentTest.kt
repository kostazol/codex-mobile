package dev.codex.mobile

import org.junit.Assert.*
import org.junit.Test

class PushIntentTest {
    @Test fun reenableRequestsAFreshProofEvenIfRevocationWasCoalesced() {
        val binding = PushUiBinding("https://synthetic.invalid", "server", "device", true)
        val first = PushRecord().enableFor(binding, "first") { "original-key" }
            .copy(hostId = "host", bindingId = "binding", seen = listOf("seen-event"))
        val disabled = first.copy(enabled = false, intentId = "disable", disablePending = true)
        val enabledAgain = disabled.enableFor(binding, "second") { "new-key" }
        assertEquals("register", enabledAgain.resolveAction("disable"))
        assertEquals("new-key", enabledAgain.key)
        assertEquals("", enabledAgain.bindingId)
        assertFalse(enabledAgain.matchesIntent(first))
        assertEquals(first.seen, enabledAgain.seen)
        assertSame(enabledAgain, enabledAgain.enableFor(binding, "duplicate") { error("Duplicate enable rotated the key") })
    }

    @Test fun queuedRegistrationAndRevocationFollowTheLatestIntent() {
        val enabled = PushRecord(enabled = true, key = "key", intentId = "enable")
        val disabled = enabled.copy(enabled = false, intentId = "disable", disablePending = true)
        val enabledAgain = enabled.copy(intentId = "enable-again")

        assertEquals("disable", disabled.resolveAction("register"))
        assertEquals("register", enabledAgain.resolveAction("disable"))
        assertNull(disabled.copy(disablePending = false).resolveAction("register"))
        assertNull(disabled.resolveAction("confirm"))
        assertFalse(enabledAgain.matchesIntent(enabled))
        assertFalse(enabledAgain.matchesIntent(disabled))
        assertTrue(enabledAgain.matchesIntent(enabledAgain.copy(active = true)))
    }

    @Test fun legacyRecordStillAllowsItsQueuedRevocation() {
        val legacy = WireJson.decodeFromString<PushRecord>("""{"enabled":false,"key":"existing"}""")
        assertEquals("disable", legacy.resolveAction("disable"))
        assertNull(legacy.resolveAction("register"))
    }

    @Test fun legacyEnrollmentAndDifferentServerProfilesKeepIndependentPushState() {
        val first = PushUiBinding("https://first.invalid", "server", "device", true)
        val second = first.copy(serverUrl = "https://second.invalid")
        val third = first.copy(serverUrl = "https://third.invalid")
        val legacy = PushRecord().enableFor(first, "legacy") { "legacy-key" }
            .copy(active = true, hostId = "host", bindingId = "binding", seen = listOf("legacy-event"))
        val migrated = decodePushRecords(WireJson.encodeToString(legacy))
        assertEquals(legacy, migrated.record(first.profileId))
        assertEquals(PushRecord(), migrated.record(second.profileId))

        val enabled = migrated.record(second.profileId).enableFor(second, "enable") { "second-key" }
        val disabled = enabled.copy(enabled = false, intentId = "disable", disablePending = true)
        val thirdRecord = PushRecord().enableFor(third, "third") { "third-key" }
        val stored = migrated.withRecord(second.profileId, disabled).withRecord(third.profileId, thirdRecord)
        val restored = decodePushRecords(WireJson.encodeToString(stored))
        assertEquals(legacy, restored.record(first.profileId))
        assertEquals(disabled, restored.record(second.profileId))
        assertEquals(thirdRecord, restored.record(third.profileId))
        assertFalse(restored.record(first.profileId).matchesIntent(enabled))
        assertEquals(stored, restored)

        val removed = restored.withRecord(first.profileId, PushRecord())
        assertEquals(PushRecord(), removed.record(first.profileId))
        assertEquals(disabled, removed.record(second.profileId))
        assertEquals(thirdRecord, removed.record(third.profileId))
    }

    @Test fun settingsActionsResolveAnExactSavedPairingRegardlessOfTheActiveChatServer() {
        val session = Session(1, "server", "epoch", Capabilities(push = true), "device", "access", "refresh", 1, 1)
        val first = SavedState(serverUrl = "https://first.invalid", session = session)
        val second = SavedState(serverUrl = "https://second.invalid", session = session)
        val saved = first.copy(inactiveServers = listOf(second))
        val target = requireNotNull(second.pushUiBinding())

        assertEquals(target, saved.savedPushActionBinding(target))
        assertEquals(target, saved.activateServer(second).savedPushActionBinding(target))
        assertNull(first.savedPushActionBinding(target))
        assertNull(saved.savedPushActionBinding(target.copy(deviceId = "replaced")))
        assertNull(saved.savedPushActionBinding(target.copy(serverId = "different")))
        assertNull(saved.copy(inactiveServers = listOf(second, second)).savedPushActionBinding(target))

        val unsupported = second.copy(session = session.copy(capabilities = Capabilities(push = false)))
        assertEquals(target.copy(available = false), saved.copy(inactiveServers = listOf(unsupported)).savedPushActionBinding(target))
    }

    @Test fun settingsActionsRejectAnotherProfileAndAnOutdatedNotificationIntent() {
        val binding = PushUiBinding("https://synthetic.invalid", "server", "device", true)
        val original = PushRecord().enableFor(binding, "original-intent") { "original-key" }
        val replacement = original.copy(intentId = "replacement-intent")

        assertTrue(PushRecord().matchesActionTarget(binding, ""))
        assertFalse(PushRecord().matchesActionTarget(binding, original.intentId))
        assertTrue(original.matchesActionTarget(binding, original.intentId))
        assertFalse(replacement.matchesActionTarget(binding, original.intentId))
        assertFalse(original.matchesActionTarget(binding.copy(serverUrl = "https://other.invalid"), original.intentId))
        assertFalse(original.matchesActionTarget(binding.copy(deviceId = "other"), original.intentId))
    }

    @Test fun completionEventRequiresAnExactPostedNotificationAndItsCurrentTurn() {
        val event = "45e5735e30e88a42704cb3aa0dda3bb9cf64361add2666f373764ec307c21b4a"
        val path = listOf("profile", event)
        assertEquals(event, completionPushEventForTap("profile", path, listOf(event)))
        assertNull(completionPushEventForTap("other-profile", path, listOf(event)))
        assertNull(completionPushEventForTap("profile", path, emptyList()))
        assertNull(completionPushEventForTap("profile", path + "extra", listOf(event)))
        assertNull(completionPushEventForTap("profile", listOf("profile", "input-event"), listOf("input-event")))
        assertTrue(isCompletionPushEvent(event, "parent", "turn-two"))
        assertFalse(isCompletionPushEvent(event, "parent", "turn-one"))
        assertFalse(isCompletionPushEvent(event, "other-thread", "turn-two"))
    }

    @Test fun aPushTapCannotOpenTheSameChatIdOnAnotherOrigin() {
        val capabilities = Capabilities(push = true)
        val session = Session(1, "server", "epoch", capabilities, "device", "access", "refresh", 1, 1)
        val first = ScreenState(ready = true, serverUrl = "https://first.invalid", session = session)
        val second = first.copy(serverUrl = "https://second.invalid")
        val profileId = requireNotNull(first.pushUiBinding()).profileId
        assertEquals(PushNavigation.Open("shared-chat"), first.pushNavigation("server", "device", "shared-chat", profileId))
        assertEquals(PushNavigation.Ignore, second.pushNavigation("server", "device", "shared-chat", profileId))
        assertEquals(PushNavigation.Ignore, first.pushNavigation("server", "foreign-device", "shared-chat", profileId))
    }

    @Test fun aPushTapSwitchesToItsExactSavedOriginBeforeOpeningTheChat() {
        val capabilities = Capabilities(push = true)
        val session = Session(1, "server", "epoch", capabilities, "device", "access", "refresh", 1, 1)
        val first = "https://first.invalid"
        val second = "https://second.invalid"
        val current = ScreenState(ready = true, serverUrl = first, session = session,
            savedServers = listOf(first, second), selectedId = "shared-chat")
        val bindings = listOf(first, second).map { PushUiBinding(it, session.serverId, session.deviceId, true) }
        val target = bindings.last()

        assertEquals(PushNavigation.Switch(second, "shared-chat"),
            current.pushNavigation("server", "device", "shared-chat", target.profileId, bindings))
        assertEquals(PushNavigation.Open("shared-chat"), current.copy(serverUrl = second)
            .pushNavigation("server", "device", "shared-chat", target.profileId, bindings))
        assertEquals(PushNavigation.Ignore,
            current.pushNavigation("server", "device", "shared-chat", target.profileId, listOf(bindings.first())))
        assertEquals(PushNavigation.Ignore,
            current.pushNavigation("server", "foreign-device", "shared-chat", target.profileId, bindings))
        assertEquals(PushNavigation.Ignore,
            current.pushNavigation("server", "device", "shared-chat", null, bindings))
    }
}
