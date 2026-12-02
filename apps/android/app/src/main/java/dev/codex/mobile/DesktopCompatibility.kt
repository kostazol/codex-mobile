package dev.codex.mobile

/** Typed, transient feedback for the current conversation; never a command retry. */
data class DesktopCompatibilityIssue(val code: String?, val requiredAction: String?, val message: String) {
    val needsDesktopAdaptation: Boolean get() = code == "desktop_incompatible" || requiredAction == "adapt_pc_server"
}

internal fun desktopCompatibilityIssue(error: Exception): DesktopCompatibilityIssue? =
    (error as? ApiFailure)?.takeIf { it.needsDesktopAdaptation }?.let { DesktopCompatibilityIssue(it.code, it.requiredAction, it.message) }

internal fun ScreenState.currentDesktopCompatibilityIssues(): List<DesktopCompatibilityIssue> = listOfNotNull(
    activityCompatibilityIssue, composerCompatibilityIssue, queueCompatibilityIssue,
    commandCompatibilityIssue, queueMutationCompatibilityIssue).filter { it.needsDesktopAdaptation }
