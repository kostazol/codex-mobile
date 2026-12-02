package dev.codex.mobile

import android.app.Activity
import android.os.Bundle
import androidx.test.platform.app.InstrumentationRegistry
import androidx.test.uiautomator.By
import androidx.test.uiautomator.UiDevice
import androidx.test.uiautomator.Until
import java.io.File
import org.junit.Assert.*

/** Preserve and dismiss only known emulator launcher dialogs, never an app ANR. */
internal fun clearKnownLauncherDialog(activity: Activity, device: UiDevice, checkpoint: String) {
    device.waitForIdle()
    val dialog = listOf("Quickstep isn't responding", "Pixel Launcher isn't responding")
        .map { By.pkg("android").text(it) }.firstOrNull { device.hasObject(it) } ?: return
    val evidence = "launcher-anr-1-$checkpoint.png"
    assertTrue(device.takeScreenshot(File(activity.getExternalFilesDir(null), evidence)))
    InstrumentationRegistry.getInstrumentation().sendStatus(2, Bundle().apply { putString("launcherAnrEvidence", evidence) })
    val close = device.findObject(By.pkg("android").res("android:id/aerr_close").text("Close app"))
    assertNotNull("Known launcher dialog must expose Close app", close)
    close!!.click()
    assertTrue("Known launcher dialog must close before visual inspection", device.wait(Until.gone(dialog), 5000))
    device.waitForIdle()
}
