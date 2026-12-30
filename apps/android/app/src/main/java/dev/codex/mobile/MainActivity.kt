package dev.codex.mobile

import android.content.ActivityNotFoundException
import android.os.Bundle
import androidx.activity.ComponentActivity
import androidx.activity.SystemBarStyle
import androidx.activity.compose.setContent
import androidx.activity.enableEdgeToEdge
import androidx.activity.viewModels
import androidx.compose.material3.MaterialTheme
import androidx.compose.runtime.*
import androidx.compose.ui.graphics.toArgb
import androidx.compose.ui.platform.LocalFocusManager
import androidx.core.view.WindowCompat
import androidx.lifecycle.Lifecycle
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import androidx.lifecycle.lifecycleScope
import androidx.lifecycle.repeatOnLifecycle
import androidx.lifecycle.viewmodel.compose.viewModel
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext

class MainActivity : ComponentActivity() {
    private val appUpdater by viewModels<AppUpdateViewModel>()
    private val pushTarget = kotlinx.coroutines.flow.MutableStateFlow<android.content.Intent?>(null)
    override fun onNewIntent(intent: android.content.Intent) { super.onNewIntent(intent); setIntent(intent); pushTarget.value = intent }
    override fun onStart() {
        super.onStart()
        appUpdater.foreground()
    }

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState); MessageFileExport.initialize(this); enableEdgeToEdge()
        pushTarget.value = intent
        lifecycleScope.launch {
            repeatOnLifecycle(Lifecycle.State.RESUMED) {
                appUpdater.confirmation.collect { confirmation ->
                    if (confirmation != null && appUpdater.takeConfirmation(confirmation)) {
                        try {
                            startActivity(confirmation)
                        } catch (_: ActivityNotFoundException) {
                            appUpdater.systemIntentFailed()
                        } catch (_: SecurityException) {
                            appUpdater.systemIntentFailed()
                        }
                    }
                }
            }
        }
        setContent {
            val graph = (application as MobileApplication).graph
            val vm: MobileViewModel = viewModel(factory = graph.viewModelFactory)
            val state by vm.state.collectAsStateWithLifecycle()
            val notice by pushTarget.collectAsStateWithLifecycle()
            val focusManager = LocalFocusManager.current
            LaunchedEffect(state.privateStateRestored, state.serverUrl, state.session?.serverId, state.session?.deviceId,
                state.serverSwitchBusy, state.pairing, state.privateClearBusy, state.privateClearPending, notice) {
                val pending = notice ?: return@LaunchedEffect
                if (!state.privateStateRestored || pushTarget.value !== pending) return@LaunchedEffect
                val profile = pending.getStringExtra("pushProfile")
                val record = profile?.let {
                    withContext(Dispatchers.IO) {
                        runCatching { PushStore.read(this@MainActivity, it) }.getOrNull()
                    }
                }
                if (pushTarget.value !== pending) return@LaunchedEffect
                val kind = pending.getStringExtra("pushKind")
                val completion = pending.data?.takeIf {
                    it.scheme == "codex-mobile-push" && it.host == "event" && (kind == null || kind == "completed")
                }
                    ?.let { completionPushEventForTap(profile, it.pathSegments, record?.seen.orEmpty()) }
                    ?.let { eventId ->
                        PushPredictionTap(eventId, pending.getStringExtra("pushAccountEpoch"),
                            pending.getLongExtra("pushExpiresAt", 0).takeIf { it > 0 })
                    }
                withContext(Dispatchers.Main.immediate) {
                    if (pushTarget.value !== pending) return@withContext
                    // The previous chat may still own the editor focus after opening the notification shade.
                    if (completion != null && record?.enabled == true) focusManager.clearFocus()
                    if ((profile == null || record?.enabled == true) && !vm.controller.openPushTarget(
                            pending.getStringExtra("pushServer"), pending.getStringExtra("pushDevice"),
                            pending.getStringExtra("pushThread"), profile, completion)) return@withContext
                    pending.removeExtra("pushServer"); pending.removeExtra("pushDevice"); pending.removeExtra("pushThread")
                    pending.removeExtra("pushProfile"); pending.removeExtra("pushKind"); pending.removeExtra("pushAccountEpoch"); pending.removeExtra("pushExpiresAt")
                    pushTarget.compareAndSet(pending, null)
                }
            }
            CompositionLocalProvider(LocalMobileExecution provides graph.execution, LocalAppUpdater provides appUpdater) {
            ChatTheme(state.theme) {
                val dark = isChatDark(state.theme)
                val background = MaterialTheme.colorScheme.background.toArgb()
                DisposableEffect(dark, background) {
                    // Transparent system bars can expose the window between content relayouts.
                    window.setBackgroundDrawable(android.graphics.drawable.ColorDrawable(background))
                    // App appearance can differ from the phone's system theme.
                    // Explicit styles also avoid a system-theme scrim over three-button navigation.
                    val style = if (dark) SystemBarStyle.dark(android.graphics.Color.TRANSPARENT)
                        else SystemBarStyle.light(android.graphics.Color.TRANSPARENT, android.graphics.Color.TRANSPARENT)
                    enableEdgeToEdge(statusBarStyle = style, navigationBarStyle = style)
                    WindowCompat.getInsetsController(window, window.decorView).apply { isAppearanceLightStatusBars = !dark; isAppearanceLightNavigationBars = !dark }
                    onDispose { }
                }
                LaunchedEffect(state.ready, state.catalog) { if (state.ready && (state.session == null || state.catalog != null)) reportFullyDrawn() }
                ProvideMessageMediaDownload(vm.controller.messageMediaUiActions) { MobileScreen(state, vm.controller) }
            }
            }
        }
    }
}
