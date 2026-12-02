package dev.codex.mobile

import androidx.compose.runtime.staticCompositionLocalOf

/** Standalone native components retain defaults; the application provides its graph's policy. */
internal val LocalMobileExecution = staticCompositionLocalOf { MobileExecution() }
