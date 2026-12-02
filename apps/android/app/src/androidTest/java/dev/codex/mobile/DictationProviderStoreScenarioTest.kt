package dev.codex.mobile

import android.content.ContextWrapper
import androidx.test.platform.app.InstrumentationRegistry
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.runBlocking
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNull
import org.junit.Test
import java.io.File
import java.nio.file.Files

class DictationProviderStoreScenarioTest {
    @Test fun encryptedProviderSettingsSurviveRestoreAndClearIndependentlyOfPairing() = runBlocking {
        val base = InstrumentationRegistry.getInstrumentation().targetContext
        val folder = Files.createTempDirectory(base.noBackupFilesDir.toPath(), "test-dictation-provider-").toFile()
        val isolated = object : ContextWrapper(base) {
            override fun getNoBackupFilesDir() = folder
        }
        val store = DictationProviderStore(isolated, Dispatchers.IO)
        val savedState = EncryptedStore(isolated)
        val draft = "Private draft fixture"
        val session = Session(1, "test-host", "epoch", Capabilities(), "test-device", "synthetic-access", "synthetic-refresh", Long.MAX_VALUE, Long.MAX_VALUE)
        val profile = SavedState(serverUrl = "https://server.example.com", session = session, drafts = mapOf("test-chat" to draft))
        val settings = validateDictationProviderSettings("https://provider.example.com", DEFAULT_DICTATION_PROVIDER_MODEL, "synthetic-provider-key")
        try {
            assertNull(store.load())
            savedState.save(profile)
            store.save(settings)
            val bytes = File(folder, "dictation-provider-v1.bin").readBytes().toString(Charsets.ISO_8859_1)
            assertFalse(bytes.contains("provider.example.com"))
            assertFalse(bytes.contains("synthetic-provider-key"))
            assertEquals(settings, DictationProviderStore(isolated, Dispatchers.IO).load())
            store.save(null)
            assertNull(DictationProviderStore(isolated, Dispatchers.IO).load())
            val restored = savedState.load()
            assertEquals(session, restored.session)
            assertEquals(draft, restored.drafts["test-chat"])
        } finally {
            folder.deleteRecursively()
        }
    }
}
