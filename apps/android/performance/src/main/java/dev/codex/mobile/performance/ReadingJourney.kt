package dev.codex.mobile.performance

import android.content.ComponentName
import android.content.Intent
import android.graphics.Rect
import android.os.SystemClock
import android.util.Xml
import androidx.test.platform.app.InstrumentationRegistry
import androidx.benchmark.macro.MacrobenchmarkScope
import androidx.test.uiautomator.By
import androidx.test.uiautomator.Configurator
import androidx.test.uiautomator.Direction
import androidx.test.uiautomator.UiDevice
import androidx.test.uiautomator.UiObject2
import androidx.test.uiautomator.Until
import java.io.ByteArrayOutputStream
import java.io.StringReader
import org.junit.Assert.assertTrue
import org.xmlpull.v1.XmlPullParser

/** Prepared by the existing authenticated native vertical slice, outside measurement. */
internal fun MacrobenchmarkScope.openPreparedConversation(restoreTail: Boolean = false): Unit = withReadingSynchronization {
    startActivityAndWait(Intent(Intent.ACTION_MAIN).apply {
        component = ComponentName(BuildConfig.TARGET_PACKAGE, "dev.codex.mobile.MainActivity")
        addCategory(Intent.CATEGORY_LAUNCHER)
        addFlags(Intent.FLAG_ACTIVITY_NEW_TASK)
    })
    if (restoreTail) device.restoreNewest()
    assertTrue("The real restored conversation must become readable", device.wait(Until.hasObject(By.text(LATEST_RESULT)), 15_000))
    if (restoreTail) {
        awaitReadingViewportStable()
        assertTrue("The newest result must remain visible after restoration", device.hasObject(By.text(LATEST_RESULT)))
    }
}

/** The same measured gestures collect the profile; closed bodies remain closed. */
internal fun MacrobenchmarkScope.readConversation() = withReadingSynchronization {
    val stops = mutableListOf<String>()
    fun move(direction: Direction): Int {
        val history = device.wait(Until.findObject(By.pkg(BuildConfig.TARGET_PACKAGE).scrollable(true)), 5_000)
            ?: throw AssertionError("The restored conversation has no scrollable history")
        history.readingSwipe(if (direction == Direction.UP) Direction.DOWN else Direction.UP)
        val sample = awaitReadingViewportStable("gesture ${stops.size + 1} ${direction.name}").joinToString("\n")
        stops += "${direction.name}:${fixturePositions(sample)}"
        return fixtureMarker.findAll(sample).maxOfOrNull { it.fixturePosition() } ?: -1
    }
    fun requirePosition(observed: Boolean, message: String) {
        if (observed) return
        val viewport = runCatching {
            val xml = device.windowHierarchy()
            "${fixturePositions(xml)}, latest text present=${LATEST_RESULT in xml}"
        }.getOrDefault("unavailable")
        throw AssertionError("$message (stops ${stops.joinToString("; ")}, final accessibility $viewport)")
    }
    val earlier = List(3) { move(Direction.UP) }.last()
    requirePosition(earlier >= 0 && device.wait(Until.gone(By.text(LATEST_RESULT)), 5_000), "Scroll measurement must reach readable earlier history")
    val later = List(3) { move(Direction.DOWN) }.max()
    requirePosition(later > earlier, "Return scrolling must reach later visible messages")
}

private fun UiObject2.readingSwipe(direction: Direction) {
    val margin = visibleBounds.height() / 4
    setGestureMargins(24, margin, 24, margin)
    val density = InstrumentationRegistry.getInstrumentation().targetContext.resources.displayMetrics.density
    // Use the fling path and speed without its five-second edge-event wait.
    swipe(direction, 1f, (7_500 * density).toInt())
}

/** Keep tail normalization outside the measured gestures. */
private fun UiDevice.restoreNewest() {
    if (hasObject(By.text(LATEST_RESULT))) return
    val history = wait(Until.findObject(By.pkg(BuildConfig.TARGET_PACKAGE).scrollable(true)), 15_000)
        ?: throw AssertionError("The restored conversation has no scrollable history")
    if (hasObject(By.text(LATEST_RESULT))) return
    val jump = findObject(By.pkg(BuildConfig.TARGET_PACKAGE).desc("Scroll to latest message").enabled(true))
    // The control is hidden within a short offset of the tail.
    if (jump != null) jump.click() else history.readingSwipe(Direction.UP)
}

private fun UiDevice.windowHierarchy(): String {
    val output = ByteArrayOutputStream()
    dumpWindowHierarchy(output)
    return output.toString(Charsets.UTF_8.name())
}

private data class ReadingViewport(val bounds: Rect, val rows: List<String>)

/** Use a single visible window snapshot instead of refreshing each UiObject2 property. */
private fun UiDevice.readingViewport(): ReadingViewport? {
    val parser = Xml.newPullParser().apply { setInput(StringReader(windowHierarchy())) }
    var historyDepth = -1
    var historyBounds: Rect? = null
    val rows = mutableListOf<String>()
    while (parser.next() != XmlPullParser.END_DOCUMENT) {
        if (parser.eventType == XmlPullParser.END_TAG && parser.depth == historyDepth) break
        if (parser.eventType != XmlPullParser.START_TAG || parser.name != "node") continue
        val viewport = historyBounds
        if (viewport == null) {
            if (parser.getAttributeValue(null, "package") == BuildConfig.TARGET_PACKAGE &&
                parser.getAttributeValue(null, "scrollable") == "true") {
                historyBounds = parser.nodeBounds()
                if (historyBounds != null) historyDepth = parser.depth
            }
            continue
        }
        val text = parser.getAttributeValue(null, "text")?.takeIf { it.isNotBlank() } ?: continue
        val bounds = parser.nodeBounds() ?: continue
        if (bounds.intersect(viewport)) rows += "$text:${bounds.top}:${bounds.bottom}"
    }
    return historyBounds?.let { ReadingViewport(it, rows) }
}

private fun XmlPullParser.nodeBounds(): Rect? {
    val bounds = visibleBounds.matchEntire(getAttributeValue(null, "bounds").orEmpty()) ?: return null
    val (left, top, right, bottom) = bounds.destructured
    return Rect(left.toInt(), top.toInt(), right.toInt(), bottom.toInt()).takeUnless { it.isEmpty }
}

/** Observe the scrolling content, not unrelated foreground polling accessibility events. */
private fun MacrobenchmarkScope.awaitReadingViewportStable(context: String = "tail restoration"): List<String> {
    val started = SystemClock.uptimeMillis()
    var changedAt = started
    var previous: List<String>? = null
    var lastViewport: ReadingViewport? = null
    var samples = 0
    var populatedSamples = 0
    var readableSamples = 0
    var longestSampleMs = 0L
    while (SystemClock.uptimeMillis() - started < 5_000) {
        val sampleStarted = SystemClock.uptimeMillis()
        val viewport = runCatching { device.readingViewport() }.getOrNull()
        val now = SystemClock.uptimeMillis()
        samples++
        longestSampleMs = maxOf(longestSampleMs, now - sampleStarted)
        if (viewport != null) lastViewport = viewport
        val rows = viewport?.rows.orEmpty()
        if (rows.isNotEmpty()) populatedSamples++
        val current = rows.takeIf { it.any(fixtureMarker::containsMatchIn) }
        if (current != null) readableSamples++
        if (current == null || current != previous) changedAt = now
        if (current != null && current == previous && now - changedAt >= 200) return current
        previous = current
        SystemClock.sleep(50)
    }
    val elapsed = SystemClock.uptimeMillis() - started
    val lastRows = lastViewport?.rows.orEmpty()
    val lastBounds = lastViewport?.bounds?.toShortString() ?: "unavailable"
    throw AssertionError("The reading viewport did not settle ($context, $elapsed ms, " +
        "$readableSamples/$samples readable samples, ${populatedSamples - readableSamples} non-fixture samples, " +
        "longest lookup $longestSampleMs ms, last scrollable $lastBounds with ${lastRows.size} rows, " +
        "fixture markers ${fixturePositions(lastRows.joinToString("\n"))})")
}

private val fixtureMarker = Regex(
    """(Request|Result) ([1-9]|[12][0-9]|3[0-5]):|Earlier timeline comment ([1-9]|[12][0-9]|30)\.|Timeline comment (before|after) agent\b""",
)

/** The pinned fixture places its 30 numbered and two named comments inside turn 35. */
private fun MatchResult.fixturePosition(): Int {
    val (kind, turn, comment, relativeToAgent) = destructured
    return when {
        kind == "Request" -> turn.toInt() * FIXTURE_TURN_STRIDE
        kind == "Result" -> turn.toInt() * FIXTURE_TURN_STRIDE + FIXTURE_TURN_STRIDE - 1
        comment.isNotEmpty() -> LATEST_FIXTURE_TURN * FIXTURE_TURN_STRIDE + comment.toInt()
        relativeToAgent == "before" -> LATEST_FIXTURE_TURN * FIXTURE_TURN_STRIDE + 31
        else -> LATEST_FIXTURE_TURN * FIXTURE_TURN_STRIDE + 32
    }
}

private val visibleBounds = Regex("\\[(-?\\d+),(-?\\d+)\\]\\[(-?\\d+),(-?\\d+)\\]")
private fun fixturePositions(text: String): String =
    fixtureMarker.findAll(text).map { it.value.trimEnd(':', '.') }.distinct().take(12).toList().toString()

/** Polling must not turn every accessibility lookup into an application-idle wait. */
private inline fun <T> withReadingSynchronization(block: () -> T): T {
    val configuration = Configurator.getInstance()
    val previous = configuration.waitForIdleTimeout
    configuration.setWaitForIdleTimeout(0)
    try { return block() } finally { configuration.setWaitForIdleTimeout(previous) }
}

private const val LATEST_RESULT = "Result 35: the example change is ready for review."
private const val LATEST_FIXTURE_TURN = 35
private const val FIXTURE_TURN_STRIDE = 100
