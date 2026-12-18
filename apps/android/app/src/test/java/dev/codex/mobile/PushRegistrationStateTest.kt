package dev.codex.mobile

import org.junit.Assert.*
import org.junit.Test

class PushRegistrationStateTest {
    private val now = 1_800_000_000_000L
    private val binding = PushUiBinding("https://synthetic.invalid", "server", "device", true)
    private fun pending() = PushRecord().enableFor(binding, "enable", now) { "original-key" }
        .checkedStatus(remote(false), registering = true)
    private fun remote(active: Boolean, at: Long? = now) = PushStatus(true, "host", "binding", active, at)
    private fun ui(record: PushRecord, at: Long = now, permitted: Boolean = true) =
        PushSettingsUiState(true, record.enabled, permitted, record.error, record.active,
            record.needsRegistration(at), record.statusUnavailable, record.testError, deliveryProblem = record.deliveryProblem)

    private val firebase = PushFirebaseConfig("1:123:android:c0de", "synthetic-client-api-key", "synthetic-project", "123")
    private val otherFirebase = firebase.copy(applicationId = "1:456:android:c0de", projectId = "other-project", senderId = "456")

    @Test fun configuringAnExistingEnrollmentPreservesPreferenceKeyAndSeenEvents() {
        val existing = pending().checkedStatus(remote(true)).copy(seen = listOf("seen-event"))
        val configured = existing.withFirebase(binding, firebase, "configuration", now)

        assertEquals(firebase, configured.firebase)
        assertTrue(configured.firebaseConfigurationChecked)
        assertTrue(configured.readyForTest())
        assertTrue(configured.matchesIntent(existing))
        assertEquals(existing.seen, configured.seen)
        val restored = decodePushRecords(WireJson.encodeToString(PushRecords().withRecord(binding.profileId, configured)))
        assertEquals(configured, restored.record(binding.profileId))

        // The saved session may predate Push configuration on this inactive PC.
        val inactive = binding.copy(available = false)
        val current = pushSettingsUiState(inactive, configured, PushProfileReadState.Readable,
            permitted = true, channels = PushChannelState(), now = now)
        assertTrue(current.available)
        assertTrue(current.canSendTest)
        val missing = pushSettingsUiState(inactive, existing, PushProfileReadState.Readable,
            permitted = true, channels = PushChannelState(), now = now)
        assertFalse(missing.available)
        assertFalse(missing.canSendTest)
        val foreign = pushSettingsUiState(inactive.copy(deviceId = "replaced"), configured, PushProfileReadState.Readable,
            permitted = true, channels = PushChannelState(), now = now)
        assertFalse(foreign.available)
    }

    @Test fun retiredFirebaseConfigurationFencesOldDeliveryButKeepsTheUsersPreference() {
        val configured = pending().checkedStatus(remote(true)).withFirebase(binding, firebase, "configured", now)
        val unconfigured = configured.withFirebase(binding, null, "removed", now)
        assertNull(unconfigured.firebase)
        assertTrue(unconfigured.enabled)
        assertFalse(unconfigured.readyForTest())
        assertFalse(unconfigured.matchesIntent(configured))
        assertEquals(configured.key, unconfigured.key)

        val restored = unconfigured.withFirebase(binding, firebase, "restored", now + 5)
        assertEquals(firebase, restored.firebase)
        assertTrue(restored.registrationPending)
        assertEquals(now + 5 + PUSH_VERIFICATION_WINDOW_MS, restored.verificationExpiresAt)
    }

    @Test fun sharedFirebaseSettingsAllowSeveralPcsAndDifferentProjectsKeepTheActiveRegistration() {
        val first = pending().checkedStatus(remote(true)).withFirebase(binding, firebase, "first", now)
        val secondBinding = binding.copy(serverUrl = "https://second.invalid", deviceId = "second")
        val second = first.withFirebase(secondBinding, firebase, "second", now)
        assertFalse(second.enabled)
        assertEquals(firebase, selectedPushFirebase(listOf(first, second.copy(enabled = true))))
        val different = second.copy(enabled = true, firebase = otherFirebase)
        assertEquals(firebase, selectedPushFirebase(listOf(first, different), running = firebase))
        assertEquals(otherFirebase, selectedPushFirebase(listOf(first.copy(enabled = false), different), running = firebase))
        val blocked = pushSettingsUiState(secondBinding, different, PushProfileReadState.Readable,
            permitted = true, channels = PushChannelState(), now = now, firebaseConflict = true)
        assertEquals(PushDeliveryStatus.FirebaseConflict, blocked.deliveryStatus)
        assertFalse(blocked.canSendTest)
        assertTrue(blocked.canToggle)
    }

    @Test fun confirmedRegistrationHidesRecoveryAndKeepsItsPermanentBinding() {
        val ready = pending().copy(error = true, registrationRequired = true, statusUnavailable = true).checkedStatus(remote(true))
        assertTrue(ready.active)
        assertFalse(ready.error)
        assertFalse(ready.statusUnavailable)
        assertFalse(ui(ready).canRetryRegistration)
        assertEquals(binding.deviceId, ready.deviceId)
        assertEquals("original-key", ready.key)
    }

    @Test fun serverLossOfAPreviouslyConfirmedRegistrationRequiresRecovery() {
        val lost = pending().checkedStatus(remote(true)).checkedStatus(remote(false, null))
        assertFalse(lost.active)
        assertTrue(ui(lost).canRetryRegistration)
        assertEquals("original-key", lost.key)
    }

    @Test fun pendingVerificationIsAllowedItsEntireChallengeWindow() {
        val pending = pending().checkedStatus(remote(false))
        assertFalse(ui(pending, now + 199_000).canRetryRegistration)
        assertFalse(ui(pending, now + PUSH_VERIFICATION_WINDOW_MS - 1).canRetryRegistration)
        assertTrue(ui(pending, now + PUSH_VERIFICATION_WINDOW_MS).canRetryRegistration)
    }

    @Test fun aSuccessfulTokenRenewalWaitsForProofRatherThanReportingLostRegistration() {
        val renewal = pending().checkedStatus(remote(true)).checkedStatus(remote(false), registering = true)
        assertFalse(renewal.active)
        assertFalse(renewal.registrationRequired)
        assertFalse(ui(renewal).canRetryRegistration)
    }

    @Test fun explicitRecoveryRequestsFreshProofAndFencesThePreviousAttempt() {
        val old = pending().copy(error = true, hostId = "host", bindingId = "binding", seen = listOf("seen-event"))
        val retry = old.retryFor(binding, "retry", now + 10) { "fresh-key" }
        assertEquals("fresh-key", retry.key)
        assertEquals("", retry.bindingId)
        assertFalse(retry.error)
        assertFalse(retry.matchesIntent(old))
        assertEquals(old.seen, retry.seen)
        assertEquals(now + 10 + PUSH_VERIFICATION_WINDOW_MS, retry.verificationExpiresAt)
        assertFalse(ui(retry, now + 10).canRetryRegistration)
    }

    @Test fun healthyPendingDisabledAndForeignBindingsCannotBeReregisteredByAStaleTap() {
        val pending = pending()
        val ready = pending.checkedStatus(remote(true))
        val disabled = pending.copy(enabled = false, error = true)
        assertSame(pending, pending.retryFor(binding, "retry", now) { error("Healthy pending proof was replaced") })
        assertSame(ready, ready.retryFor(binding, "retry", now) { error("Healthy key was replaced") })
        assertSame(disabled, disabled.retryFor(binding, "retry", now) { error("Disabled push was enabled") })
        val failed = pending.copy(error = true)
        assertSame(failed, failed.retryFor(binding.copy(deviceId = "another"), "retry", now) { error("Foreign pairing changed") })
    }

    @Test fun unavailableStatusOrFailedTestDoesNotRequireReregisteringAConfirmedDevice() {
        val ready = pending().checkedStatus(remote(true))
        assertFalse(ui(ready.copy(statusUnavailable = true)).canRetryRegistration)
        assertFalse(ui(ready.copy(testError = true)).canRetryRegistration)
        assertFalse(ui(pending().copy(error = true), permitted = false).canRetryRegistration)
    }

    @Test fun aServerGetCannotConfirmAnUnacknowledgedNewLocalKey() {
        val fresh = PushRecord().enableFor(binding, "enable", now) { "new-key" }
        val oldServerRegistration = fresh.checkedStatus(remote(true))
        assertFalse(oldServerRegistration.active)
        assertTrue(oldServerRegistration.registrationPending)
        assertTrue(fresh.checkedStatus(remote(true), registering = true).active)
        assertTrue(fresh.checkedStatus(remote(true), confirming = true).active)
    }

    @Test fun changedHostIdentityRequiresProofEvenIfTheServerReportsAnActiveBinding() {
        val ready = pending().checkedStatus(remote(true))
        val changed = ready.checkedStatus(remote(true).copy(hostId = "replacement-host"))
        assertFalse(changed.active)
        assertTrue(ui(changed).canRetryRegistration)
    }

    @Test fun legacyWaitingRecordsUseTheServerTimestampAndMissingRegistrationIsExplicit() {
        val legacy = WireJson.decodeFromString<PushRecord>("""{"enabled":true,"active":false,"key":"original-key"}""")
        assertTrue(ui(legacy.checkedStatus(remote(false, now - PUSH_VERIFICATION_WINDOW_MS))).canRetryRegistration)
        assertTrue(ui(legacy.checkedStatus(remote(false, null))).canRetryRegistration)
        assertEquals("status", pending().resolveAction("status"))
        assertNull(pending().copy(enabled = false).resolveAction("status"))
    }

    @Test fun blockedCompletionChannelKeepsRegistrationAndInputIndependent() {
        val ready = pending().checkedStatus(remote(true))
        val blocked = ui(ready).copy(channels = PushChannelState(completed = false))
        assertTrue(blocked.active)
        assertFalse(blocked.canRetryRegistration)
        assertFalse(blocked.canSendTest)
        assertEquals(listOf(PushChannel.Completed), blocked.channels.blocked)
        assertTrue(blocked.channels.input)
        assertEquals("original-key", ready.key)
    }

    @Test fun blockedInputChannelDoesNotDisableCompletionTestOrDemandNewProof() {
        val ready = ui(pending().checkedStatus(remote(true))).copy(channels = PushChannelState(input = false))
        assertTrue(ready.canSendTest)
        assertFalse(ready.canRetryRegistration)
        assertEquals(listOf(PushChannel.Input), ready.channels.blocked)
        assertEquals(listOf(PushChannel.Completed, PushChannel.Input), PushChannelState(false, false).blocked)
    }

    @Test fun testDeliveryRequiresTheCurrentConfirmedRemoteRegistration() {
        val waiting = pending()
        val confirmed = waiting.checkedStatus(remote(true))

        assertFalse(waiting.readyForTest())
        assertTrue(confirmed.matchesConfirmedRegistration(remote(true)))
        assertFalse(confirmed.matchesConfirmedRegistration(remote(false)))
        assertFalse(confirmed.matchesConfirmedRegistration(remote(true).copy(hostId = "new-host")))
        assertFalse(confirmed.matchesConfirmedRegistration(remote(true).copy(bindingId = "new-binding")))
        assertFalse(confirmed.copy(enabled = false).readyForTest())
        assertFalse(confirmed.copy(registrationPending = true).readyForTest())
        assertFalse(confirmed.copy(bindingId = "").readyForTest())
    }

    @Test fun localPostRetryIsBoundedAndCarriesOnlyRoutingAndCiphertext() {
        assertTrue((0..4).all(::retryLocalPushPost))
        assertFalse(retryLocalPushPost(-1))
        assertFalse(retryLocalPushPost(5))
        assertFalse(retryLocalPushPost(100))
        val retry = PushPostRetry("intent", "binding", "event", "opaque-ciphertext")
        assertEquals(mapOf("kind" to "event", "bindingId" to "binding", "eventId" to "event", "sealed" to "opaque-ciphertext"), retry.deliveryData())
        assertFalse(retry.deliveryData().keys.any { it in setOf("key", "threadId", "threadTitle", "refreshToken", "accessToken") })
        assertNotEquals(retry.workName(), retry.copy(intentId = "another-intent").workName())
        assertNotEquals(retry.workName(), retry.copy(bindingId = "another-binding").workName())
        assertNotEquals(retry.workName(), retry.copy(eventId = "another-event").workName())
        assertNotEquals(retry.workName(), retry.copy(sealed = "replacement-ciphertext").workName())
        assertNotEquals(retry.copy(intentId = null).workName(), retry.copy(intentId = "").workName())
    }

    @Test fun reportedDeliveryProblemsRemainSeparateFromRegistrationAndPrivateServerErrors() {
        val ready = pending().checkedStatus(remote(true))
        for (code in listOf("push_relay_unavailable", "push_outbox_full", "delivery_uncertain")) {
            val failed = ready.checkedStatus(remote(true).copy(lastError = code))
            assertTrue(failed.deliveryProblem)
            assertTrue(failed.active)
            assertTrue(ui(failed).deliveryProblem)
            assertFalse(ui(failed).canRetryRegistration)
            assertTrue(ui(failed).canSendTest)
            assertTrue(failed.copy(statusUnavailable = true).deliveryProblem)
            assertFalse(failed.checkedStatus(remote(true)).deliveryProblem)
        }
        assertFalse(ready.checkedStatus(remote(true).copy(lastError = "SYNTHETIC_PRIVATE_SERVER_MESSAGE")).deliveryProblem)
        assertEquals("original-key", ready.key)
    }

    @Test fun localRetryDiscardsInvalidEventsButRetriesTemporaryPrivateStateAccess() {
        val invalid = InvalidPushEvent(IllegalArgumentException("Synthetic invalid ciphertext"))
        assertEquals(LocalPushFailure.Ignore, localPushFailure(invalid, 0))
        assertEquals(LocalPushFailure.Ignore, localPushFailure(invalid, 5))
        assertEquals(LocalPushFailure.Retry, localPushFailure(java.io.IOException("Synthetic temporary private-state read failure"), 0))
        assertEquals(LocalPushFailure.Retry, localPushFailure(PushStateReadFailure(null, java.io.IOException("Synthetic initial read failure")), 0))
        assertEquals(LocalPushFailure.Exhausted, localPushFailure(java.io.IOException("Synthetic temporary private-state read failure"), 5))
        assertEquals(LocalPushFailure.Retry, localPushFailure(null, 0))
        assertEquals(LocalPushFailure.Exhausted, localPushFailure(null, 5))
    }

    @Test fun opaqueInitialReadRecoveryAcceptsOnlyBoundedEventEnvelopes() {
        val data = mapOf("kind" to "event", "bindingId" to "a".repeat(64), "eventId" to "event", "sealed" to "a".repeat(40))
        val retry = requireNotNull(boundedPushRetry(data, null))
        assertNull(retry.intentId)
        assertEquals(data, retry.deliveryData())
        assertNull(boundedPushRetry(data + ("kind" to "enrollment"), null))
        assertNull(boundedPushRetry(data + ("bindingId" to "foreign"), null))
        assertNull(boundedPushRetry(data + ("eventId" to "e".repeat(129)), null))
        assertNull(boundedPushRetry(data + ("sealed" to "a".repeat(3001)), null))
        assertNull(boundedPushRetry(data + ("sealed" to "private plaintext is not an encrypted envelope"), null))
    }
}
