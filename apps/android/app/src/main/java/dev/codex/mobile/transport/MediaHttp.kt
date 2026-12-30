package dev.codex.mobile

import java.io.ByteArrayOutputStream
import java.io.OutputStream
import java.net.URLDecoder
import kotlinx.coroutines.withContext
import okhttp3.HttpUrl.Companion.toHttpUrl
import okhttp3.Request
import okhttp3.Response

private fun BridgeTransport.mediaRequest(token: String, id: String, turnId: String, itemId: String, attachmentId: String,
    action: String): Request.Builder {
    threadRoute(id)
    require(turnId.matches(Regex("[a-zA-Z0-9_-]{1,128}")))
    require(itemId.isNotBlank() && itemId.length <= 512 && itemId.none(Char::isISOControl))
    require(attachmentId.matches(Regex("[a-zA-Z0-9_-]{1,64}")))
    val url = base.toHttpUrl().newBuilder().addPathSegment("v1").addPathSegment("threads").addPathSegment(id)
        .addPathSegment("turns").addPathSegment(turnId).addPathSegment("items").addPathSegment(itemId)
        .addPathSegment("attachments").addPathSegment(attachmentId).addPathSegment(action)
    return Request.Builder().url(url.build()).header("Authorization", "Bearer $token")
}

internal suspend fun BridgeTransport.messageMedia(token: String, id: String, turnId: String, attachment: MessageAttachment,
    requireActive: () -> Unit): MessageMediaState {
    requireActive()
    val metadata = messageDownloadMetadata(token, id, turnId, attachment.itemId, attachment.id)
    requireActive()
    if (metadata.sizeBytes > attachment.previewByteLimit()) return MessageMediaState(downloadRequired = metadata)
    val size = metadata.sizeBytes.toInt()
    // Transfer directly into the retained buffer after the shared download
    // reader validates the headers against the bounded metadata.
    val destination = object : ByteArrayOutputStream(size) {
        fun bytes(): ByteArray {
            check(count == size)
            return buf
        }
    }
    val budget = if (size > MAX_MESSAGE_MEDIA_BYTES) HttpBudget.Download else HttpBudget.Default
    transferMessageDownload(budget, token, id, turnId, attachment.itemId, attachment.id, metadata, requireActive) { destination }
    requireActive()
    val bytes = destination.bytes()
    val mime = withContext(computationDispatcher) { previewMediaMime(attachment, metadata.name, bytes) }
    return MessageMediaState(body = MessageMediaBody(bytes, mime))
}

internal suspend fun BridgeTransport.messageDownloadMetadata(token: String, id: String, turnId: String, itemId: String,
    attachmentId: String): AttachmentDownloadMetadata {
    val request = mediaRequest(token, id, turnId, itemId, attachmentId, "metadata").build()
    return exchange(request, HttpBudget.Default) { response ->
        response.requireDownloadSuccess()
        val body = response.boundedText(4096, "The attachment metadata response was too large.")
        val metadata = runCatching { WireJson.decodeFromString<AttachmentDownloadMetadata>(body) }.getOrNull()
        if (metadata == null || !validDownloadName(metadata.name) || metadata.sizeBytes < 0)
            throw ApiFailure(502, "The PC returned invalid attachment metadata.")
        metadata
    }
}

internal suspend fun BridgeTransport.systemMessageDownload(token: String, id: String, turnId: String, itemId: String,
    attachmentId: String): SystemMessageDownloadRequest {
    val request = mediaRequest(token, id, turnId, itemId, attachmentId, "download-ticket").build()
    return exchange(request, HttpBudget.Default) { response ->
        response.requireDownloadSuccess()
        val text = response.boundedText(4096, "The attachment metadata response was too large.")
        val reply = runCatching { WireJson.decodeFromString<SystemDownloadTicket>(text) }.getOrNull()
        if (reply == null || !validDownloadName(reply.name) || reply.sizeBytes < 0 ||
            !reply.ticket.matches(Regex("[a-zA-Z0-9_-]{32,128}"))) {
            throw ApiFailure(502, "The PC returned an invalid download ticket.")
        }
        val url = mediaRequest(token, id, turnId, itemId, attachmentId, "system-download").build().url.toString()
        SystemMessageDownloadRequest(url, reply.ticket, AttachmentDownloadMetadata(reply.name, reply.sizeBytes))
    }
}

@kotlinx.serialization.Serializable
private class SystemDownloadTicket(val name: String, val sizeBytes: Long, val ticket: String)

internal suspend fun BridgeTransport.saveMessageDownload(token: String, id: String, turnId: String, itemId: String, attachmentId: String,
    metadata: AttachmentDownloadMetadata, requireActive: () -> Unit, openOutput: () -> OutputStream) =
    transferMessageDownload(HttpBudget.Download, token, id, turnId, itemId, attachmentId, metadata, requireActive, openOutput)

private suspend fun BridgeTransport.transferMessageDownload(budget: HttpBudget, token: String, id: String, turnId: String,
    itemId: String, attachmentId: String,
    metadata: AttachmentDownloadMetadata, requireActive: () -> Unit, openOutput: () -> OutputStream) {
    val request = mediaRequest(token, id, turnId, itemId, attachmentId, "download")
        .header("Accept-Encoding", "identity").build()
    exchange(request, budget) { response ->
        requireActive()
        response.requireDownloadSuccess()
        if (downloadHeaderName(response) != metadata.name || downloadHeaderSize(response) != metadata.sizeBytes) throw downloadChanged()
        val body = response.body ?: throw downloadChanged()
        val input = body.source()
        requireActive()
        openOutput().use { output ->
            val buffer = ByteArray(64 * 1024)
            var copied = 0L
            while (true) {
                requireActive()
                val count = input.read(buffer)
                if (count < 0) break
                if (count > metadata.sizeBytes - copied) throw downloadChanged()
                requireActive()
                output.write(buffer, 0, count)
                copied += count
            }
            if (copied != metadata.sizeBytes) throw ApiFailure(502, "The attachment transfer ended early.")
            requireActive()
        }
    }
}

private fun Response.requireDownloadSuccess() {
    if (code != 200) throw failure(boundedText(16 * 1024), "Attachment download failed ($code).")
}

private fun downloadHeaderSize(response: Response): Long? {
    if (response.header("Transfer-Encoding") != null ||
        response.headers("Content-Encoding").any { !it.equals("identity", ignoreCase = true) }) return null
    return response.headers("Content-Length").singleOrNull()?.toLongOrNull()
        ?.takeIf { it >= 0 && it == response.body?.contentLength() }
}

private fun downloadHeaderName(response: Response): String? {
    val encoded = response.headers("Content-Disposition").singleOrNull()
        ?.substringAfter("; filename*=UTF-8''", "")?.takeIf { it.length in 1..1920 } ?: return null
    return runCatching { URLDecoder.decode(encoded.replace("+", "%2B"), "UTF-8") }.getOrNull()?.takeIf(::validDownloadName)
}

private fun validDownloadName(name: String) = name.isNotBlank() && name.length <= MAX_ATTACHMENT_NAME_LENGTH &&
    name.none { it.isISOControl() || it == '/' || it == '\\' }
