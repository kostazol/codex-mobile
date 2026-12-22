package dev.codex.mobile

import android.annotation.SuppressLint
import android.content.Context
import android.graphics.Color
import android.os.Build
import android.view.View
import android.view.ViewGroup
import android.webkit.RenderProcessGoneDetail
import android.webkit.WebResourceError
import android.webkit.WebResourceRequest
import android.webkit.WebResourceResponse
import android.webkit.WebSettings
import android.webkit.WebView
import android.webkit.WebViewClient
import android.widget.FrameLayout
import androidx.compose.foundation.layout.Box
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.key
import androidx.compose.runtime.produceState
import androidx.compose.runtime.rememberUpdatedState
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalConfiguration
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.viewinterop.AndroidView
import java.io.ByteArrayInputStream
import kotlinx.coroutines.withContext

@Composable
internal fun VisualizationWebView(
    bytes: ByteArray,
    darkTheme: Boolean,
    modifier: Modifier = Modifier,
    onRenderFailure: () -> Unit = {},
) {
    val context = LocalContext.current.applicationContext
    val language = if (LocalConfiguration.current.locales[0]?.language == "ru") "ru" else "en"
    val computation = LocalMobileExecution.current.computation
    key(bytes, darkTheme, language) {
        val reportFailure by rememberUpdatedState(onRenderFailure)
        val prepared by produceState<Result<String>?>(null, context, computation) {
            value = withContext(computation) {
                runCatching { visualizationDocument(context, bytes.toString(Charsets.UTF_8), darkTheme, language) }
            }
        }
        LaunchedEffect(prepared) {
            if (prepared?.isFailure == true) reportFailure()
        }
        val document = prepared?.getOrNull()
        if (document == null) {
            if (prepared == null) Box(modifier, contentAlignment = Alignment.Center) { CircularProgressIndicator() }
        } else {
            AndroidView(
                factory = { hostContext ->
                    FrameLayout(hostContext).also { container ->
                        try {
                            val view = WebView(hostContext)
                            container.addView(view, FrameLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.MATCH_PARENT))
                            configureVisualization(view, darkTheme) { reportFailure() }
                            view.loadDataWithBaseURL("https://visualization.invalid/", document, "text/html", "UTF-8", null)
                        } catch (_: RuntimeException) {
                            releaseVisualization(container)
                            container.post { reportFailure() }
                        }
                    }
                },
                modifier = modifier,
                onReset = null,
                onRelease = ::releaseVisualization,
            )
        }
    }
}

private fun releaseVisualization(container: FrameLayout) {
    val view = container.getChildAt(0) as? WebView ?: return
    container.removeView(view)
    view.stopLoading()
    view.destroy()
}

@SuppressLint("SetJavaScriptEnabled")
@Suppress("DEPRECATION")
private fun configureVisualization(view: WebView, darkTheme: Boolean, onRenderFailure: () -> Unit) {
    view.setBackgroundColor(if (darkTheme) Color.BLACK else Color.WHITE)
    view.isSaveEnabled = false
    view.importantForAutofill = View.IMPORTANT_FOR_AUTOFILL_NO_EXCLUDE_DESCENDANTS
    if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.R) {
        view.importantForContentCapture = View.IMPORTANT_FOR_CONTENT_CAPTURE_NO_EXCLUDE_DESCENDANTS
    }
    with(view.settings) {
        // JS is used only inside the opaque sandbox with the offline CSP below.
        javaScriptEnabled = true
        javaScriptCanOpenWindowsAutomatically = false
        setSupportMultipleWindows(false)
        allowFileAccess = false
        allowContentAccess = false
        allowFileAccessFromFileURLs = false
        allowUniversalAccessFromFileURLs = false
        blockNetworkLoads = true
        blockNetworkImage = true
        domStorageEnabled = false
        setGeolocationEnabled(false)
        cacheMode = WebSettings.LOAD_NO_CACHE
        mixedContentMode = WebSettings.MIXED_CONTENT_NEVER_ALLOW
        mediaPlaybackRequiresUserGesture = true
        disabledActionModeMenuItems = WebSettings.MENU_ITEM_WEB_SEARCH or WebSettings.MENU_ITEM_SHARE or WebSettings.MENU_ITEM_PROCESS_TEXT
    }
    view.setDownloadListener { _, _, _, _, _ -> }
    view.webViewClient = object : WebViewClient() {
        override fun shouldOverrideUrlLoading(view: WebView, request: WebResourceRequest): Boolean =
            request.isForMainFrame || request.url.toString() != "about:srcdoc"

        override fun shouldInterceptRequest(view: WebView, request: WebResourceRequest): WebResourceResponse? {
            // Embedded data resources are permitted by the document CSP without any native URL fetch.
            if (request.url.scheme == "data" || request.url.toString() == "about:srcdoc") return null
            return WebResourceResponse("text/plain", "UTF-8", 403, "Forbidden", emptyMap(), ByteArrayInputStream(byteArrayOf()))
        }

        override fun onReceivedError(view: WebView, request: WebResourceRequest, error: WebResourceError) {
            if (request.isForMainFrame) onRenderFailure()
        }

        override fun onReceivedHttpError(view: WebView, request: WebResourceRequest, response: WebResourceResponse) {
            if (request.isForMainFrame) onRenderFailure()
        }

        override fun onRenderProcessGone(view: WebView, detail: RenderProcessGoneDetail): Boolean {
            (view.parent as? ViewGroup)?.removeView(view)
            view.destroy()
            onRenderFailure()
            return true
        }
    }
}

private const val VisualizationPolicy = "default-src 'none'; script-src 'unsafe-inline'; style-src 'unsafe-inline'; " +
    "img-src data: blob:; font-src data:; media-src data: blob:; connect-src 'none'; frame-src 'none'; worker-src 'none'; " +
    "object-src 'none'; form-action 'none'; base-uri 'none'; webrtc 'block'"

private fun visualizationDocument(context: Context, html: String, darkTheme: Boolean, language: String): String {
    require(html.length in 1..MAX_MESSAGE_MEDIA_BYTES && html.isNotBlank())
    val css = context.assets.open("visualization/runtime.css").bufferedReader().use { it.readText() }
    val runtime = context.assets.open("visualization/runtime.js").bufferedReader().use { it.readText() }
    val theme = if (darkTheme) "dark" else "light"
    val background = if (darkTheme) "#000" else "#fff"
    val policyTag = """<meta http-equiv="Content-Security-Policy" content="$VisualizationPolicy">"""
    val childBegin = """
        <!doctype html>
        <html lang="$language" class="viz-theme-$theme"><head><meta charset="UTF-8">$policyTag
        <meta name="referrer" content="no-referrer">
        <meta http-equiv="x-dns-prefetch-control" content="off">
        <meta name="viewport" content="width=device-width, initial-scale=1">
        <style>$css</style>
        <script>
        // Older providers may not enforce the WebRTC CSP directive in this document.
        Object.defineProperty(window, 'RTCPeerConnection', {value: undefined, configurable: false});
        Object.defineProperty(window, 'webkitRTCPeerConnection', {value: undefined, configurable: false});
        </script>
        <script>$runtime</script>
        </head><body>
    """.trimIndent()

    // Escape the complete child document as a single attribute. Assistant markup never becomes part of the outer DOM.
    return buildString(html.length + childBegin.length + 1024) {
        append("""
            <!doctype html><html lang="$language"><head><meta charset="UTF-8">$policyTag
            <meta name="referrer" content="no-referrer">
            <meta name="viewport" content="width=device-width, initial-scale=1">
            <style>html,body{margin:0;width:100%;height:100%;overflow:hidden;background:$background;color-scheme:$theme}iframe{display:block;border:0;width:100%;height:100%}</style>
            </head><body><iframe sandbox="allow-scripts" referrerpolicy="no-referrer"
            allow="camera 'none'; microphone 'none'; geolocation 'none'; clipboard-read 'none'; clipboard-write 'none'; payment 'none'" srcdoc="
        """.trimIndent().trimEnd())
        appendVisualizationAttribute(childBegin)
        appendVisualizationAttribute(html)
        append("&lt;/body&gt;&lt;/html&gt;")
        append("\"></iframe></body></html>")
    }
}

private fun StringBuilder.appendVisualizationAttribute(value: String) {
    for (character in value) {
        when (character) {
            '&' -> append("&amp;")
            '"' -> append("&quot;")
            '<' -> append("&lt;")
            '>' -> append("&gt;")
            else -> append(character)
        }
    }
}
