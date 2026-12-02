package dev.codex.mobile

/** A fresh selected-chat observation takes precedence over the slower catalog. */
internal fun displayChatSummary(state: ScreenState, chat: Chat): Chat {
    val activity = state.activity
    return if (state.activityCurrent && activity != null &&
        activity.threadId == state.selectedId && chat.id == state.selectedId)
        chat.copy(phase = activity.phase)
    else chat
}
