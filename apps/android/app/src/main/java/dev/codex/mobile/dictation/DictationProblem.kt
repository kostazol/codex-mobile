package dev.codex.mobile

import java.io.IOException
import kotlinx.coroutines.CancellationException

/** Presentation metadata only: protocol values, diagnostic messages and retry policy stay unchanged. */
enum class DictationProblemKind {
    Permission, PermissionSettings, BackendRequired, RestartRecording, UnsupportedRate,
    MicrophoneUnavailable, InvalidFormat, MicrophoneStart, CaptureFailed, AudioRead,
    RecordingTooShort, RecordingDiscarded, InvalidAudioPart, StorageUnavailable, InvalidResponse,
    TranscriptTooLarge, NoSpeech, InsertionLimit, Busy, Authentication, Routing,
    Timeout, Cancelled, TranscriptionFailed, Connection,
    ServersUnverified, DictationServerConnection, ProviderSetup, ProviderChanged, ProviderKey,
    ProviderEndpoint, ProviderBusy, ProviderUnavailable
}
data class DictationProblem(val kind: DictationProblemKind, val argument: Int = 0, val answer: Boolean = false)

internal interface DictationProblemFailure { val problem: DictationProblem }
internal class DictationCaptureFailure(override val problem: DictationProblem, message: String) : IllegalStateException(message), DictationProblemFailure
internal class DictationValidationFailure(override val problem: DictationProblem, message: String) : IllegalArgumentException(message), DictationProblemFailure

internal inline fun dictationCaptureCheck(value: Boolean, kind: DictationProblemKind, argument: Int = 0, message: () -> String) {
    if (!value) throw DictationCaptureFailure(DictationProblem(kind, argument), message())
}
internal inline fun dictationValidationRequire(value: Boolean, kind: DictationProblemKind, message: () -> String) {
    if (!value) throw DictationValidationFailure(DictationProblem(kind), message())
}
internal fun captureProblem(error: Exception): DictationProblem {
    if (error is CancellationException) throw error
    return (error as? DictationProblemFailure)?.problem ?: DictationProblem(when (error) {
        is SecurityException -> DictationProblemKind.PermissionSettings
        is IOException -> DictationProblemKind.StorageUnavailable
        else -> DictationProblemKind.CaptureFailed
    })
}
internal fun transcriptionProblem(error: Exception): DictationProblem {
    if (error is CancellationException) throw error
    (error as? DictationProblemFailure)?.let { return it.problem }
    if (error is DictationProviderFailure) return DictationProblem(when (error.kind) {
        DictationProviderFailureKind.Credentials -> DictationProblemKind.ProviderKey
        DictationProviderFailureKind.Endpoint -> DictationProblemKind.ProviderEndpoint
        DictationProviderFailureKind.RateLimited -> DictationProblemKind.ProviderBusy
        DictationProviderFailureKind.Unavailable, DictationProviderFailureKind.Network -> DictationProblemKind.ProviderUnavailable
        DictationProviderFailureKind.InvalidResponse -> DictationProblemKind.InvalidResponse
        DictationProviderFailureKind.Rejected -> DictationProblemKind.TranscriptionFailed
    })
    return DictationProblem(when {
        error is IOException -> DictationProblemKind.StorageUnavailable
        error !is ApiFailure -> DictationProblemKind.TranscriptionFailed
        error.code == "dictation_busy" -> DictationProblemKind.Busy
        error.code == "dictation_auth_unavailable" -> DictationProblemKind.Authentication
        error.code == "dictation_routing_unavailable" -> DictationProblemKind.Routing
        error.code == "dictation_response_invalid" -> DictationProblemKind.InvalidResponse
        error.code == "dictation_timeout" -> DictationProblemKind.Timeout
        error.code == "dictation_cancelled" -> DictationProblemKind.Cancelled
        error.status == 429 -> DictationProblemKind.Busy
        error.status == 0 || error.code == "pairing_unavailable" -> DictationProblemKind.Connection
        else -> DictationProblemKind.TranscriptionFailed
    })
}
