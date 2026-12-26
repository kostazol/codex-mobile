package dev.codex.mobile

import android.Manifest
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.foundation.layout.aspectRatio
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.heightIn
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.Button
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberUpdatedState
import androidx.compose.runtime.setValue
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.unit.dp
import androidx.compose.ui.viewinterop.AndroidView
import androidx.lifecycle.compose.LifecycleResumeEffect
import com.google.zxing.BarcodeFormat
import com.journeyapps.barcodescanner.BarcodeView
import com.journeyapps.barcodescanner.CameraPreview
import com.journeyapps.barcodescanner.DefaultDecoderFactory

/** Decode in process. No file, external intent, clipboard or saved-state copy of the invitation. */
@Composable internal fun PairingScanner(enabled: Boolean, onScanned: (String) -> Unit) {
    var scanning by remember { mutableStateOf(false) }
    var unavailable by remember { mutableStateOf(false) }
    val permission = rememberLauncherForActivityResult(ActivityResultContracts.RequestPermission()) { allowed ->
        unavailable = !allowed
        scanning = allowed
    }
    Button(onClick = { permission.launch(Manifest.permission.CAMERA) }, enabled = enabled,
        modifier = Modifier.fillMaxWidth().heightIn(min = 52.dp).testTag("pair-qr-scan")) {
        Text(stringResource(R.string.servers_scan))
    }
    if (unavailable) Text(stringResource(R.string.servers_camera_unavailable), color = MaterialTheme.colorScheme.error)
    if (!scanning || !enabled) return
    val context = LocalContext.current
    val result by rememberUpdatedState(onScanned)
    val preview = remember(context) {
        BarcodeView(context).apply {
            decoderFactory = DefaultDecoderFactory(listOf(BarcodeFormat.QR_CODE))
            addStateListener(object : CameraPreview.StateListener {
                override fun cameraError(error: Exception) { scanning = false; unavailable = true }
                override fun previewSized() = Unit
                override fun previewStarted() = Unit
                override fun previewStopped() = Unit
                override fun cameraClosed() = Unit
            })
        }
    }
    AlertDialog(onDismissRequest = { scanning = false },
        title = { Text(stringResource(R.string.servers_scan_hint)) },
        text = {
            AndroidView(factory = { preview }, modifier = Modifier.fillMaxWidth().aspectRatio(1f))
            LifecycleResumeEffect(preview) {
                preview.resume()
                preview.decodeSingle { barcode ->
                    if (scanning) {
                        scanning = false
                        result(barcode.text)
                    }
                }
                onPauseOrDispose { preview.stopDecoding(); preview.pause() }
            }
        },
        confirmButton = { TextButton(onClick = { scanning = false }) { Text(stringResource(R.string.ui_cancel)) } })
}
