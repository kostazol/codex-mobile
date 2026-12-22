package dev.codex.mobile

import android.content.Context
import android.security.keystore.KeyGenParameterSpec
import android.security.keystore.KeyPermanentlyInvalidatedException
import android.security.keystore.KeyProperties
import kotlinx.coroutines.CoroutineDispatcher
import kotlinx.coroutines.sync.Mutex
import kotlinx.coroutines.sync.withLock
import kotlinx.coroutines.withContext
import kotlinx.serialization.Serializable
import kotlinx.serialization.SerializationException
import kotlinx.serialization.json.JsonObject
import kotlinx.serialization.json.JsonPrimitive
import kotlinx.serialization.json.decodeFromJsonElement
import kotlinx.serialization.json.intOrNull
import java.io.File
import java.security.KeyStore
import javax.crypto.AEADBadTagException
import javax.crypto.Cipher
import javax.crypto.KeyGenerator
import javax.crypto.SecretKey
import javax.crypto.spec.GCMParameterSpec

enum class PrivateStateRestoreFailure { Temporary, UnsupportedVersion, Unreadable }

internal class PrivateStateReadException(val failure: PrivateStateRestoreFailure, cause: Exception? = null) : Exception(cause)

@Serializable
private data class SavedConnections(val schemaVersion: Int, val active: SavedState, val inactive: List<SavedState>)

internal fun privateStateKey(alias: String, create: Boolean): SecretKey {
    val store = KeyStore.getInstance("AndroidKeyStore").apply { load(null) }
    (store.getKey(alias, null) as? SecretKey)?.let { return it }
    if (!create) throw PrivateStateReadException(PrivateStateRestoreFailure.Unreadable)
    return KeyGenerator.getInstance(KeyProperties.KEY_ALGORITHM_AES, "AndroidKeyStore").apply {
        init(KeyGenParameterSpec.Builder(alias, KeyProperties.PURPOSE_ENCRYPT or KeyProperties.PURPOSE_DECRYPT)
            .setBlockModes(KeyProperties.BLOCK_MODE_GCM).setEncryptionPaddings(KeyProperties.ENCRYPTION_PADDING_NONE)
            .setKeySize(256).setRandomizedEncryptionRequired(true).build())
    }.generateKey()
}

internal fun encodePrivateState(value: SavedState): String = if (value.inactiveServers.isEmpty()) {
    WireJson.encodeToString(value)
} else {
    // Older clients reject version 2 before they can overwrite other pairings.
    WireJson.encodeToString(SavedConnections(2, value.copy(inactiveServers = emptyList()), value.inactiveServers))
}

internal fun decodePrivateState(plaintext: String): SavedState = try {
    val payload = WireJson.parseToJsonElement(plaintext) as? JsonObject ?: throw SerializationException("Expected a private state object.")
    val version = payload["schemaVersion"]?.let {
        (it as? JsonPrimitive)?.intOrNull ?: throw SerializationException("Invalid private state version.")
    } ?: 1
    val value = when (version) {
        1 -> WireJson.decodeFromJsonElement<SavedState>(payload).also {
            if (it.inactiveServers.isNotEmpty()) throw SerializationException("Unexpected saved connections.")
        }
        2 -> WireJson.decodeFromJsonElement<SavedConnections>(payload).let { saved ->
            val profiles = listOf(saved.active) + saved.inactive
            if (profiles.any { it.schemaVersion != 1 }) throw PrivateStateReadException(PrivateStateRestoreFailure.UnsupportedVersion)
            if (profiles.any { it.inactiveServers.isNotEmpty() } ||
                saved.inactive.any { it.session == null || it.serverUrl.isBlank() } ||
                profiles.map { it.serverUrl }.distinct().size != profiles.size) {
                throw SerializationException("Invalid saved connections.")
            }
            saved.active.copy(inactiveServers = saved.inactive)
        }
        else -> throw PrivateStateReadException(PrivateStateRestoreFailure.UnsupportedVersion)
    }
    value
} catch (error: SerializationException) {
    throw PrivateStateReadException(PrivateStateRestoreFailure.Unreadable, error)
}

/** One bounded private file. No WebView storage, disk HTTP cache or backup copy. */
class EncryptedStore(context: Context, private val ioDispatcher: CoroutineDispatcher) : PrivateStore {
    constructor(context: Context) : this(context, MobileExecution().io)
    companion object {
        // Serialize reads, recovery and writes across store instances.
        private val mutex = Mutex()
        private val persistedDigests = HashMap<String, String>()
    }
    private val stateFile = File(context.noBackupFilesDir, "private-state-v1.bin")
    private val file = AtomicPrivateFile(stateFile)
    private val alias = "codex-mobile-state-v1"
    private fun cacheKey(): String = runCatching { stateFile.canonicalPath }.getOrDefault(stateFile.absolutePath)
    override suspend fun load(): SavedState = mutex.withLock { withContext(ioDispatcher) {
        val key = cacheKey()
        val input = file.openRead() ?: run {
            persistedDigests.remove(key)
            return@withContext SavedState()
        }
        val encrypted = input.use {
            if (it.channel.size() !in 29L..(5L * 1024 * 1024)) {
                persistedDigests.remove(key)
                throw PrivateStateReadException(PrivateStateRestoreFailure.Unreadable)
            }
            it.readBytes()
        }
        val state = try {
            val cipher = Cipher.getInstance("AES/GCM/NoPadding")
            cipher.init(Cipher.DECRYPT_MODE, privateStateKey(alias, create = false), GCMParameterSpec(128, encrypted.copyOfRange(0, 12)))
            val plain = cipher.doFinal(encrypted.copyOfRange(12, encrypted.size))
            decodePrivateState(plain.toString(Charsets.UTF_8)).also {
                persistedDigests[key] = sha256(plain)
            }
        } catch (error: AEADBadTagException) {
            persistedDigests.remove(key)
            throw PrivateStateReadException(PrivateStateRestoreFailure.Unreadable, error)
        } catch (error: KeyPermanentlyInvalidatedException) {
            persistedDigests.remove(key)
            throw PrivateStateReadException(PrivateStateRestoreFailure.Unreadable, error)
        } catch (error: PrivateStateReadException) {
            persistedDigests.remove(key)
            throw error
        }
        boundSavedState(state, System.currentTimeMillis())
    } }
    override suspend fun save(value: SavedState) = mutex.withLock { withContext(ioDispatcher) {
        val key = cacheKey()
        val plain = encodePrivateState(privateStateForWrite(value, System.currentTimeMillis())).toByteArray(Charsets.UTF_8)
        // Leave room for the GCM nonce and authentication tag within the read limit.
        if (plain.size >= 5 * 1024 * 1024 - 64) throw PrivateStateCapacityException()
        val digest = sha256(plain)
        if (persistedDigests[key] == digest && stateFile.isFile) return@withContext
        persistedDigests.remove(key)
        val cipher = Cipher.getInstance("AES/GCM/NoPadding"); cipher.init(Cipher.ENCRYPT_MODE, privateStateKey(alias, create = true))
        val encoded = cipher.iv + cipher.doFinal(plain)
        file.write(encoded)
        persistedDigests[key] = digest
    } }
}
