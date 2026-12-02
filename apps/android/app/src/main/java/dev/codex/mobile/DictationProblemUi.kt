package dev.codex.mobile

import androidx.compose.runtime.Composable
import androidx.compose.ui.res.pluralStringResource
import androidx.compose.ui.res.stringResource

/** Preserve EN/RU plural categories for Long counts without narrowing the displayed number. */
internal fun resourcePluralQuantity(count: Long): Int = when {
    count <= 0 -> 0
    count <= Int.MAX_VALUE -> count.toInt()
    else -> (1_000_000 + count % 1_000_000).toInt()
}

@Composable internal fun dictationProblemText(state: RecordedDictationState): String {
    val problem = state.problem ?: return state.error ?: stringResource(R.string.voice_unavailable)
    if (problem.kind == DictationProblemKind.InsertionLimit)
        return pluralStringResource(if (problem.answer) R.plurals.voice_answer_limit else R.plurals.voice_draft_limit, problem.argument, problem.argument)
    if (problem.kind == DictationProblemKind.AudioRead) return stringResource(R.string.voice_problem_audio_read, problem.argument)
    return stringResource(when (problem.kind) {
        DictationProblemKind.Permission -> R.string.voice_problem_permission
        DictationProblemKind.PermissionSettings -> R.string.voice_problem_permission_settings
        DictationProblemKind.BackendRequired -> R.string.voice_problem_backend
        DictationProblemKind.RestartRecording -> R.string.voice_problem_restart
        DictationProblemKind.UnsupportedRate -> R.string.voice_problem_rate
        DictationProblemKind.MicrophoneUnavailable -> R.string.voice_problem_microphone
        DictationProblemKind.InvalidFormat -> R.string.voice_problem_format
        DictationProblemKind.MicrophoneStart -> R.string.voice_problem_start
        DictationProblemKind.CaptureFailed -> R.string.voice_problem_capture
        DictationProblemKind.RecordingTooShort -> R.string.voice_problem_short
        DictationProblemKind.RecordingDiscarded -> R.string.voice_problem_discarded
        DictationProblemKind.InvalidAudioPart -> R.string.voice_problem_part
        DictationProblemKind.StorageUnavailable -> R.string.voice_problem_storage
        DictationProblemKind.InvalidResponse -> R.string.voice_problem_response
        DictationProblemKind.TranscriptTooLarge -> R.string.voice_problem_large
        DictationProblemKind.NoSpeech -> R.string.voice_problem_no_speech
        DictationProblemKind.Busy -> R.string.voice_problem_busy
        DictationProblemKind.Authentication -> R.string.voice_problem_auth
        DictationProblemKind.Routing -> R.string.voice_problem_routing
        DictationProblemKind.Timeout -> R.string.voice_problem_timeout
        DictationProblemKind.Cancelled -> R.string.voice_problem_cancelled
        DictationProblemKind.TranscriptionFailed -> R.string.voice_problem_transcription
        DictationProblemKind.Connection -> R.string.voice_problem_connection
        DictationProblemKind.ServersUnverified -> R.string.voice_problem_servers_unverified
        DictationProblemKind.DictationServerConnection -> R.string.voice_problem_dictation_server_connection
        DictationProblemKind.ProviderSetup -> R.string.voice_problem_provider_setup
        DictationProblemKind.ProviderChanged -> R.string.voice_problem_provider_changed
        DictationProblemKind.ProviderKey -> R.string.voice_problem_provider_key
        DictationProblemKind.ProviderEndpoint -> R.string.voice_problem_provider_endpoint
        DictationProblemKind.ProviderBusy -> R.string.voice_problem_provider_busy
        DictationProblemKind.ProviderUnavailable -> R.string.voice_problem_provider_unavailable
        DictationProblemKind.AudioRead, DictationProblemKind.InsertionLimit -> R.string.voice_unavailable
    })
}
