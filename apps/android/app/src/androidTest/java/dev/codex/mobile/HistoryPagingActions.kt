package dev.codex.mobile

import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.semantics.SemanticsActions
import androidx.compose.ui.semantics.SemanticsProperties
import androidx.compose.ui.test.*
import androidx.compose.ui.test.junit4.ComposeTestRule
import androidx.compose.ui.test.junit4.AndroidComposeTestRule
import androidx.lifecycle.ViewModelProvider
import androidx.test.platform.app.InstrumentationRegistry
import org.junit.Assert.assertTrue
import org.junit.Assert.assertNull

/** A real pointer must hit the top loading button, below the floating header. */
internal fun ComposeTestRule.loadEarlierPageFromTop(controller: MobileController? = null) {
    val reader = controller ?: pagingController()
    try { loadEarlierPageFromTopChecked(reader) }
    catch (error: Throwable) {
        if (reader != null) runCatching {
            val state = reader.state.value
            val earlier = historySlice(state).earlier
            InstrumentationRegistry.getInstrumentation().sendStatus(2, android.os.Bundle().apply {
                putString("historyPagingFailure", "selected=${state.selectedId} turns=${state.history?.turns?.size} earlierTurn=${earlier?.turnId} earlierError=${earlierHistoryError(state, earlier)} historyError=${state.historyError} olderError=${state.olderError} position=${state.historyPosition}")
            })
            val context = InstrumentationRegistry.getInstrumentation().targetContext
            androidx.test.uiautomator.UiDevice.getInstance(InstrumentationRegistry.getInstrumentation()).takeScreenshot(java.io.File(context.getExternalFilesDir(null), "history-paging-failure.png"))
        }
        throw error
    }
}

private fun ComposeTestRule.pagingController(): MobileController? {
    // Empty rules observe an ActivityScenario owned by their test; their Activity
    // provider throws intentionally. Such callers pass that scenario's controller.
    val activity = runCatching { (this as? AndroidComposeTestRule<*, *>)?.activity as? MainActivity }.getOrNull()
    var controller: MobileController? = null
    if (activity != null) runOnIdle { controller = ViewModelProvider(activity)[MobileViewModel::class.java].controller }
    return controller
}

private fun ComposeTestRule.loadEarlierPageFromTopChecked(controller: MobileController?) {
    fun pagingError(): String? = controller?.state?.value?.let { earlierHistoryError(it, historySlice(it).earlier) }
    val list = onNodeWithTag("history-list")
    list.performScrollToNode(hasTestTag("history-earlier-boundary"))
    waitUntil(15000) { onAllNodesWithTag("load-older").fetchSemanticsNodes().isNotEmpty() || onAllNodesWithTag("history-earlier-error").fetchSemanticsNodes().isNotEmpty() || pagingError() != null }
    onNodeWithTag("history-earlier-error").assertDoesNotExist()
    // An expected missing image can share the bottom surface while paging is healthy.
    assertNull("The requested history page must remain readable", pagingError())
    val button = onNodeWithTag("load-older").assertIsEnabled()
    repeat(5) {
        val bounds = button.fetchSemanticsNode().boundsInRoot
        val history = list.fetchSemanticsNode().boundsInRoot
        val header = onNodeWithTag("remote-header").fetchSemanticsNode().boundsInRoot
        val composer = onNodeWithTag("composer-shell").fetchSemanticsNode().boundsInRoot
        val top = maxOf(history.top, header.bottom) + 8f
        val bottom = minOf(history.bottom, composer.top) - 8f
        if (bounds.top >= top && bounds.bottom <= bottom) return@repeat
        val shift = bounds.center.y - (top + bottom) / 2f
        val reverse = list.fetchSemanticsNode().config[SemanticsProperties.VerticalScrollAxisRange].reverseScrolling
        list.performSemanticsAction(SemanticsActions.ScrollBy) { it(0f, if (reverse) -shift else shift) }
        waitForIdle()
    }
    val bounds = button.assertIsDisplayed().fetchSemanticsNode().boundsInRoot
    val header = onNodeWithTag("remote-header").fetchSemanticsNode().boundsInRoot
    val composer = onNodeWithTag("composer-shell").fetchSemanticsNode().boundsInRoot
    assertTrue("The entire top load button must be exposed: $bounds, header=$header, composer=$composer", bounds.top >= header.bottom + 8f && bounds.bottom <= composer.top - 8f)
    button.performTouchInput { click(Offset(width * .25f, centerY)) }
    waitUntil(15000) { onAllNodesWithTag("history-earlier-loading").fetchSemanticsNodes().isEmpty() }
}
