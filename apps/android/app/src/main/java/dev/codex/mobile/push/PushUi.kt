package dev.codex.mobile

import java.security.MessageDigest

/** Push is paired to this host/device, independently of the current Codex account. */
internal data class PushUiBinding(val serverUrl: String, val serverId: String, val deviceId: String, val available: Boolean) {
    val profileId get() = pushProfileId(serverUrl, serverId, deviceId)
}
internal fun ScreenState.pushUiBinding() = session?.let { PushUiBinding(serverUrl, it.serverId, it.deviceId, it.capabilities.push) }
internal fun SavedState.pushUiBinding() = session?.let { PushUiBinding(serverUrl, it.serverId, it.deviceId, it.capabilities.push) }
internal fun SavedState.pushUiBindings(): List<PushUiBinding> =
    (listOf(this) + inactiveServers).mapNotNull { it.pushUiBinding() }
internal fun pushProfileId(origin: String, serverId: String, deviceId: String): String {
    val identity = listOf(origin, serverId, deviceId).joinToString("") { "${it.length}:$it" }
    return MessageDigest.getInstance("SHA-256").digest(identity.toByteArray(Charsets.UTF_8)).joinToString("") { "%02x".format(it) }
}

internal enum class PushVibration(val key: String, val label: Int) {
    System("system", R.string.push_vibration_system),
    Short("short", R.string.push_vibration_short),
    Double("double", R.string.push_vibration_double),
    Long("long", R.string.push_vibration_long),
    Silent("silent", R.string.push_vibration_silent),
}

internal enum class PushChannel(val id: String, val label: Int) {
    Completed("work-completed", R.string.push_channel_completed),
    Input("input-required", R.string.push_channel_input);

    fun channelId(vibration: PushVibration) = "$id-vibration-${vibration.key}"
    fun owns(candidateId: String) = candidateId == id || PushVibration.entries.any { candidateId == channelId(it) }
}

internal data class PushChannelState(val completed: Boolean = true, val input: Boolean = true,
    val quiet: List<PushChannel> = emptyList()) {
    val blocked get() = listOfNotNull(PushChannel.Completed.takeUnless { completed }, PushChannel.Input.takeUnless { input })
}

internal enum class PushProfileReadState { Loading, Readable, Failed }

internal enum class PushDeliveryStatus {
    Loading, ReadFailed, Unavailable, FirebaseConflict, Disabled, SetupRequired, StatusUnavailable, DeliveryProblem, TestFailed, Ready, Waiting
}

internal data class PushProfileOverviewUiState(
    val profileId: String,
    val name: String,
    val activeForChats: Boolean,
    val status: PushDeliveryStatus
)

internal data class PushSettingsUiState(val available: Boolean, val enabled: Boolean,
    val permitted: Boolean, val error: Boolean, val active: Boolean,
    val registrationRequired: Boolean = false, val statusUnavailable: Boolean = false, val testError: Boolean = false,
    val channels: PushChannelState = PushChannelState(), val deliveryProblem: Boolean = false,
    val profileReadState: PushProfileReadState = PushProfileReadState.Readable,
    val firebaseConflict: Boolean = false) {
    val canToggle get() = available || enabled
    val canRetryRegistration get() = available && enabled && permitted && !active && (error || registrationRequired)
    val canSendTest get() = available && enabled && active && permitted && channels.completed
    val deliveryStatus get() = when {
        profileReadState == PushProfileReadState.Loading -> PushDeliveryStatus.Loading
        profileReadState == PushProfileReadState.Failed -> PushDeliveryStatus.ReadFailed
        firebaseConflict -> PushDeliveryStatus.FirebaseConflict
        !available -> PushDeliveryStatus.Unavailable
        !enabled -> PushDeliveryStatus.Disabled
        !active && (error || registrationRequired) -> PushDeliveryStatus.SetupRequired
        statusUnavailable -> PushDeliveryStatus.StatusUnavailable
        deliveryProblem -> PushDeliveryStatus.DeliveryProblem
        testError -> PushDeliveryStatus.TestFailed
        active -> PushDeliveryStatus.Ready
        else -> PushDeliveryStatus.Waiting
    }
}

internal fun pushSettingsUiState(
    binding: PushUiBinding,
    record: PushRecord?,
    profileReadState: PushProfileReadState,
    permitted: Boolean,
    channels: PushChannelState,
    now: Long,
    firebaseConflict: Boolean = false,
): PushSettingsUiState {
    val matchedRecord = record?.takeIf { it.matchesBinding(binding) }
    val readState = if (record != null && matchedRecord == null || matchedRecord?.firebaseConfigurationReadFailed == true)
        PushProfileReadState.Failed else profileReadState
    return PushSettingsUiState(
        available = matchedRecord?.firebase?.valid == true && !firebaseConflict && readState == PushProfileReadState.Readable,
        enabled = matchedRecord?.enabled == true,
        permitted = permitted,
        error = matchedRecord?.error == true,
        active = matchedRecord?.readyForTest() == true,
        registrationRequired = matchedRecord?.needsRegistration(now) == true,
        statusUnavailable = matchedRecord?.statusUnavailable == true,
        testError = matchedRecord?.testError == true,
        channels = channels,
        deliveryProblem = matchedRecord?.deliveryProblem == true,
        profileReadState = readState,
        firebaseConflict = firebaseConflict
    )
}

internal interface PushSettingsUiActions {
    fun setEnabled(enabled: Boolean)
    fun retry()
    fun sendTest()
    fun openSystemSettings()
    fun openChannelSettings(channel: PushChannel) = openSystemSettings()
}
