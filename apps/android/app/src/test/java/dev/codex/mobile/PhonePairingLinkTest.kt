package dev.codex.mobile

import java.net.URLEncoder
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNotNull
import org.junit.Assert.assertNull
import org.junit.Test

class PhonePairingLinkTest {
    private val secret = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmn-_A"

    @Test fun decodesWindowsLinkAndNormalizesOnlyTheHttpsOrigin() {
        val link = parsePhonePairingLink("  ${linkFor("https://Tester.Example.org:17208/")}  ")
        assertNotNull(link)
        assertEquals("https://tester.example.org:17208", link?.origin)
        assertEquals(secret, link?.secret)
        assertEquals("https://[2001:db8::2]:17208",
            parsePhonePairingLink(linkFor("https://[2001:db8::2]:17208"))?.origin)
    }

    @Test fun rejectsUntrustedOrNonOriginAddresses() {
        listOf(
            "http://10.0.2.2:8787",
            "https://account@tester.example.org",
            "https://@tester.example.org",
            "https://tester.example.org/path",
            "https://tester.example.org/a/..",
            "https://tester.example.org?query",
            "https://tester.example.org/#fragment",
            "https://tester.example.org:0",
            "https://tester.example.org\\",
            "https://tester.example.org\n",
        ).forEach { origin -> assertNull(origin, parsePhonePairingLink(linkFor(origin))) }
    }

    @Test fun rejectsUnknownOrAmbiguousLinksAndUnexpectedSecrets() {
        val valid = linkFor("https://tester.example.org")
        listOf(
            valid.replace("v=1", "v=2"),
            valid.replace("://pair?", "://pair/?"),
            valid.replace("://pair?", "://other?"),
            valid.replace("://pair?", "://user@pair?"),
            valid.replace("://pair?", "://pair:1?"),
            valid.replace("v=1", "origin=https%3A%2F%2Fother.example.org"),
            "$valid&extra=1",
            "$valid#ignored",
            valid.replace("%3A", "%Z0"),
            valid.replace(secret, "short"),
            valid.replace(secret, "A".repeat(42) + "%2B"),
            " ".repeat(2049) + valid,
        ).forEach { candidate -> assertNull(parsePhonePairingLink(candidate)) }
    }

    private fun linkFor(origin: String): String =
        "codexmobile://pair?v=1&origin=${URLEncoder.encode(origin, "UTF-8")}&secret=$secret"
}
