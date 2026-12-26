package dev.codex.mobile

import java.net.SocketTimeoutException
import java.net.UnknownHostException
import javax.net.ssl.SSLHandshakeException
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Test

class UserErrorTextTest {
    @Test fun pairingUsesActionableMessagesWithoutLeakingErrorsOrMentioningDrafts() {
        for ((failure, text) in listOf(
            transportFailure(SocketTimeoutException("private")) to R.string.failure_timeout,
            transportFailure(UnknownHostException("private")) to R.string.failure_dns,
            transportFailure(SSLHandshakeException("private")) to R.string.failure_tls,
            ApiFailure(401, "private", code = "enrollment_invalid") to R.string.failure_invitation,
            ApiFailure(429, "private") to R.string.failure_limited,
            ApiFailure(503, "private", code = "source_busy") to R.string.failure_busy,
            IllegalStateException("private") to R.string.failure_pair
        )) {
            val result = pairingFailureMessage(failure)
            assertFalse(result.contains("private") || result.contains("draft"))
            assertEquals(text, failureResource(result))
        }
    }

    @Test fun uncertainResultsKeepDifferentRecoveryInstructions() {
        assertEquals(R.string.failure_uncertain, failureResource(
            "Delivery is uncertain. Check this conversation on the PC before sending again."))
        assertEquals(R.string.failure_uncertain_queue, failureResource(
            "Queue submission is uncertain. Check the Mobile queue and the conversation on your PC before adding it again."))
    }
}
