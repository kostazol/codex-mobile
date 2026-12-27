package dev.codex.mobile

/** The menu and the write path must agree. A Desktop speed choice cannot apply draft settings. */
internal fun ComposerOptions.speedExpectation(model: ComposerModel, effort: String?): ComposerSpeedExpected? {
    val observed = speed ?: return null
    val ownerModel = selectedModel ?: return null
    if (queueOnly || !canSend || observed.selectedTier == "flex") return null
    if (effort !in model.efforts && !(effort == null && model.efforts.isEmpty())) return null
    if (observed.desktopWritable) {
        if (model.id != ownerModel || effort != selectedEffort) return null
    } else if (!observed.known) return null
    // A previous tier for this model is informational only. It is never a write precondition.
    return ComposerSpeedExpected(ownerModel, selectedEffort, observed.selectedTier.takeIf { observed.known },
        known = observed.known)
}
