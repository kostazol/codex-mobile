package dev.codex.mobile

import android.content.ContextWrapper
import android.os.Build
import androidx.test.platform.app.InstrumentationRegistry
import java.io.File
import kotlinx.coroutines.runBlocking
import org.junit.Assert.*
import org.junit.Test

/** Test-APK-only encrypted baseline; the runner rejects physical-device selection. */
class ImpactBaselineScenarioTest {
    private fun stores(): Pair<EncryptedStore, EncryptedStore> {
        assertEquals("The owned impact runner must request this control", "true",
            InstrumentationRegistry.getArguments().getString("ownedImpactBaseline"))
        assertTrue("Baseline controls must run only on an emulator", Build.HARDWARE in setOf("ranchu", "goldfish"))
        val context = InstrumentationRegistry.getInstrumentation().targetContext
        val baseline = object : ContextWrapper(context) {
            override fun getNoBackupFilesDir() = File(context.noBackupFilesDir, "impact-baseline").apply { mkdirs() }
        }
        return EncryptedStore(context) to EncryptedStore(baseline)
    }
    @Test fun captureBaseline() = runBlocking {
        val (current, baseline) = stores()
        val state = current.load()
        assertNotNull(state.session)
        assertEquals("chat-01", state.selectedId)
        assertEquals("Remember this private draft", state.drafts["chat-01"])
        assertTrue(state.pendingCommands.isEmpty())
        baseline.save(state)
        assertTrue("Captured pairing must remain exact", state.session == baseline.load().session)
    }
    @Test fun restoreBaseline() = runBlocking {
        val (current, baseline) = stores()
        val state = baseline.load()
        assertNotNull(state.session)
        assertEquals("chat-01", state.selectedId)
        assertTrue(state.pendingCommands.isEmpty())
        current.save(state)
        val restored = current.load()
        assertTrue("Restored pairing must remain exact", state.session == restored.session)
        assertEquals(state.selectedId, restored.selectedId)
        assertEquals(state.drafts, restored.drafts)
        assertEquals(state.attachments, restored.attachments)
        assertEquals(state.composerSelections, restored.composerSelections)
    }
}
