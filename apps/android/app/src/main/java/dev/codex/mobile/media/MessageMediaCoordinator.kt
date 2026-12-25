package dev.codex.mobile

import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.CoroutineStart
import kotlinx.coroutines.Job
import kotlinx.coroutines.coroutineScope
import kotlinx.coroutines.currentCoroutineContext
import kotlinx.coroutines.ensureActive
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.joinAll
import kotlinx.coroutines.launch
import java.io.OutputStream
import java.util.concurrent.atomic.AtomicBoolean

internal data class MessageMediaContext(val threadId: String?, val visible: Boolean, val supported: Boolean)
internal data class MessageMediaView(val entries: Map<MessageMediaTarget, MessageMediaState> = emptyMap(), val preview: MessageMediaTarget? = null, val active: Boolean = false)

/** Volatile bytes, preview pinning and pending reads belong to one reading owner. */
internal class MessageMediaCoordinator(
    private val sessions: AuthorizedSession,
    private val scope: CoroutineScope,
    private val context: () -> MessageMediaContext,
    private val attachment: (MessageMediaTarget) -> MessageAttachment?,
    private val revoked: suspend (String?) -> Unit,
    private val changed: (MessageMediaView) -> Unit
) {
    private class Owner {
        val jobs = mutableMapOf<MessageMediaTarget, Job>()
        val pending = linkedMapOf<MessageMediaTarget, MessageAttachment>()
        val downloads = mutableSetOf<Job>()
    }
    @Volatile private var owner = Owner()
    private val mutable = MutableStateFlow(MessageMediaView())
    val state = mutable.asStateFlow()
    private var view: MessageMediaView
        get() = mutable.value
        set(value) { mutable.value = value; changed(value) }

    fun activate() { view = view.copy(active = true) }
    fun clear(except: Job? = null) {
        val prior = owner; owner = Owner()
        (prior.jobs.values + prior.downloads).filter { it != except }.forEach { it.cancel() }
        view = MessageMediaView()
    }
    suspend fun awaitCurrentReads() { owner.jobs.values.toList().joinAll() }
    suspend fun downloadMetadata(target: MessageMediaTarget): AttachmentDownloadMetadata =
        download(target) { _, token ->
            val source = attachment(target)?.takeIf { it.canOpen }
                ?: throw ApiFailure(404, "This original attachment is unavailable.")
            val metadata = messageDownloadMetadata(token, target.threadId, target.turnId, source.itemId, source.id)
            requireDownloadSource(target, source.itemId)
            metadata.copy(sourceItemId = source.itemId, target = target)
        }

    suspend fun systemDownload(target: MessageMediaTarget, sourceItemId: String,
        metadata: AttachmentDownloadMetadata?): SystemMessageDownloadRequest = download(target) { requireActive, token ->
        if (metadata != null && (metadata.target != target || metadata.sourceItemId != sourceItemId)) throw downloadChanged()
        requireDownloadSource(target, sourceItemId)
        val request = systemMessageDownload(token, target.threadId, target.turnId, sourceItemId, target.attachmentId)
        requireActive()
        requireDownloadSource(target, sourceItemId)
        if (metadata != null && (metadata.name != request.metadata.name || metadata.sizeBytes != request.metadata.sizeBytes))
            throw downloadChanged()
        request
    }

    suspend fun saveDownload(target: MessageMediaTarget, metadata: AttachmentDownloadMetadata, openOutput: () -> OutputStream) {
        val sourceItemId = metadata.sourceItemId?.takeIf { metadata.target == target } ?: throw downloadChanged()
        val opened = AtomicBoolean(false)
        download(target) { requireActive, token ->
            requireDownloadSource(target, sourceItemId)
            try {
                saveMessageDownload(token, target.threadId, target.turnId, sourceItemId, target.attachmentId, metadata, requireActive) {
                    requireActive()
                    requireDownloadSource(target, sourceItemId)
                    check(opened.compareAndSet(false, true)) { "The download destination is already open." }
                    openOutput()
                }
            } catch (error: ApiFailure) {
                // Refresh can replay only an HTTP rejection that preceded all destination I/O.
                if (opened.get() && error.status == 401) throw ApiFailure(502, "The attachment transfer was interrupted.")
                throw error
            }
        }
    }

    private fun requireDownloadSource(target: MessageMediaTarget, sourceItemId: String) {
        // The picker can evict old timeline pages. The PC still resolves the
        // exact previously confirmed source; a known replacement is rejected.
        val loaded = attachment(target) ?: return
        if (!loaded.canOpen || loaded.itemId != sourceItemId) throw downloadChanged()
    }

    private suspend fun <T> download(target: MessageMediaTarget,
        operation: suspend MobileApi.(() -> Unit, String) -> T): T = coroutineScope {
        val requestOwner = owner
        val job = requireNotNull(currentCoroutineContext()[Job])
        fun requireActive() {
            job.ensureActive()
            if (requestOwner !== owner) throw CancellationException("Attachment selection changed.")
        }
        val current = context()
        if (!current.visible || current.threadId != target.threadId) throw CancellationException("Attachment selection changed.")
        if (!current.supported) throw ApiFailure(501, "Attachment downloads are unavailable.")
        requestOwner.downloads.add(job)
        try {
            val result = sessions.authorized { token ->
                requireActive()
                operation(::requireActive, token)
            }
            requireActive()
            result
        } catch (error: ApiFailure) {
            requireActive()
            if (error.status == 401) revoked(error.message)
            throw error
        } finally {
            requestOwner.downloads.remove(job)
        }
    }

    private fun selected(target: MessageMediaTarget) = context().visible && context().threadId == target.threadId && attachment(target) != null
    fun request(turnId: String, messageId: String, attachmentId: String) {
        val reading = context(); val id = reading.threadId ?: return
        if (!reading.visible) return
        val target = MessageMediaTarget(id, turnId, messageId, attachmentId)
        val source = attachment(target) ?: return
        if (view.entries[target] != null) return
        val unavailable = when {
            !reading.supported -> "Update the PC backend to open message attachments."
            !source.canOpen -> source.unavailableReason ?: "This original attachment is unavailable."
            owner.pending.size >= 8 -> "Too many previews are loading. Try this attachment again shortly."
            else -> null
        }
        update(target, MessageMediaState(busy = unavailable == null, error = unavailable))
        if (unavailable != null) return
        owner.pending[target] = source
        startPending()
    }
    private fun startPending() {
        val requestOwner = owner
        while (requestOwner === owner && context().visible && requestOwner.jobs.size < 2 && requestOwner.pending.isNotEmpty()) {
            val (target, source) = requestOwner.pending.entries.firstOrNull { it.key !in requestOwner.jobs }?.let { it.key to it.value } ?: break
            requestOwner.pending.remove(target)
            val job = scope.launch(start = CoroutineStart.LAZY) {
                try {
                    val readJob = requireNotNull(currentCoroutineContext()[Job])
                    fun requireActive() {
                        readJob.ensureActive()
                        if (requestOwner !== owner || !selected(target) || attachment(target)?.itemId != source.itemId)
                            throw CancellationException("Attachment selection changed.")
                    }
                    val result = sessions.authorized {
                        messageMedia(it, target.threadId, target.turnId, source, ::requireActive)
                    }
                    requireActive()
                    val bodyBytes = result.body?.bytes?.size ?: 0
                    val limit = source.previewByteLimit()
                    val limitError = "This attachment exceeds the ${limit / (1024 * 1024)} MiB preview limit."
                    if (bodyBytes > limit) throw ApiFailure(413, limitError)
                    if (target != view.preview && bodyBytes > MAX_MESSAGE_MEDIA_CACHE_BYTES) {
                        // The file finished after its explicit preview was closed or replaced.
                        view = view.copy(entries = view.entries - target)
                        return@launch
                    }
                    val details = result.downloadRequired?.copy(sourceItemId = source.itemId, target = target)
                    val retained = LinkedHashMap(view.entries)
                    retained.remove(target)
                    retained[target] = if (details == null) result else MessageMediaState(
                        error = limitError, downloadRequired = details,
                    )
                    var bytes = retained.values.sumOf { it.body?.bytes?.size ?: 0 }
                    val pinnedBytes = view.preview?.let { retained[it]?.body?.bytes?.size } ?: 0
                    val budget = maxOf(MAX_MESSAGE_MEDIA_CACHE_BYTES, pinnedBytes)
                    for (key in retained.keys.toList()) {
                        if (bytes <= budget) break
                        if (key == view.preview) continue
                        val size = retained[key]?.body?.bytes?.size ?: continue
                        bytes -= size
                        retained[key] = MessageMediaState(error = "Preview cleared to keep memory bounded. Load it again.")
                    }
                    while (retained.size > 24) {
                        val key = retained.keys.firstOrNull { it != view.preview && it !in requestOwner.jobs && it !in requestOwner.pending } ?: break
                        retained.remove(key)
                    }
                    view = view.copy(entries = retained)
                } catch (error: Exception) {
                    if (error is CancellationException) throw error
                    if (requestOwner !== owner || requestOwner.jobs[target]?.isActive != true) return@launch
                    if (error is ApiFailure && error.status == 401) { revoked(error.message); return@launch }
                    if (!selected(target)) return@launch
                    update(target, MessageMediaState(error = error.message ?: "The attachment could not be loaded."))
                } finally {
                    if (requestOwner.jobs[target] == kotlin.coroutines.coroutineContext[Job]) {
                        requestOwner.jobs.remove(target)
                        if (requestOwner === owner) {
                            if (target !in requestOwner.pending && view.entries[target]?.busy == true)
                                view = view.copy(entries = view.entries - target)
                            startPending()
                        }
                    }
                }
            }
            requestOwner.jobs[target] = job; job.start()
        }
    }
    private fun update(target: MessageMediaTarget, value: MessageMediaState) {
        val entries = LinkedHashMap(view.entries)
        entries.remove(target); entries[target] = value
        while (entries.size > 24) {
            val oldest = entries.keys.firstOrNull { it != target && it != view.preview && it !in owner.jobs && it !in owner.pending } ?: break
            entries.remove(oldest)
        }
        view = view.copy(entries = entries)
    }
    fun release(turnId: String, messageId: String, attachmentId: String) {
        val target = MessageMediaTarget(context().threadId ?: return, turnId, messageId, attachmentId)
        if (target == view.preview) return
        owner.pending.remove(target); owner.jobs[target]?.cancel()
        if (view.entries[target]?.busy == true) view = view.copy(entries = view.entries - target)
        startPending()
    }
    fun retry(turnId: String, messageId: String, attachmentId: String) {
        val target = MessageMediaTarget(context().threadId ?: return, turnId, messageId, attachmentId)
        if (view.entries[target]?.busy == true) return
        view = view.copy(entries = view.entries - target)
        request(turnId, messageId, attachmentId)
    }
    fun preview(turnId: String, messageId: String, attachmentId: String) {
        val target = MessageMediaTarget(context().threadId ?: return, turnId, messageId, attachmentId)
        if (!selected(target)) return
        selectPreview(target)
        request(turnId, messageId, attachmentId)
    }
    fun closePreview() { selectPreview(null) }

    private fun selectPreview(target: MessageMediaTarget?) {
        val prior = view.preview
        var entries = view.entries
        val abandonedRead = prior?.takeIf { it != target && entries[it]?.busy == true && attachment(it)?.kind == "file" }
        if (abandonedRead != null) {
            owner.pending.remove(abandonedRead)
            entries = entries - abandonedRead
        } else if (prior != null && prior != target && (entries[prior]?.body?.bytes?.size ?: 0) > MAX_MESSAGE_MEDIA_CACHE_BYTES) {
            entries = entries - prior
        }
        if (target != null && entries[target]?.downloadRequired != null) entries = entries - target
        view = view.copy(preview = target, entries = entries)
        if (abandonedRead != null) owner.jobs[abandonedRead]?.cancel()
    }
}
