package com.acarplus.nextwin.ui

import android.provider.Settings
import androidx.compose.foundation.isSystemInDarkTheme
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.darkColorScheme
import androidx.compose.material3.lightColorScheme
import androidx.compose.runtime.Composable
import androidx.compose.runtime.CompositionLocalProvider
import androidx.compose.runtime.Immutable
import androidx.compose.runtime.remember
import androidx.compose.runtime.staticCompositionLocalOf
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.platform.LocalConfiguration
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.text.TextStyle
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.sp
import com.acarplus.nextwin.core.Format

/** The Aurora theme of nextwin: dark navy, drifting colour clouds, glass. */
@Immutable
data class AuroraColors(
    val dark: Boolean,
    val back: Color,
    val text: Color,
    val dim: Color,
    val glass: Color,
    val glassEdge: Color,
    val track: Color,
    val accent: Color,
    val good: Color,
    val warn: Color,
    val bad: Color,
    val cloud: Float,
)

val Teal = Color(0xFF3DE0C8)
val Violet = Color(0xFF7A5CFF)
val Pink = Color(0xFFFF5CA8)

private val Dark = AuroraColors(
    dark = true, back = Color(0xFF0B0F1E), text = Color(0xFFF2F4FF), dim = Color(0xFFA9B1D0),
    glass = Color(0x14FFFFFF), glassEdge = Color(0x33FFFFFF), track = Color(0x1FFFFFFF),
    accent = Color(0xFF8FE9DC), good = Color(0xFF3DE0C8), warn = Color(0xFFFFC36B), bad = Color(0xFFFF86A8), cloud = 0.42f,
)
private val Light = AuroraColors(
    dark = false, back = Color(0xFFF1F3FB), text = Color(0xFF14183A), dim = Color(0xFF535B7E),
    glass = Color(0xB8FFFFFF), glassEdge = Color(0xE6FFFFFF), track = Color(0x1F14183A),
    accent = Color(0xFF5B3FE0), good = Color(0xFF0B7F70), warn = Color(0xFF8A5200), bad = Color(0xFFB3224F), cloud = 0.34f,
)

object Type {
    val hero = TextStyle(fontSize = 64.sp, lineHeight = 68.sp, fontWeight = FontWeight.Light, letterSpacing = (-1.5).sp, fontFeatureSettings = "tnum")
    val title = TextStyle(fontSize = 28.sp, lineHeight = 34.sp, fontWeight = FontWeight.SemiBold, letterSpacing = (-0.4).sp)
    val number = TextStyle(fontSize = 20.sp, lineHeight = 26.sp, fontWeight = FontWeight.SemiBold, fontFeatureSettings = "tnum")
    val strong = TextStyle(fontSize = 16.sp, lineHeight = 22.sp, fontWeight = FontWeight.SemiBold)
    val body = TextStyle(fontSize = 15.sp, lineHeight = 22.sp, fontFeatureSettings = "tnum")
    val small = TextStyle(fontSize = 13.sp, lineHeight = 18.sp, fontFeatureSettings = "tnum")
}

val LocalAurora = staticCompositionLocalOf { Dark }

/** "Remove animations" is on: show the end state at once. */
val LocalCalm = staticCompositionLocalOf { false }
val LocalFormat = staticCompositionLocalOf<Format> { error("no format") }

@Composable
fun NextwinTheme(content: @Composable () -> Unit) {
    val colors = if (isSystemInDarkTheme()) Dark else Light
    val context = LocalContext.current
    val configuration = LocalConfiguration.current
    val calm = remember(configuration) {
        Settings.Global.getFloat(context.contentResolver, Settings.Global.ANIMATOR_DURATION_SCALE, 1f) == 0f
    }
    val format = remember(configuration) { Format(configuration.locales[0]) }
    val scheme = if (colors.dark) {
        darkColorScheme(primary = colors.accent, surface = colors.back, onSurface = colors.text, background = colors.back)
    } else {
        lightColorScheme(primary = colors.accent, surface = colors.back, onSurface = colors.text, background = colors.back)
    }
    MaterialTheme(colorScheme = scheme) {
        CompositionLocalProvider(
            LocalAurora provides colors, LocalCalm provides calm, LocalFormat provides format, content = content,
        )
    }
}
