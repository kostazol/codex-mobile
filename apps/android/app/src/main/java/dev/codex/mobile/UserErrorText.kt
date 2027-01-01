package dev.codex.mobile

import androidx.annotation.StringRes
import androidx.compose.runtime.Composable
import androidx.compose.ui.platform.LocalConfiguration
import androidx.compose.ui.res.stringResource

internal const val INVALID_COMPUTER_ADDRESS = "Enter the HTTPS address of the computer, for example https://mobile.example.com."
internal const val FAILURE_INVITATION = "The code is incorrect, expired or already used. Create a new QR code on the computer."
internal const val FAILURE_LIMITED = "Too many attempts. Wait a few minutes before trying again."
internal const val FAILURE_PAIR = "Could not connect. Check the address and make sure Codex Mobile is running on the computer."
internal const val FAILURE_TIMEOUT = "The computer timed out. Check its connection."
internal const val FAILURE_DNS = "The computer address could not be resolved. Check the network and address."
internal const val FAILURE_TLS = "A secure connection could not be established. Check the HTTPS certificate and the phone clock."
internal const val FAILURE_OFFLINE = "Connection unavailable. Check the network and the computer."
internal const val FAILURE_BUSY = "The computer is busy. Wait a moment and try again."
internal const val FAILURE_ADDRESS_OWNER = "The new address does not match the saved computer and account."
internal const val FAILURE_ADDRESS_IN_USE = "That address belongs to another saved computer."
internal const val FAILURE_ADDRESS_UNCHANGED = "Enter a different address for this computer."
internal const val FAILURE_ADDRESS_PAIRING = "The computer no longer recognizes the saved pairing."
internal const val FAILURE_ADDRESS_PROOF_UNSUPPORTED = "This address does not support verification. Check it or update Bridge."
internal const val FAILURE_ADDRESS_ORIGIN_UNCONFIGURED = "Set the new phone HTTPS address in Bridge, then try again."

// Do not show a raw exception, a pasted secret, or an unrelated draft message during pairing.
internal fun pairingFailureMessage(error: Exception): String = when {
    error !is ApiFailure -> FAILURE_PAIR
    error.code == "address_owner_mismatch" -> FAILURE_ADDRESS_OWNER
    error.code == "address_pairing_missing" -> FAILURE_ADDRESS_PAIRING
    error.code == "address_proof_unsupported" -> FAILURE_ADDRESS_PROOF_UNSUPPORTED
    error.code == "address_origin_unconfigured" -> FAILURE_ADDRESS_ORIGIN_UNCONFIGURED
    error.code == "enrollment_invalid" || error.status == 401 -> FAILURE_INVITATION
    error.status == 429 -> FAILURE_LIMITED
    error.code == "source_busy" -> FAILURE_BUSY
    error.status == 0 && error.message in setOf(FAILURE_TIMEOUT, FAILURE_DNS, FAILURE_TLS, FAILURE_OFFLINE) -> error.message
    else -> FAILURE_PAIR
}

// Legacy state holders carry strings. Translate only UI failure slots, never message or file content.
@StringRes
internal fun failureResource(message: String): Int? = when (message) {
    INVALID_COMPUTER_ADDRESS -> R.string.failure_address
    FAILURE_INVITATION -> R.string.failure_invitation
    FAILURE_LIMITED -> R.string.failure_limited
    FAILURE_PAIR -> R.string.failure_pair
    FAILURE_TIMEOUT -> R.string.failure_timeout
    FAILURE_DNS -> R.string.failure_dns
    FAILURE_TLS -> R.string.failure_tls
    FAILURE_OFFLINE -> R.string.failure_offline
    FAILURE_BUSY -> R.string.failure_busy
    FAILURE_ADDRESS_OWNER -> R.string.servers_address_owner_mismatch
    FAILURE_ADDRESS_IN_USE -> R.string.servers_address_in_use
    FAILURE_ADDRESS_UNCHANGED -> R.string.servers_address_unchanged
    FAILURE_ADDRESS_PAIRING -> R.string.servers_address_pairing_missing
    FAILURE_ADDRESS_PROOF_UNSUPPORTED -> R.string.servers_address_proof_unsupported
    FAILURE_ADDRESS_ORIGIN_UNCONFIGURED -> R.string.servers_address_origin_unconfigured
    "Could not complete the action. Check its status on the computer." -> R.string.failure_generic
    "Delivery is uncertain. Check this conversation on the PC before sending again." -> R.string.failure_uncertain
    "Queue submission is uncertain. Check the Mobile queue and the conversation on your PC before adding it again." -> R.string.failure_uncertain_queue
    "The command could not be confirmed. Retry checks the same operation." -> R.string.failure_pending
    "Delivery is still unconfirmed. The draft and exact request have been kept." -> R.string.failure_pending_chat
    "The selected PC could not confirm the action. The draft has been kept." -> R.string.failure_selected
    "The Mobile queue is unavailable. Your draft has been kept. Send now is a separate action." -> R.string.failure_queue
    "The queue change could not be confirmed. Check the Mobile queue before making another change." -> R.string.failure_queue_check
    "Refresh the Mobile queue before changing it.", "Refresh the Mobile queue before saving this edit.",
    "Refresh the Mobile queue before editing it.", "Refresh the Mobile queue before retrying this saved change." -> R.string.failure_refresh_queue
    QUEUE_EDIT_CHANGED -> R.string.failure_queue_edit_changed
    QUEUE_EDIT_GONE -> R.string.failure_queue_edit_gone
    QUEUE_EDIT_RECOVERABLE -> R.string.failure_queue_edit_recoverable
    QUEUE_EDIT_LOCKED -> R.string.failure_queue_edit_locked
    "Confirming this queue change. Your independent draft is safe." -> R.string.queue_edit_saving
    "The Codex queue is unavailable. The saved change is still pending." -> R.string.failure_saved_queue
    "The selected permissions are unavailable. Refresh or keep the current permissions." -> R.string.failure_permissions
    "The saved model or reasoning effort is unavailable on this computer." -> R.string.new_chat_default_unavailable
    "Could not save local state." -> R.string.failure_save
    "An attached file expired. Remove it and select it again before sending." -> R.string.failure_attachment
    "The attachment could not be loaded." -> R.string.failure_media
    "The answer could not be confirmed. Retry checks the same operation." -> R.string.failure_answer
    "Refresh the questions before answering." -> R.string.failure_questions
    "This question is no longer awaiting an answer." -> R.string.failure_expired
    "Enter an answer of up to 4,000 characters." -> R.string.failure_length
    "Earlier messages could not be loaded." -> R.string.failure_history
    "The goal change could not be confirmed. Refresh and review it." -> R.string.failure_goal
    "The goal changed while editing. Your draft is preserved; review the current goal before saving." -> R.string.failure_changed_goal
    "Composer options could not be loaded." -> R.string.failure_composer
    "Queue this message to apply its permissions after the current response." -> R.string.failure_permission_queue
    "This chat is no longer available." -> R.string.failure_missing
    "Update Codex Mobile on the computer." -> R.string.failure_update
    "Confirm the previous command before starting another one." -> R.string.failure_confirm
    "Plugins are unavailable. Refresh or remove selected plugins before sending." -> R.string.failure_plugins
    "This action is unavailable for this conversation." -> R.string.failure_unavailable
    "Update the PC backend to answer questions.", "Update the PC backend to view command details." -> R.string.failure_update
    "The queue change could not be confirmed. Retry checks the same saved receipt." -> R.string.failure_pending
    "The selected PC is unavailable." -> R.string.failure_offline
    "History could not be refreshed.", "This history group could not be loaded." -> R.string.failure_history
    else -> null
}

@Composable
internal fun userErrorText(message: String): String {
    val resource = failureResource(message)
    return when {
        resource != null -> stringResource(resource)
        LocalConfiguration.current.locales[0].language == "ru" && message.none { it in 'А'..'я' || it == 'ё' || it == 'Ё' } ->
            stringResource(R.string.failure_generic)
        else -> message
    }
}
