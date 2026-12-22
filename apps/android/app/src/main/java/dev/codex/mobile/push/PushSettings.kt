package dev.codex.mobile

import android.Manifest
import android.content.Context
import android.content.Intent
import android.os.Build
import android.provider.Settings
import android.text.format.DateFormat
import androidx.activity.compose.BackHandler
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.contract.ActivityResultContracts
import androidx.annotation.StringRes
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.selection.selectable
import androidx.compose.foundation.selection.selectableGroup
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalConfiguration
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.heading
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.text.input.KeyboardType
import androidx.compose.ui.unit.dp
import androidx.lifecycle.Lifecycle
import androidx.lifecycle.LifecycleEventObserver
import androidx.lifecycle.compose.LocalLifecycleOwner
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import androidx.lifecycle.repeatOnLifecycle
import java.text.DateFormatSymbols
import java.time.LocalTime
import java.time.format.DateTimeFormatter
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.delay
import kotlinx.coroutines.isActive
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext

internal class NotificationProfileControls(
    val origin: String,
    val profile: PushProfileOverviewUiState,
    val delivery: PushSettingsUiState,
    val actions: PushSettingsUiActions
)

internal class NotificationControls(
    val profiles: List<NotificationProfileControls>,
    val permitted: Boolean,
    val channels: PushChannelState,
    val openSystemSettings: () -> Unit,
    val openChannelSettings: (PushChannel) -> Unit,
    val vibration: PushVibration,
    val setVibration: (PushVibration) -> Unit,
    val quietHours: PushQuietHours,
    val setQuietHours: (PushQuietHours) -> Unit
)

/** Both surfaces bind actions to the observed pairing and intent, never the active chat PC. */
@Composable internal fun rememberNotificationControls(
    state: ScreenState,
    profiles: List<PushUiBinding>,
    monitorDelivery: Boolean
): NotificationControls {
    val context = LocalContext.current
    val appContext = context.applicationContext
    val profilesById = remember(profiles) { profiles.associateBy { it.profileId } }
    val activeProfileId = remember(state.serverUrl, state.session?.serverId, state.session?.deviceId) {
        state.pushUiBinding()?.profileId
    }
    val changes by PushRuntime.changes.collectAsStateWithLifecycle()
    val lifecycle = LocalLifecycleOwner.current.lifecycle
    var permitted by remember(context) { mutableStateOf(PushRuntime.permitted(context)) }
    var vibration by remember(context) { mutableStateOf(PushRuntime.vibration(context)) }
    var quietHours by remember(context) { mutableStateOf(PushRuntime.quietHours(context)) }
    var channels by remember(context) { mutableStateOf(PushRuntime.channelState(context)) }
    DisposableEffect(context, lifecycle) {
        val observer = LifecycleEventObserver { _, event -> if (event == Lifecycle.Event.ON_RESUME) {
            permitted = PushRuntime.permitted(context)
            vibration = PushRuntime.vibration(context)
            quietHours = PushRuntime.quietHours(context)
            channels = PushRuntime.channelState(context, vibration)
        } }
        lifecycle.addObserver(observer)
        onDispose { lifecycle.removeObserver(observer) }
    }
    var records by remember(appContext) { mutableStateOf<Result<PushRecords>?>(null) }
    LaunchedEffect(appContext, lifecycle, changes) {
        lifecycle.repeatOnLifecycle(Lifecycle.State.RESUMED) {
            records = withContext(Dispatchers.IO) {
                try {
                    Result.success(PushStore.readRecords(appContext))
                } catch (cancelled: CancellationException) {
                    throw cancelled
                } catch (error: Exception) {
                    Result.failure(error)
                }
            }
        }
    }
    val recordSnapshot = records
    val storedRecords = recordSnapshot?.getOrNull()?.records.orEmpty()
    // Only pending confirmations need a timer between status reads.
    val pendingUntil = remember(profilesById, storedRecords) {
        profilesById.keys.maxOfOrNull { id ->
            storedRecords[id]?.takeIf { it.enabled && !it.active }?.verificationExpiresAt ?: 0L
        } ?: 0L
    }
    var now by remember { mutableLongStateOf(System.currentTimeMillis()) }
    LaunchedEffect(lifecycle, monitorDelivery, pendingUntil) {
        if (!monitorDelivery || pendingUntil == 0L) return@LaunchedEffect
        lifecycle.repeatOnLifecycle(Lifecycle.State.RESUMED) {
            now = System.currentTimeMillis()
            while (isActive && now < pendingUntil) { delay(1000); now = System.currentTimeMillis() }
        }
    }
    val readState = when {
        recordSnapshot == null -> PushProfileReadState.Loading
        recordSnapshot.isFailure -> PushProfileReadState.Failed
        else -> PushProfileReadState.Readable
    }
    val selectedFirebase = selectedPushFirebase(storedRecords.values.filter { record ->
        profilesById[record.profileId]?.let(record::matchesBinding) == true
    }, PushRuntime.currentFirebaseConfiguration(appContext))
    LaunchedEffect(appContext, lifecycle, profilesById, monitorDelivery) {
        if (!monitorDelivery) return@LaunchedEffect
        lifecycle.repeatOnLifecycle(Lifecycle.State.RESUMED) {
            profilesById.keys.forEach { PushRuntime.schedule(appContext, it, "discover") }
        }
    }
    val statusTargets = remember(profilesById, storedRecords, selectedFirebase) {
        if (selectedFirebase == null) emptyMap() else profilesById.mapNotNull { (profileId, binding) ->
            storedRecords[profileId]
                ?.takeIf { it.firebase == selectedFirebase && it.enabled && it.matchesBinding(binding) }
                ?.let { profileId to it.intentId }
        }.toMap()
    }
    val currentTargets by rememberUpdatedState(statusTargets)
    LaunchedEffect(appContext, lifecycle, statusTargets.isNotEmpty(), monitorDelivery) {
        if (!monitorDelivery || statusTargets.isEmpty()) return@LaunchedEffect
        lifecycle.repeatOnLifecycle(Lifecycle.State.RESUMED) {
            while (isActive) {
                for ((profileId, intentId) in currentTargets) {
                    PushRuntime.schedule(appContext, profileId, "status", intentId = intentId)
                }
                delay(30_000)
            }
        }
    }
    var permissionProfileId by rememberSaveable { mutableStateOf<String?>(null) }
    var permissionIntentId by rememberSaveable { mutableStateOf<String?>(null) }
    val permission = rememberLauncherForActivityResult(ActivityResultContracts.RequestPermission()) { allowed ->
        val requested = permissionProfileId?.let(profilesById::get)
        val intentId = permissionIntentId
        permissionProfileId = null
        permissionIntentId = null
        permitted = PushRuntime.permitted(context)
        if (allowed && requested != null && intentId != null) PushRuntime.enable(appContext, requested, intentId)
    }
    val showSystemSettings = {
        context.startActivity(Intent(Settings.ACTION_APP_NOTIFICATION_SETTINGS).putExtra(Settings.EXTRA_APP_PACKAGE, context.packageName))
    }
    val showChannelSettings = { channel: PushChannel ->
        context.startActivity(Intent(Settings.ACTION_CHANNEL_NOTIFICATION_SETTINGS)
            .putExtra(Settings.EXTRA_APP_PACKAGE, context.packageName)
            .putExtra(Settings.EXTRA_CHANNEL_ID, PushRuntime.channelSettingsId(context, channel, vibration)))
    }
    fun actionsFor(selected: PushUiBinding, ui: PushSettingsUiState, expectedIntentId: String) = object : PushSettingsUiActions {
        override fun setEnabled(enabled: Boolean) {
            if (permissionProfileId != null || enabled && !ui.available || !enabled && !ui.enabled) return
            if (!enabled) PushRuntime.disable(appContext, selected, expectedIntentId)
            else if (Build.VERSION.SDK_INT >= 33 && !PushRuntime.permitted(context)) {
                permissionProfileId = selected.profileId
                permissionIntentId = expectedIntentId
                permission.launch(Manifest.permission.POST_NOTIFICATIONS)
            } else if (PushRuntime.permitted(context)) PushRuntime.enable(appContext, selected, expectedIntentId)
        }
        override fun retry() {
            if (ui.canRetryRegistration) PushRuntime.retry(appContext, selected, expectedIntentId)
        }
        override fun sendTest() {
            if (ui.canSendTest) PushRuntime.sendTest(appContext, selected, expectedIntentId)
        }
        override fun openSystemSettings() = showSystemSettings()
        override fun openChannelSettings(channel: PushChannel) = showChannelSettings(channel)
    }
    val controls = profilesById.map { (profileId, binding) ->
        val record = storedRecords[profileId]
        val firebase = record?.firebase
        val conflict = selectedFirebase != null && firebase != null && selectedFirebase != firebase
        val delivery = pushSettingsUiState(binding, record, readState, permitted, channels, now, conflict)
        val overview = PushProfileOverviewUiState(
            profileId, state.serverLabel(binding.serverUrl), profileId == activeProfileId, delivery.deliveryStatus
        )
        NotificationProfileControls(binding.serverUrl, overview, delivery, actionsFor(binding, delivery, record?.intentId.orEmpty()))
    }
    return NotificationControls(controls, permitted, channels, showSystemSettings, showChannelSettings,
        vibration, setVibration = { preset ->
            PushRuntime.setVibration(appContext, preset)
            vibration = preset
            channels = PushRuntime.channelState(appContext, preset)
        }, quietHours = quietHours, setQuietHours = { hours ->
            PushRuntime.setQuietHours(appContext, hours)
            quietHours = hours
        })
}

@Composable internal fun NotificationSettings(
    state: ScreenState,
    profiles: List<PushUiBinding>,
    selectedProfileId: String?,
    openProfile: (String) -> Unit,
    showComputers: () -> Unit
) {
    val controls = rememberNotificationControls(state, profiles, monitorDelivery = true)
    val overviewScroll = rememberScrollState()
    val selected = controls.profiles.firstOrNull { it.profile.profileId == selectedProfileId }
    if (selected == null) {
        SettingsColumn(overviewScroll) {
            PushNotificationOverview(controls.profiles.map { it.profile }, controls.permitted, controls.channels,
                openProfile, showComputers, controls.openSystemSettings, controls.openChannelSettings,
                controls.vibration, controls.setVibration, controls.quietHours, controls.setQuietHours)
        }
        return
    }
    val ui = selected.delivery
    key(selectedProfileId) {
        SettingsColumn {
            PushDeliverySettings(ui, selected.actions)
            if (ui.available && !ui.permitted) {
                TextButton(onClick = controls.openSystemSettings) { Text(stringResource(R.string.push_system_settings)) }
            } else if (ui.active && !ui.channels.completed) {
                TextButton(onClick = { controls.openChannelSettings(PushChannel.Completed) }) {
                    Text(stringResource(R.string.push_channel_settings, stringResource(R.string.push_channel_completed)))
                }
            }
        }
    }
}

@Composable internal fun PushNotificationOverview(
    profiles: List<PushProfileOverviewUiState>,
    permitted: Boolean,
    channels: PushChannelState,
    openProfile: (String) -> Unit,
    showComputers: () -> Unit,
    openSystemSettings: () -> Unit,
    openChannelSettings: (PushChannel) -> Unit,
    vibration: PushVibration,
    setVibration: (PushVibration) -> Unit,
    quietHours: PushQuietHours,
    setQuietHours: (PushQuietHours) -> Unit,
) {
    Column(verticalArrangement = Arrangement.spacedBy(8.dp)) {
        SettingsGroup(R.string.push_pc_delivery_title) {
            if (profiles.isEmpty()) Text(stringResource(R.string.push_no_pcs), Modifier.padding(14.dp),
                style = MaterialTheme.typography.bodyMedium)
            profiles.forEachIndexed { index, profile ->
                if (index > 0) HorizontalDivider(color = MaterialTheme.colorScheme.outlineVariant)
                SettingsSectionRow(
                    profile.name, "settings-notification-profile-${profile.profileId}",
                    onClick = { openProfile(profile.profileId) }, glyph = ChatGlyph.Monitor
                ) {
                    SettingsRowSubtitle(
                        stringResource(profile.status.summaryLabel()),
                        Modifier.testTag("settings-notification-status-${profile.profileId}")
                    )
                    if (profile.activeForChats) SettingsRowSubtitle(
                        stringResource(R.string.push_active_chat_pc),
                        Modifier.testTag("settings-notification-active-${profile.profileId}")
                    )
                }
            }
        }
        TextButton(onClick = showComputers, modifier = Modifier.testTag("settings-notification-computers")) {
            Text(stringResource(R.string.push_manage_pcs))
        }
        PushAndroidSettings(permitted, channels, openSystemSettings, openChannelSettings) {
            PushVibrationPicker(vibration, setVibration)
            HorizontalDivider(color = MaterialTheme.colorScheme.outlineVariant)
            PushQuietHoursSetting(quietHours, setQuietHours)
            HorizontalDivider(color = MaterialTheme.colorScheme.outlineVariant)
        }
    }
}

@OptIn(ExperimentalMaterial3Api::class)
@Composable internal fun PushVibrationPicker(
    vibration: PushVibration,
    select: (PushVibration) -> Unit,
    entry: (@Composable (String, String, () -> Unit) -> Unit)? = null
) {
    var sheetVisible by rememberSaveable { mutableStateOf(false) }
    val title = stringResource(R.string.push_vibration)
    val summary = stringResource(vibration.label)
    if (entry == null) SettingsSectionRow(title, "push-vibration", onClick = { sheetVisible = true }) {
        SettingsRowSubtitle(summary)
    } else entry(title, summary) { sheetVisible = true }
    if (sheetVisible) ModalBottomSheet(
        onDismissRequest = { sheetVisible = false },
        sheetState = rememberModalBottomSheetState(skipPartiallyExpanded = true),
        containerColor = MaterialTheme.colorScheme.surfaceContainerLow,
        modifier = Modifier.testTag("push-vibration-sheet")
    ) {
        Row(
            Modifier.fillMaxWidth().padding(start = 22.dp, end = 8.dp),
            verticalAlignment = Alignment.CenterVertically
        ) {
            Text(title, Modifier.weight(1f).semantics { heading() }, style = MaterialTheme.typography.titleLarge)
            IconButton(onClick = { sheetVisible = false }, modifier = Modifier.testTag("push-vibration-close")) {
                ChatIcon(ChatGlyph.Close, stringResource(R.string.ui_close))
            }
        }
        Column(Modifier.fillMaxWidth().verticalScroll(rememberScrollState()).selectableGroup().padding(bottom = 12.dp)) {
            for (preset in PushVibration.entries) {
                Row(
                    Modifier.fillMaxWidth().testTag("push-vibration-${preset.key}")
                        .selectable(selected = preset == vibration, role = Role.RadioButton) {
                            if (preset != vibration) select(preset)
                            sheetVisible = false
                        }
                        .heightIn(min = 52.dp).padding(horizontal = 22.dp, vertical = 8.dp),
                    verticalAlignment = Alignment.CenterVertically,
                    horizontalArrangement = Arrangement.spacedBy(12.dp)
                ) {
                    RadioButton(selected = preset == vibration, onClick = null)
                    Text(stringResource(preset.label), style = MaterialTheme.typography.bodyLarge)
                }
            }
        }
    }
}

@OptIn(ExperimentalMaterial3Api::class)
@Composable internal fun PushQuietHoursSetting(
    hours: PushQuietHours,
    save: (PushQuietHours) -> Unit,
    entry: (@Composable (String, String, () -> Unit) -> Unit)? = null
) {
    val context = LocalContext.current
    val title = stringResource(R.string.push_quiet_hours)
    var sheetVisible by rememberSaveable { mutableStateOf(false) }
    val summary = if (hours.enabled) stringResource(R.string.push_quiet_hours_range,
        quietHoursTime(context, hours.start), quietHoursTime(context, hours.end))
    else stringResource(R.string.push_quiet_hours_off)
    if (entry == null) SettingsSectionRow(title, "push-quiet-hours", onClick = { sheetVisible = true }) {
        SettingsRowSubtitle(summary)
    } else entry(title, summary) { sheetVisible = true }
    if (sheetVisible) {
        var enabled by rememberSaveable { mutableStateOf(hours.enabled) }
        var start by rememberSaveable { mutableStateOf(hours.start) }
        var end by rememberSaveable { mutableStateOf(hours.end) }
        var editing by rememberSaveable { mutableStateOf<QuietHoursBoundary?>(null) }
        val boundary = editing
        val valid = start != end
        ModalBottomSheet(
            onDismissRequest = { sheetVisible = false },
            sheetState = rememberModalBottomSheetState(skipPartiallyExpanded = true),
            properties = ModalBottomSheetProperties(shouldDismissOnBackPress = boundary == null),
            containerColor = MaterialTheme.colorScheme.surfaceContainerLow,
            modifier = Modifier.testTag("push-quiet-hours-sheet")
        ) {
            if (boundary != null) {
                BackHandler { editing = null }
                PushQuietHoursTimeInput(boundary, if (boundary == QuietHoursBoundary.Start) start else end,
                    cancel = { editing = null }, confirm = { time ->
                        when (boundary) {
                            QuietHoursBoundary.Start -> start = time
                            QuietHoursBoundary.End -> end = time
                        }
                        editing = null
                    })
            } else {
                Column(
                    Modifier.fillMaxWidth().verticalScroll(rememberScrollState())
                        .padding(start = 22.dp, end = 22.dp, bottom = 12.dp),
                    verticalArrangement = Arrangement.spacedBy(8.dp)
                ) {
                    Text(title, Modifier.semantics { heading() }, style = MaterialTheme.typography.titleLarge)
                    Text(stringResource(R.string.push_quiet_hours_note), style = MaterialTheme.typography.bodyMedium,
                        color = MaterialTheme.colorScheme.onSurfaceVariant)
                    val daily = stringResource(R.string.push_quiet_hours_daily)
                    Row(verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                        Text(daily, Modifier.weight(1f), style = MaterialTheme.typography.bodyLarge)
                        Switch(checked = enabled, onCheckedChange = { enabled = it },
                            modifier = Modifier.testTag("push-quiet-hours-enabled").semantics { contentDescription = daily })
                    }
                    SettingsSectionRow(stringResource(R.string.push_quiet_hours_start), "push-quiet-hours-start",
                        onClick = { editing = QuietHoursBoundary.Start }) {
                        SettingsRowSubtitle(quietHoursTime(context, start))
                    }
                    SettingsSectionRow(stringResource(R.string.push_quiet_hours_end), "push-quiet-hours-end",
                        onClick = { editing = QuietHoursBoundary.End }) {
                        SettingsRowSubtitle(quietHoursTime(context, end))
                    }
                    if (!valid) Text(stringResource(R.string.push_quiet_hours_invalid),
                        Modifier.testTag("push-quiet-hours-invalid"), color = MaterialTheme.colorScheme.error,
                        style = MaterialTheme.typography.bodySmall)
                    Row(Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.spacedBy(8.dp, Alignment.End)) {
                        TextButton(onClick = { sheetVisible = false }, modifier = Modifier.testTag("push-quiet-hours-cancel")) {
                            Text(stringResource(R.string.ui_cancel))
                        }
                        Button(onClick = {
                            save(PushQuietHours(enabled, start, end))
                            sheetVisible = false
                        }, enabled = valid, modifier = Modifier.testTag("push-quiet-hours-save")) {
                            Text(stringResource(R.string.push_quiet_hours_save))
                        }
                    }
                }
            }
        }
    }
}

private enum class QuietHoursBoundary(@StringRes val title: Int) {
    Start(R.string.push_quiet_hours_edit_start),
    End(R.string.push_quiet_hours_edit_end),
}

@Composable private fun PushQuietHoursTimeInput(boundary: QuietHoursBoundary, time: LocalTime,
    cancel: () -> Unit, confirm: (LocalTime) -> Unit) {
    val context = LocalContext.current
    val is24Hour = DateFormat.is24HourFormat(context)
    val hourRange = if (is24Hour) 0..23 else 1..12
    var hour by rememberSaveable { mutableStateOf((if (is24Hour) time.hour else (time.hour + 11) % 12 + 1).toString()) }
    var minute by rememberSaveable { mutableStateOf(time.minute.toString().padStart(2, '0')) }
    var afternoon by rememberSaveable { mutableStateOf(time.hour >= 12) }
    val validHour = hour.toIntOrNull()?.takeIf { it in hourRange }
    val validMinute = minute.toIntOrNull()?.takeIf { it in 0..59 }
    val keyboard = KeyboardOptions(keyboardType = KeyboardType.Number)
    Column(
        Modifier.fillMaxWidth().testTag("push-quiet-hours-time-input").verticalScroll(rememberScrollState())
            .padding(start = 22.dp, end = 22.dp, bottom = 12.dp),
        verticalArrangement = Arrangement.spacedBy(12.dp)
    ) {
        Text(stringResource(boundary.title), Modifier.semantics { heading() },
            style = MaterialTheme.typography.titleLarge)
        Row(Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.spacedBy(12.dp)) {
            OutlinedTextField(hour, { if (it.length <= 2 && it.all(Char::isDigit)) hour = it },
                Modifier.weight(1f).testTag("push-quiet-hours-hour-input"), singleLine = true,
                label = { Text(stringResource(R.string.push_quiet_hours_hour)) },
                keyboardOptions = keyboard, isError = hour.isNotEmpty() && validHour == null)
            OutlinedTextField(minute, { if (it.length <= 2 && it.all(Char::isDigit)) minute = it },
                Modifier.weight(1f).testTag("push-quiet-hours-minute-input"), singleLine = true,
                label = { Text(stringResource(R.string.push_quiet_hours_minute)) },
                keyboardOptions = keyboard, isError = minute.isNotEmpty() && validMinute == null)
        }
        if (!is24Hour) {
            val periods = DateFormatSymbols.getInstance(LocalConfiguration.current.locales[0]).amPmStrings
            Row(Modifier.selectableGroup(), horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                FilterChip(!afternoon, { afternoon = false }, label = { Text(periods[0]) })
                FilterChip(afternoon, { afternoon = true }, label = { Text(periods[1]) })
            }
        }
        Row(Modifier.fillMaxWidth(),
            horizontalArrangement = Arrangement.spacedBy(8.dp, Alignment.End)) {
            TextButton(onClick = cancel, modifier = Modifier.testTag("push-quiet-hours-time-cancel")) {
                Text(stringResource(R.string.ui_cancel))
            }
            Button(onClick = {
                if (validHour != null && validMinute != null) {
                    val clockHour = if (is24Hour) validHour else validHour % 12 + (if (afternoon) 12 else 0)
                    confirm(LocalTime.of(clockHour, validMinute))
                }
            }, enabled = validHour != null && validMinute != null,
                modifier = Modifier.testTag("push-quiet-hours-time-confirm")) {
                Text(stringResource(android.R.string.ok))
            }
        }
    }
}

private fun quietHoursTime(context: Context, time: LocalTime): String {
    val locale = context.resources.configuration.locales[0]
    val skeleton = if (DateFormat.is24HourFormat(context)) "Hm" else "hm"
    return time.format(DateTimeFormatter.ofPattern(DateFormat.getBestDateTimePattern(locale, skeleton), locale))
}

@StringRes internal fun PushDeliveryStatus.summaryLabel(): Int = when (this) {
    PushDeliveryStatus.Loading -> R.string.push_profile_loading
    PushDeliveryStatus.ReadFailed -> R.string.push_profile_read_failed
    PushDeliveryStatus.Unavailable -> R.string.push_profile_unavailable
    PushDeliveryStatus.FirebaseConflict -> R.string.push_firebase_conflict
    PushDeliveryStatus.Disabled -> R.string.push_disabled
    PushDeliveryStatus.SetupRequired -> R.string.push_profile_setup_required
    PushDeliveryStatus.StatusUnavailable -> R.string.push_profile_status_unavailable
    PushDeliveryStatus.DeliveryProblem -> R.string.push_profile_delivery_problem
    PushDeliveryStatus.TestFailed -> R.string.push_profile_test_failed
    PushDeliveryStatus.Ready -> R.string.push_ready
    PushDeliveryStatus.Waiting -> R.string.push_profile_waiting
}

@Composable private fun PushDeliverySettings(state: PushSettingsUiState, actions: PushSettingsUiActions) {
    Column(verticalArrangement = Arrangement.spacedBy(8.dp)) {
        val title = stringResource(R.string.push_settings_enable)
        Surface(
            Modifier.fillMaxWidth(), shape = RoundedCornerShape(18.dp),
            color = MaterialTheme.colorScheme.surfaceContainer
        ) {
            Row(
                Modifier.padding(horizontal = 14.dp, vertical = 8.dp),
                horizontalArrangement = Arrangement.spacedBy(12.dp), verticalAlignment = Alignment.CenterVertically
            ) {
                Column(Modifier.weight(1f), verticalArrangement = Arrangement.spacedBy(2.dp)) {
                    Text(title, style = MaterialTheme.typography.bodyLarge)
                    Text(stringResource(R.string.push_settings_events), style = MaterialTheme.typography.bodySmall,
                        color = MaterialTheme.colorScheme.onSurfaceVariant)
                }
                Switch(
                    checked = state.enabled, enabled = state.canToggle, onCheckedChange = actions::setEnabled,
                    modifier = Modifier.testTag("push-enabled").semantics { contentDescription = title }
                )
            }
        }
        val message = when (state.deliveryStatus) {
            PushDeliveryStatus.Unavailable -> R.string.push_unconfigured
            PushDeliveryStatus.SetupRequired -> R.string.push_retry_status
            PushDeliveryStatus.StatusUnavailable -> R.string.push_status_unavailable
            PushDeliveryStatus.DeliveryProblem -> null // The separate warning explains the problem.
            PushDeliveryStatus.TestFailed -> R.string.push_test_failed
            PushDeliveryStatus.Waiting -> R.string.push_waiting
            else -> state.deliveryStatus.summaryLabel()
        }
        if (message != null) Text(stringResource(message), style = MaterialTheme.typography.bodySmall,
            color = MaterialTheme.colorScheme.onSurfaceVariant)
        if (state.available && !state.permitted) {
            Text(stringResource(R.string.push_permission_disabled), style = MaterialTheme.typography.bodySmall)
        }
        if (state.enabled) {
            if (state.deliveryProblem) Text(stringResource(R.string.push_delivery_problem), style = MaterialTheme.typography.bodySmall,
                modifier = Modifier.testTag("push-delivery-warning"))
            if (state.canRetryRegistration) OutlinedButton(onClick = actions::retry, modifier = Modifier.testTag("push-retry")) { Text(stringResource(R.string.push_retry)) }
            OutlinedButton(enabled = state.canSendTest, onClick = actions::sendTest, modifier = Modifier.testTag("push-send-test")) { Text(stringResource(R.string.push_send_test)) }
            if (state.active && state.permitted && !state.channels.completed) {
                Text(stringResource(R.string.push_test_channel_blocked), style = MaterialTheme.typography.bodySmall)
            }
        }
    }
}

@Composable internal fun PushSettings(state: PushSettingsUiState, actions: PushSettingsUiActions) {
    PushDeliverySettings(state, actions)
    PushAndroidSettings(
        permitted = state.permitted,
        channels = if (state.enabled) state.channels else PushChannelState(),
        openSystemSettings = actions::openSystemSettings,
        openChannelSettings = actions::openChannelSettings,
        showPermissionWarning = false
    )
}

@Composable private fun PushAndroidSettings(
    permitted: Boolean,
    channels: PushChannelState,
    openSystemSettings: () -> Unit,
    openChannelSettings: (PushChannel) -> Unit,
    showPermissionWarning: Boolean = true,
    content: @Composable () -> Unit = {},
) {
    SettingsGroup(R.string.push_phone_scope_title) {
        content()
        SettingsSectionRow(stringResource(R.string.push_system_settings), "push-system-settings", openSystemSettings) {
            if (!permitted && showPermissionWarning) SettingsRowSubtitle(
                stringResource(R.string.push_permission_disabled),
                Modifier.testTag("push-phone-permission-warning")
            )
        }
        if (permitted) {
            PushChannelRestrictions(channels.blocked, R.string.push_android_category_blocked,
                "push-channel-warning", openChannelSettings)
            PushChannelRestrictions(channels.quiet, R.string.push_android_vibration_restricted,
                "push-vibration-warning", openChannelSettings)
        }
    }
}

@Composable private fun PushChannelRestrictions(
    channels: List<PushChannel>,
    @StringRes message: Int,
    tag: String,
    openChannelSettings: (PushChannel) -> Unit
) {
    if (channels.isNotEmpty()) Column(Modifier.testTag(tag)) {
        for (channel in channels) {
            HorizontalDivider(color = MaterialTheme.colorScheme.outlineVariant)
            SettingsSectionRow(
                stringResource(channel.label), "push-channel-${channel.id}", onClick = { openChannelSettings(channel) }
            ) {
                SettingsRowSubtitle(stringResource(message))
            }
        }
    }
}
