package dev.codex.mobile

import android.content.pm.ApplicationInfo
import android.content.pm.PackageManager
import android.security.NetworkSecurityPolicy
import androidx.test.platform.app.InstrumentationRegistry
import com.google.firebase.FirebaseApp
import org.junit.Assert.*
import org.junit.Test
import org.xmlpull.v1.XmlPullParser

/** Inspect the installed target, never the instrumentation APK's BuildConfig. */
class DistributionScenarioTest {
    @Test fun installedNeutralDistributionDoesNotConfigureFirebase() {
        val context = InstrumentationRegistry.getInstrumentation().targetContext
        val application = context.packageManager.getApplicationInfo(context.packageName, PackageManager.GET_META_DATA)
        when (val configuration = application.metaData?.getString("dev.codex.mobile.PUSH_CONFIGURATION")) {
            "neutral" -> {
                assertFalse("The neutral distribution cannot enroll in Firebase Push", PushRuntime.configured)
                assertTrue("The neutral distribution did not initialize a Firebase app", FirebaseApp.getApps(context).isEmpty())
            }
            "configured" -> Unit // Configured builds have a separate delivery test.
            else -> fail("Unexpected Push configuration: $configuration")
        }
    }

    @Test fun installedDistributionExcludesModernCloudAndDeviceExtractionForPrivateStorage() {
        val context = InstrumentationRegistry.getInstrumentation().targetContext
        assertEquals(0, context.applicationInfo.flags and ApplicationInfo.FLAG_ALLOW_BACKUP)
        // Read the installed compiled manifest through the public asset/XML APIs;
        // ApplicationInfo.dataExtractionRulesRes is hidden, not a supported SDK API.
        var declared = 0
        var targetManifest = false
        context.assets.openXmlResourceParser("AndroidManifest.xml").use { parser ->
            while (parser.eventType != XmlPullParser.END_DOCUMENT) {
                if (parser.eventType == XmlPullParser.START_TAG && parser.name == "manifest")
                    targetManifest = parser.getAttributeValue(null, "package") == context.packageName
                if (parser.eventType == XmlPullParser.START_TAG && parser.name == "application")
                    declared = parser.getAttributeResourceValue("http://schemas.android.com/apk/res/android", "dataExtractionRules", 0)
                parser.next()
            }
        }
        assertTrue("Read the target manifest, not an instrumentation or framework manifest", targetManifest)
        assertTrue("Installed app must explicitly declare modern private extraction rules", declared != 0)
        assertEquals(R.xml.data_extraction_rules, declared)
        val modes = linkedMapOf<String, MutableSet<String>>()
        var active: String? = null
        context.resources.getXml(declared).use { parser ->
            while (parser.eventType != XmlPullParser.END_DOCUMENT) {
                if (parser.eventType == XmlPullParser.START_TAG) when (parser.depth) {
                    1 -> assertEquals("data-extraction-rules", parser.name)
                    2 -> {
                        val name = parser.name
                        assertTrue(name in setOf("cloud-backup", "device-transfer"))
                        assertNull("Do not accept duplicate extraction sections", modes.put(name, linkedSetOf()))
                        active = name
                    }
                    3 -> {
                        assertEquals("Private extraction cannot contain an include rule", "exclude", parser.name)
                        assertEquals(".", parser.getAttributeValue(null, "path"))
                        val domain = parser.getAttributeValue(null, "domain")
                        assertNotNull(domain)
                        assertTrue("Do not accept duplicate exclusion domains", modes.getValue(active!!).add(domain))
                    }
                    else -> fail("Unexpected nested extraction policy")
                }
                if (parser.eventType == XmlPullParser.END_TAG && parser.depth == 2) active = null
                parser.next()
            }
        }
        assertEquals(setOf("cloud-backup", "device-transfer"), modes.keys)
        val privateDomains = setOf("root", "file", "database", "sharedpref", "external", "device_root", "device_file", "device_database", "device_sharedpref")
        modes.forEach { (mode, domains) -> assertEquals("All private domains must be excluded for $mode", privateDomains, domains) }
    }

    @Test fun installedDistributionKeepsIdentityWithoutDebuggingBackupOrDeveloperActivities() {
        val context = InstrumentationRegistry.getInstrumentation().targetContext
        assertEquals("dev.codex.mobile.debug", context.packageName)
        assertEquals("The shipped target must not be debuggable", 0, context.applicationInfo.flags and ApplicationInfo.FLAG_DEBUGGABLE)
        assertEquals(0, context.applicationInfo.flags and ApplicationInfo.FLAG_ALLOW_BACKUP)
        assertEquals(0, context.applicationInfo.flags and ApplicationInfo.FLAG_TEST_ONLY)
        val activities = context.packageManager.getPackageInfo(context.packageName, PackageManager.GET_ACTIVITIES).activities.orEmpty().map { it.name }
        assertTrue(MainActivity::class.java.name in activities)
        assertFalse("Compose test hosts belong only in tests", "androidx.activity.ComponentActivity" in activities)
        assertFalse(activities.any { it.startsWith("androidx.compose.ui.tooling.") })
    }

    @Test fun installedDistributionRetainsHttpsAndOnlyTheExistingLiteralLocalTransportExceptions() {
        val policy = NetworkSecurityPolicy.getInstance()
        assertFalse(policy.isCleartextTrafficPermitted("example.com"))
        assertThrows(IllegalArgumentException::class.java) { HttpApi("http://example.com") }
        assertThrows(IllegalArgumentException::class.java) { HttpApi("https://user:password@example.com") }
        assertThrows(IllegalArgumentException::class.java) { HttpApi("https://example.com/?token=invalid") }
        HttpApi("https://example.com")
        for (host in listOf("127.0.0.1", "localhost", "10.0.2.2")) {
            assertTrue("Retain the already supported local origin: $host", policy.isCleartextTrafficPermitted(host))
            HttpApi("http://$host:8788")
        }
    }
}
