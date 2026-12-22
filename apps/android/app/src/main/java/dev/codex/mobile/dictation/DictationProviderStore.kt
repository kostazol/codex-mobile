package dev.codex.mobile

import android.content.Context
import kotlinx.coroutines.CoroutineDispatcher
import kotlinx.coroutines.sync.Mutex
import kotlinx.coroutines.sync.withLock
import kotlinx.coroutines.withContext
import kotlinx.serialization.Serializable
import okhttp3.HttpUrl.Companion.toHttpUrlOrNull
import java.io.File
import java.io.IOException
import java.net.URI
import java.net.URISyntaxException
import javax.crypto.Cipher
import javax.crypto.spec.GCMParameterSpec

internal const val DEFAULT_DICTATION_PROVIDER_MODEL = "gpt-4o-transcribe"
private const val TRANSCRIPTION_PATH = "/audio/transcriptions"
private val PROVIDER_SCHEME_PREFIX = Regex("^[A-Za-z][A-Za-z0-9+.-]*://")

@Serializable
internal data class DictationProviderSettings(val endpoint: String, val model: String, val apiKey: String?) {
    override fun toString() = "DictationProviderSettings"
}

internal enum class DictationProviderSettingsField { Endpoint, Model, ApiKey }
internal class DictationProviderSettingsException(val field: DictationProviderSettingsField) :
    IllegalArgumentException("Invalid dictation provider setting: ${field.name}.")

internal fun validateDictationProviderSettings(
    endpoint: String,
    model: String,
    apiKey: String?,
    allowLoopbackHttp: Boolean = BuildConfig.ALLOW_LOOPBACK_HTTP,
): DictationProviderSettings {
    fun invalidEndpoint(): Nothing = throw DictationProviderSettingsException(DictationProviderSettingsField.Endpoint)

    val input = endpoint.trim()
    if (input.length > 2048 || '\\' in input) invalidEndpoint()
    val address = if (PROVIDER_SCHEME_PREFIX.containsMatchIn(input)) input else "https://$input"
    val uri = try { URI(address) } catch (_: URISyntaxException) { invalidEndpoint() }
    val authority = uri.rawAuthority
    if (authority.isNullOrBlank() || authority.endsWith(':') || '@' in authority || uri.rawQuery != null || uri.rawFragment != null) invalidEndpoint()
    val url = address.toHttpUrlOrNull() ?: invalidEndpoint()
    if (!url.isHttps && !(allowLoopbackHttp && url.host in setOf("localhost", "127.0.0.1", "10.0.2.2"))) invalidEndpoint()
    val path = url.encodedPath.trimEnd('/')
    val transcriptionPath = when {
        path.endsWith(TRANSCRIPTION_PATH) -> path
        path.endsWith("/v1") -> path + TRANSCRIPTION_PATH
        else -> "$path/v1$TRANSCRIPTION_PATH"
    }
    val canonical = url.newBuilder().encodedPath(transcriptionPath).build().toString()
    if (canonical.length > 2048) invalidEndpoint()

    val modelId = model.trim()
    if (modelId.isEmpty() || modelId.length > 256 || modelId.any(Char::isISOControl)) {
        throw DictationProviderSettingsException(DictationProviderSettingsField.Model)
    }
    val token = apiKey?.trim()?.takeIf(String::isNotEmpty)
    if (token != null && (token.length > 4096 || token.any { it !in '!'..'~' })) {
        throw DictationProviderSettingsException(DictationProviderSettingsField.ApiKey)
    }
    return DictationProviderSettings(canonical, modelId, token)
}

/** Phone-wide settings. A damaged provider file cannot prevent opening paired servers. */
internal class DictationProviderStore(context: Context, private val ioDispatcher: CoroutineDispatcher) {
    private val file = AtomicPrivateFile(File(context.noBackupFilesDir, "dictation-provider-v1.bin"))

    suspend fun load(): DictationProviderSettings? = mutex.withLock {
        withContext(ioDispatcher) {
            val input = file.openRead() ?: return@withContext null
            val encrypted = input.use {
                if (it.channel.size() !in 29L..MAX_FILE_BYTES) throw IOException("Invalid dictation provider settings file.")
                it.readBytes()
            }
            val cipher = Cipher.getInstance("AES/GCM/NoPadding")
            cipher.init(Cipher.DECRYPT_MODE, privateStateKey(KEY_ALIAS, create = false), GCMParameterSpec(128, encrypted, 0, 12))
            val json = cipher.doFinal(encrypted, 12, encrypted.size - 12).toString(Charsets.UTF_8)
            try {
                WireJson.decodeFromString<DictationProviderSettings?>(json)?.let {
                    validateDictationProviderSettings(it.endpoint, it.model, it.apiKey)
                }
            } catch (_: IllegalArgumentException) {
                throw IOException("Invalid dictation provider settings file.")
            }
        }
    }

    suspend fun save(value: DictationProviderSettings?) = mutex.withLock {
        withContext(ioDispatcher) {
            val settings = value?.let { validateDictationProviderSettings(it.endpoint, it.model, it.apiKey) }
            val cipher = Cipher.getInstance("AES/GCM/NoPadding")
            cipher.init(Cipher.ENCRYPT_MODE, privateStateKey(KEY_ALIAS, create = true))
            val data = cipher.iv + cipher.doFinal(WireJson.encodeToString(settings).toByteArray(Charsets.UTF_8))
            if (data.size > MAX_FILE_BYTES) throw IOException("Dictation provider settings exceeded their size limit.")
            file.write(data)
        }
    }

    private companion object {
        const val KEY_ALIAS = "codex-mobile-dictation-provider-v1"
        const val MAX_FILE_BYTES = 16L * 1024
        val mutex = Mutex()
    }
}
