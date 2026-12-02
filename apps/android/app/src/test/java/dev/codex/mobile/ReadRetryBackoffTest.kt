package dev.codex.mobile

import org.junit.Assert.*
import org.junit.Test

class ReadRetryBackoffTest {
    @Test fun tlsPeerDisconnectsRecoverWhileCertificateAndHostnameFailuresStayExplicit() {
        for (error in listOf(javax.net.ssl.SSLException("Synthetic TLS peer disconnected"),
            javax.net.ssl.SSLHandshakeException("Synthetic handshake EOF"))) {
            val failure = transportFailure(error)
            assertTrue("A TLS transport disconnect must remain retryable", failure.retryable)
            assertNotNull(ReadRetryBackoff().failed(failure))
        }
        for (error in listOf(javax.net.ssl.SSLPeerUnverifiedException("Synthetic hostname mismatch"),
            javax.net.ssl.SSLHandshakeException("Synthetic invalid certificate").apply { initCause(java.security.cert.CertificateException()) },
            javax.net.ssl.SSLHandshakeException("Synthetic invalid trust path").apply { initCause(java.security.cert.CertPathValidatorException()) })) {
            assertFalse(transportFailure(error).retryable)
            assertNull(ReadRetryBackoff().failed(transportFailure(error)))
        }
    }
    @Test fun transientFailuresRemainCappedAndSuccessResetsTheDeadline() {
        for (error in listOf(transportFailure(java.net.UnknownHostException()), ApiFailure(503, "Source reconnecting", true))) {
            val retry = ReadRetryBackoff()
            var now = 1000L
            repeat(100) { index ->
                val wait = requireNotNull(retry.failed(error, now))
                assertEquals(listOf(1000L, 2000L, 4000L, 8000L, 16000L).getOrNull(index) ?: 30000L, wait)
                assertFalse(retry.canRead(now + wait - 1)); now += wait; assertTrue(retry.canRead(now))
            }
            retry.reset(); assertTrue(retry.canRead(0)); assertEquals(1000L, retry.failed(error))
        }
    }
    @Test fun permanentTlsProtocolAndAuthorizationFailuresRequireExplicitRecovery() {
        for (error in listOf(transportFailure(javax.net.ssl.SSLHandshakeException("Synthetic certificate").apply { initCause(java.security.cert.CertificateException()) }),
            transportFailure(java.net.ProtocolException("Synthetic invalid HTTP")), ApiFailure(403, "Denied"), ApiFailure(502, "Invalid bounded response"))) {
            val retry = ReadRetryBackoff()
            assertNull(retry.failed(error)); assertFalse(retry.canRead(Long.MAX_VALUE))
            retry.reset(); assertTrue(retry.canRead(0))
        }
        val malformed = ReadRetryBackoff()
        assertEquals(1000L, malformed.failed(IllegalArgumentException("Schema")))
        assertEquals(2000L, malformed.failed(IllegalArgumentException("Schema")))
        assertNull(malformed.failed(IllegalArgumentException("Schema")))
    }
    @Test fun rateLimitingNeverBecomesAFastRetryAfterTheThirdFailure() {
        val retry = ReadRetryBackoff()
        repeat(10) { assertEquals(60000L, retry.failed(ApiFailure(429, "Wait", true), it * 60000L)) }
    }
}
