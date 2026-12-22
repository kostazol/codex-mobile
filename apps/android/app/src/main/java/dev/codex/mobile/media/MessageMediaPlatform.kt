package dev.codex.mobile

import android.content.ClipData
import android.content.Context
import android.content.Intent
import android.graphics.Bitmap
import android.graphics.ImageDecoder
import android.net.Uri
import android.os.Handler
import android.os.Looper
import androidx.core.content.FileProvider
import kotlinx.coroutines.CoroutineDispatcher
import kotlinx.coroutines.withContext
import java.io.File
import java.nio.ByteBuffer
import java.util.UUID

internal fun decodeMessageImage(bytes: ByteArray): Bitmap {
    require(bytes.size <= MAX_MESSAGE_MEDIA_BYTES)
    return ImageDecoder.decodeBitmap(ImageDecoder.createSource(ByteBuffer.wrap(bytes))) { decoder, info, _ ->
        val width = info.size.width; val height = info.size.height
        require(width in 1..16384 && height in 1..16384 && width.toLong() * height <= 64L * 1024 * 1024) { "The image dimensions exceed the preview limit." }
        val scale = minOf(1f, 1024f / maxOf(width, height))
        decoder.setTargetSize(maxOf(1, (width * scale).toInt()), maxOf(1, (height * scale).toInt()))
        decoder.allocator = ImageDecoder.ALLOCATOR_SOFTWARE
    }
}

/** One explicit, short-lived export. Inline media is never written here. */
internal object MessageFileExport {
    private const val TTL_MS = 5 * 60 * 1000L
    private var initialized = false
    private var identity: String? = null
    private var uri: Uri? = null
    private var handedOff = false
    private var generation = 0
    private val handler = Handler(Looper.getMainLooper())
    private fun directory(context: Context) = File(context.cacheDir, "message-exports")
    @Synchronized fun initialize(context: Context) {
        if (!initialized) { clear(context); initialized = true }
    }
    @Synchronized fun account(context: Context, value: String?) {
        initialize(context)
        if (identity != value) { clear(context); identity = value }
    }
    @Synchronized fun stopped() { if (uri != null) handedOff = true }
    @Synchronized fun returned(context: Context) { if (handedOff) clear(context) }
    @Synchronized fun clear(context: Context) {
        generation++
        uri?.let { context.revokeUriPermission(it, Intent.FLAG_GRANT_READ_URI_PERMISSION) }
        uri = null; handedOff = false
        val root = directory(context).canonicalFile
        root.listFiles()?.forEach { entry ->
            val files = if (entry.isDirectory) entry.listFiles().orEmpty().toList() else listOf(entry)
            files.forEach { file ->
                if (file.isFile && file.canonicalPath.startsWith(root.path + File.separator)) {
                    runCatching { context.revokeUriPermission(FileProvider.getUriForFile(context, "${context.packageName}.messageattachments", file), Intent.FLAG_GRANT_READ_URI_PERMISSION) }
                    file.delete()
                }
            }
            if (entry.isDirectory) entry.delete()
        }
    }
    suspend fun intent(context: Context, name: String, body: MessageMediaBody, ioDispatcher: CoroutineDispatcher = MobileExecution().io): Intent = withContext(ioDispatcher) {
        require(body.bytes.size <= MAX_MESSAGE_FILE_PREVIEW_BYTES)
        val app = context.applicationContext
        val (next, expiryGeneration) = synchronized(this@MessageFileExport) {
            clear(app)
            val safeName = name.filter { !it.isISOControl() && it !in "/\\:" }.trim().trim('.').take(160).ifBlank { "attachment" }
            val dir = File(directory(app), UUID.randomUUID().toString()).apply { mkdirs() }
            val file = File(dir, safeName)
            require(file.canonicalFile.parentFile == dir.canonicalFile)
            file.outputStream().use { it.write(body.bytes) }
            FileProvider.getUriForFile(app, "${app.packageName}.messageattachments", file).also { uri = it } to generation
        }
        handler.postDelayed({ synchronized(this@MessageFileExport) { if (generation == expiryGeneration) clear(app) } }, TTL_MS)
        Intent(Intent.ACTION_VIEW).setDataAndType(next, messageImageMime(body.bytes) ?: body.mimeType ?: "application/octet-stream")
            .addFlags(Intent.FLAG_GRANT_READ_URI_PERMISSION).apply { clipData = ClipData.newRawUri("Attachment", next) }
    }
}
