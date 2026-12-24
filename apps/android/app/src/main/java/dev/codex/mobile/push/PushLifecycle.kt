package dev.codex.mobile

import android.os.Bundle
import kotlinx.serialization.Serializable

private const val MAX_RETIRED_PUSH_EVENTS = 256
private const val MAX_VIEWED_COMPLETIONS = 256
private const val MAX_QUESTION_OBSERVATIONS = 16

private fun pushLifecycleKey(vararg parts: String) = sha256(parts.joinToString("") { "${it.length}:$it" }.encodeToByteArray())
private fun retiredEventKey(threadId: String, eventId: String) = pushLifecycleKey("event", threadId, eventId)
private fun terminalTurnKey(threadId: String, turnId: String) = pushLifecycleKey("terminal", threadId, turnId)
private fun answeredQuestionKey(threadId: String, turnId: String, questionId: String) =
    pushLifecycleKey("question", threadId, turnId, questionId)

/** Only identities and current-question membership, inside the existing encrypted Push store. */
@Serializable internal data class PushQuestionObservation(val threadId: String, val observedAt: Long, val pending: List<String>)
@Serializable internal data class PushViewedCompletion(val threadId: String, val eventId: String)

@Serializable internal data class PushLifecycleState(
    val accountEpoch: String? = null,
    val viewedCompletions: List<PushViewedCompletion> = emptyList(),
    val retired: List<String> = emptyList(),
    val dismissed: List<String> = emptyList(),
    val questions: List<PushQuestionObservation> = emptyList(),
) {
    fun forAccount(epoch: String) = if (accountEpoch == epoch) this else PushLifecycleState(accountEpoch = epoch)

    private fun retire(keys: List<String>) = copy(retired = (retired.filterNot { it in keys } + keys.distinct()).takeLast(MAX_RETIRED_PUSH_EVENTS))

    fun dismiss(threadId: String, eventId: String): PushLifecycleState {
        val key = retiredEventKey(threadId, eventId)
        return copy(dismissed = (dismissed.filterNot { it == key } + key).takeLast(MAX_RETIRED_PUSH_EVENTS))
    }

    fun messageAccepted(threadId: String, completedTurnIds: List<String>): PushLifecycleState {
        val completions = completedTurnIds.map { PushViewedCompletion(threadId, completionPushEventId(threadId, it)) }.distinct()
        return copy(viewedCompletions = (viewedCompletions.filterNot { it in completions } + completions).takeLast(MAX_VIEWED_COMPLETIONS))
    }

    fun historyViewed(page: HistoryPage): PushLifecycleState {
        val completed = page.turns.filter { it.status == "completed" }.map { it.id }
        val terminal = page.turns.filter { it.status in setOf("completed", "failed", "interrupted", "cancelled", "canceled") }
        return messageAccepted(page.threadId, completed).retire(terminal.map { terminalTurnKey(page.threadId, it.id) })
    }

    fun questionAnswered(threadId: String, questionId: String, turnId: String) =
        retire(listOf(answeredQuestionKey(threadId, turnId, questionId)))

    fun questionsObserved(page: QuestionPage): PushLifecycleState {
        val answered = page.questions.filter { it.answer != null }
        val next = retire(answered.map { answeredQuestionKey(page.threadId, it.turnId, it.id) })
        // A pending native marker can mean the server has not obtained the
        // actual requests yet; such a page and partial/unavailable pages
        // cannot prove an input is no longer pending.
        if (page.truncated || page.unavailableReason != null || page.pendingNativeTurnId != null ||
            page.pendingNativeApproval || page.observedAt <= 0 || page.questions.size > 12) return next
        val previous = questions.firstOrNull { it.threadId == page.threadId }
        if (previous != null && previous.observedAt >= page.observedAt) return next
        val pending = page.questions.filter { it.answer == null }.map { answeredQuestionKey(page.threadId, it.turnId, it.id) }
        return next.copy(questions = (questions.filterNot { it.threadId == page.threadId } +
            PushQuestionObservation(page.threadId, page.observedAt, pending)).takeLast(MAX_QUESTION_OBSERVATIONS))
    }

    fun isRetired(notice: PushNoticeIdentity): Boolean {
        if (accountEpoch == null || accountEpoch != notice.accountEpoch || notice.kind !in setOf("completed", "input")) return false
        if (retiredEventKey(notice.threadId, notice.eventId) in dismissed) return true
        if (notice.kind == "completed") return viewedCompletions.any { completion ->
            completion.threadId == notice.threadId && (completion.eventId == notice.eventId ||
                notice.turnId?.let { completionPushEventId(notice.threadId, it) == completion.eventId } == true)
        }
        if (notice.turnId?.let { terminalTurnKey(notice.threadId, it) in retired } == true) return true
        val question = if (notice.turnId != null && notice.questionId != null)
            answeredQuestionKey(notice.threadId, notice.turnId, notice.questionId) else null
        if (question != null && question in retired) return true
        // Compare timestamps from the same Bridge clock. Absence from a page
        // preceding the event cannot establish that the event is obsolete.
        val snapshot = questions.firstOrNull { it.threadId == notice.threadId } ?: return false
        if (notice.occurredAt == null || notice.occurredAt >= snapshot.observedAt) return false
        return if (question == null) snapshot.pending.isEmpty() else question !in snapshot.pending
    }
}

/** These extras identify only our own chat notifications, across process restarts. */
internal data class PushNoticeIdentity(val accountEpoch: String, val threadId: String, val eventId: String,
    val kind: String, val turnId: String?, val questionId: String?, val occurredAt: Long?) {
    fun writeTo(bundle: Bundle) {
        bundle.putString("pushAccountEpoch", accountEpoch)
        bundle.putString("pushThread", threadId)
        bundle.putString("pushEvent", eventId)
        bundle.putString("pushKind", kind)
        bundle.putString("pushTurn", turnId)
        bundle.putString("pushQuestion", questionId)
        occurredAt?.let { bundle.putLong("pushOccurredAt", it) }
    }

    companion object {
        fun readFrom(bundle: Bundle): PushNoticeIdentity? {
            val epoch = bundle.getString("pushAccountEpoch") ?: return null
            val thread = bundle.getString("pushThread") ?: return null
            val event = bundle.getString("pushEvent") ?: return null
            val kind = bundle.getString("pushKind") ?: return null
            if (kind !in setOf("completed", "input")) return null
            return PushNoticeIdentity(epoch, thread, event, kind, bundle.getString("pushTurn"),
                bundle.getString("pushQuestion"), bundle.getLong("pushOccurredAt").takeIf { bundle.containsKey("pushOccurredAt") })
        }
    }
}

internal fun PushPayload.noticeIdentity(epoch: String?): PushNoticeIdentity? {
    if (kind !in setOf("completed", "input") || threadId == null || epoch == null) return null
    return PushNoticeIdentity(epoch, threadId, eventId, kind, turnId, questionId, occurredAt)
}
