package com.acarplus.nextwin.ui

import android.Manifest
import android.content.Context
import android.content.Intent
import android.content.pm.PackageManager
import android.net.Uri
import android.provider.Settings
import android.view.HapticFeedbackConstants
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.animation.AnimatedVisibility
import androidx.compose.animation.fadeIn
import androidx.compose.animation.fadeOut
import androidx.compose.foundation.Canvas
import androidx.compose.foundation.background
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.safeDrawingPadding
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.DisposableEffect
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberUpdatedState
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.geometry.CornerRadius
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.geometry.Rect
import androidx.compose.ui.geometry.RoundRect
import androidx.compose.ui.geometry.Size
import androidx.compose.ui.graphics.Brush
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.Path
import androidx.compose.ui.graphics.PathFillType
import androidx.compose.ui.graphics.StrokeCap
import androidx.compose.ui.graphics.drawscope.Stroke
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.platform.LocalView
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.LiveRegionMode
import androidx.compose.ui.semantics.liveRegion
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.unit.dp
import androidx.compose.ui.viewinterop.AndroidView
import androidx.core.content.ContextCompat
import androidx.lifecycle.compose.LifecycleResumeEffect
import com.acarplus.nextwin.R
import com.acarplus.nextwin.core.PairingLink
import com.google.zxing.BarcodeFormat
import com.journeyapps.barcodescanner.BarcodeView
import com.journeyapps.barcodescanner.DefaultDecoderFactory
import com.journeyapps.barcodescanner.camera.CenterCropStrategy
import kotlinx.coroutines.delay
import kotlin.math.sin

/** The square in the middle that the decoder looks at (BarcodeView leaves a margin of 10 % by default). */
private const val WINDOW = 0.8f

/** Looks for dark-on-light and light-on-dark codes in turn. */
private const val MIXED = 2

fun openAppSettings(context: Context) {
    context.startActivity(
        Intent(Settings.ACTION_APPLICATION_DETAILS_SETTINGS, Uri.fromParts("package", context.packageName, null))
            .addFlags(Intent.FLAG_ACTIVITY_NEW_TASK),
    )
}

@Composable
fun ScannerScreen(onCode: (String) -> Unit, onClose: () -> Unit) {
    val context = LocalContext.current
    fun granted() = ContextCompat.checkSelfPermission(context, Manifest.permission.CAMERA) == PackageManager.PERMISSION_GRANTED
    var allowed by remember { mutableStateOf(granted()) }
    var refused by rememberSaveable { mutableStateOf(false) }
    val ask = rememberLauncherForActivityResult(ActivityResultContracts.RequestPermission()) {
        allowed = it
        refused = !it
    }
    LaunchedEffect(Unit) { if (!allowed && !refused) ask.launch(Manifest.permission.CAMERA) }
    LifecycleResumeEffect(Unit) {
        allowed = granted()
        onPauseOrDispose { }
    }
    if (allowed) {
        Camera(onCode, onClose)
    } else {
        ScreenFrame(
            bottom = {
                GlowButton(stringResource(R.string.scan_camera_allow), { ask.launch(Manifest.permission.CAMERA) })
                if (refused) GhostButton(stringResource(R.string.open_settings), { openAppSettings(context) })
            },
            onBack = onClose,
        ) {
            BigIcon(R.drawable.ic_qr)
            Headline(stringResource(R.string.scan_camera_title), stringResource(R.string.scan_camera_text))
        }
    }
}

@Composable
private fun Camera(onCode: (String) -> Unit, onClose: () -> Unit) {
    val view = LocalView.current
    val found by rememberUpdatedState(onCode)
    var wrong by remember { mutableIntStateOf(0) }
    var showWrong by remember { mutableStateOf(false) }
    var torch by remember { mutableStateOf(false) }
    val context = LocalContext.current
    val hasTorch = remember { context.packageManager.hasSystemFeature(PackageManager.FEATURE_CAMERA_FLASH) }
    LaunchedEffect(wrong) {
        if (wrong > 0) {
            showWrong = true
            delay(2200)
            showWrong = false
        }
    }
    val camera = remember {
        BarcodeView(context).apply {
            decoderFactory = DefaultDecoderFactory(listOf(BarcodeFormat.QR_CODE), null, null, MIXED)
            previewScalingStrategy = CenterCropStrategy()
            isUseTextureView = true
            var finished = false
            var lastWrong = 0L
            decodeContinuous { result ->
                if (finished) return@decodeContinuous
                val parsed = PairingLink.parse(result.text)
                if (parsed is PairingLink.Result.Bad && parsed.problem == PairingLink.Problem.NOT_NEXTWIN) {
                    // Some other code in the picture: say so and keep looking.
                    val now = System.currentTimeMillis()
                    if (now - lastWrong > 2500) {
                        lastWrong = now
                        wrong++
                    }
                } else {
                    finished = true
                    view.performHapticFeedback(HapticFeedbackConstants.LONG_PRESS)
                    found(result.text)
                }
            }
        }
    }
    LifecycleResumeEffect(camera) {
        camera.resume()
        onPauseOrDispose {
            torch = false
            camera.pause()
        }
    }
    DisposableEffect(camera) { onDispose { camera.stopDecoding() } }

    Box(Modifier.fillMaxSize().background(Color.Black)) {
        AndroidView({ camera }, Modifier.fillMaxSize())
        val sweep by loop(2600)
        val calm = LocalCalm.current
        Canvas(Modifier.fillMaxSize()) {
            val side = minOf(size.width, size.height) * WINDOW
            val window = Rect(Offset((size.width - side) / 2, (size.height - side) / 2), Size(side, side))
            val radius = 36.dp.toPx()
            val shade = Path().apply {
                fillType = PathFillType.EvenOdd
                addRect(Rect(Offset.Zero, size))
                addRoundRect(RoundRect(window, CornerRadius(radius)))
            }
            drawPath(shade, Color(0xB30B0F1E))
            val glow = Brush.linearGradient(listOf(Teal, Violet, Pink), window.topLeft, window.bottomRight)
            // Four corners: short straight pieces with a rounded bend.
            val arm = side * 0.11f
            val corners = Path()
            for ((x, y, dx, dy) in listOf(
                floatArrayOf(window.left, window.top, 1f, 1f), floatArrayOf(window.right, window.top, -1f, 1f),
                floatArrayOf(window.right, window.bottom, -1f, -1f), floatArrayOf(window.left, window.bottom, 1f, -1f),
            )) {
                corners.moveTo(x, y + dy * (radius + arm))
                corners.lineTo(x, y + dy * radius)
                corners.quadraticTo(x, y, x + dx * radius, y)
                corners.lineTo(x + dx * (radius + arm), y)
            }
            for (i in 3 downTo 1) drawPath(corners, glow, 0.10f, Stroke((5 + i * 6).dp.toPx(), cap = StrokeCap.Round))
            drawPath(corners, glow, 1f, Stroke(5.dp.toPx(), cap = StrokeCap.Round))
            if (!calm) {
                val y = window.top + side * (0.5f + 0.43f * sin(sweep * 6.2831855f))
                val line = Brush.horizontalGradient(listOf(Color.Transparent, Teal, Color.Transparent), window.left, window.right)
                drawRect(line, Offset(window.left, y - 9.dp.toPx()), Size(side, 18.dp.toPx()), 0.16f)
                drawRect(line, Offset(window.left, y - 1.dp.toPx()), Size(side, 2.dp.toPx()), 0.95f)
            }
        }
        Row(
            Modifier.fillMaxWidth().safeDrawingPadding().padding(16.dp), Arrangement.SpaceBetween, Alignment.CenterVertically,
        ) {
            val fill = Color(0x990B0F1E)
            RoundButton(R.drawable.ic_close, stringResource(R.string.close), onClose, tint = Color.White, fill = fill)
            if (hasTorch) {
                RoundButton(
                    R.drawable.ic_torch, stringResource(if (torch) R.string.torch_off else R.string.torch_on),
                    { torch = !torch; camera.setTorch(torch) },
                    tint = if (torch) Color(0xFF14183A) else Color.White, fill = if (torch) Color.White else fill,
                )
            }
        }
        Column(
            Modifier.align(Alignment.BottomCenter).safeDrawingPadding().padding(horizontal = 24.dp, vertical = 32.dp),
            horizontalAlignment = Alignment.CenterHorizontally,
        ) {
            AnimatedVisibility(showWrong, enter = fadeIn(), exit = fadeOut()) {
                Text(
                    stringResource(R.string.scan_wrong),
                    Modifier.padding(bottom = 12.dp).background(Color(0xE6B3224F), RoundedCornerShape(16.dp))
                        .padding(horizontal = 18.dp, vertical = 10.dp).semantics { liveRegion = LiveRegionMode.Polite },
                    Color.White, style = Type.strong,
                )
            }
            Text(
                stringResource(R.string.scan_hint),
                Modifier.background(Color(0x990B0F1E), RoundedCornerShape(16.dp)).padding(horizontal = 18.dp, vertical = 12.dp),
                Color.White, style = Type.body, textAlign = TextAlign.Center,
            )
        }
    }
}
