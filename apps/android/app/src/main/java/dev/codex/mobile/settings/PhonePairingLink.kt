package dev.codex.mobile

import java.net.URI
import java.net.URISyntaxException
import java.net.URLDecoder

internal class PhonePairingLink(val origin: String, val secret: String)

private val enrollmentSecret = Regex("[A-Za-z0-9_-]{43}")

internal fun isPhonePairingLink(input: String): Boolean =
    input.trimStart().startsWith("codexmobile:", ignoreCase = true)

internal fun parsePhonePairingLink(input: CharSequence?): PhonePairingLink? {
    if (input == null || input.length !in 1..2048) return null
    return try {
        val link = URI(input.toString().trim())
        if (!link.scheme.equals("codexmobile", ignoreCase = true) || link.rawAuthority != "pair" ||
            !link.rawPath.isNullOrEmpty() || link.rawFragment != null) return null

        val entries = link.rawQuery?.split('&', limit = 4) ?: return null
        if (entries.size != 3) return null
        val fields = entries.associate { entry ->
            val separator = entry.indexOf('=')
            require(separator > 0)
            entry.substring(0, separator) to entry.substring(separator + 1)
        }
        if (fields.size != 3 || fields["v"] != "1") return null
        val origin = URLDecoder.decode(fields["origin"] ?: return null, "UTF-8")
        val secret = URLDecoder.decode(fields["secret"] ?: return null, "UTF-8")
        if (!enrollmentSecret.matches(secret) || origin.any {
                it.isWhitespace() || it.isISOControl() || it == '\\' || it == '\uFFFD'
            }) return null

        val address = URI(origin)
        if (!address.scheme.equals("https", ignoreCase = true) || address.rawAuthority.isNullOrEmpty() ||
            '@' in address.rawAuthority || address.rawQuery != null || address.rawFragment != null ||
            (address.rawPath != "" && address.rawPath != "/")) return null
        PhonePairingLink(validateServerUrl(origin, debug = false), secret)
    } catch (_: URISyntaxException) {
        null
    } catch (_: IllegalArgumentException) {
        null
    }
}
