package dev.codex.mobile

import androidx.compose.foundation.isSystemInDarkTheme
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Typography
import androidx.compose.material3.darkColorScheme
import androidx.compose.material3.lightColorScheme
import androidx.compose.runtime.Composable
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.text.TextStyle
import androidx.compose.ui.text.font.FontFamily
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.sp

private val DarkChatColors = darkColorScheme(
    primary = Color(0xFFF4F4F4), onPrimary = Color(0xFF171717),
    secondary = Color(0xFFD4D4D4), onSecondary = Color(0xFF171717),
    background = Color.Black, onBackground = Color(0xFFF1F1F1),
    surface = Color.Black, onSurface = Color(0xFFF1F1F1),
    surfaceVariant = Color(0xFF303030), onSurfaceVariant = Color(0xFFADADAD),
    surfaceContainer = Color(0xFF303030), surfaceContainerLow = Color(0xFF171717),
    surfaceContainerHigh = Color(0xFF383838), surfaceContainerHighest = Color(0xFF424242),
    secondaryContainer = Color(0xFF303030), onSecondaryContainer = Color(0xFFECECEC),
    outline = Color(0xFF737373), outlineVariant = Color(0xFF424242),
    error = Color(0xFFFFB4AB), errorContainer = Color(0xFF4B2827), onErrorContainer = Color(0xFFFFDAD6)
)
private val LightChatColors = lightColorScheme(
    primary = Color(0xFF171717), onPrimary = Color.White,
    secondary = Color(0xFF424242), onSecondary = Color.White,
    background = Color.White, onBackground = Color(0xFF0D0D0D),
    surface = Color.White, onSurface = Color(0xFF0D0D0D),
    surfaceVariant = Color(0xFFF4F4F4), onSurfaceVariant = Color(0xFF676767),
    surfaceContainer = Color(0xFFF4F4F4), surfaceContainerLow = Color(0xFFF9F9F9),
    surfaceContainerHigh = Color(0xFFECECEC), surfaceContainerHighest = Color(0xFFE5E5E5),
    secondaryContainer = Color(0xFFF4F4F4), onSecondaryContainer = Color(0xFF0D0D0D),
    outline = Color(0xFF8F8F8F), outlineVariant = Color(0xFFE5E5E5)
)
private val ChatTypography = Typography(
    headlineMedium = TextStyle(fontFamily = FontFamily.SansSerif, fontWeight = FontWeight.SemiBold, fontSize = 28.sp, lineHeight = 34.sp),
    headlineSmall = TextStyle(fontFamily = FontFamily.SansSerif, fontWeight = FontWeight.SemiBold, fontSize = 24.sp, lineHeight = 30.sp),
    titleLarge = TextStyle(fontFamily = FontFamily.SansSerif, fontWeight = FontWeight.SemiBold, fontSize = 20.sp, lineHeight = 27.sp),
    titleMedium = TextStyle(fontFamily = FontFamily.SansSerif, fontWeight = FontWeight.Medium, fontSize = 17.sp, lineHeight = 24.sp),
    titleSmall = TextStyle(fontFamily = FontFamily.SansSerif, fontWeight = FontWeight.Medium, fontSize = 15.sp, lineHeight = 21.sp),
    bodyLarge = TextStyle(fontFamily = FontFamily.SansSerif, fontSize = 16.sp, lineHeight = 24.sp),
    bodyMedium = TextStyle(fontFamily = FontFamily.SansSerif, fontSize = 14.sp, lineHeight = 21.sp),
    bodySmall = TextStyle(fontFamily = FontFamily.SansSerif, fontSize = 12.sp, lineHeight = 18.sp),
    labelLarge = TextStyle(fontFamily = FontFamily.SansSerif, fontWeight = FontWeight.Medium, fontSize = 14.sp, lineHeight = 20.sp),
    labelMedium = TextStyle(fontFamily = FontFamily.SansSerif, fontWeight = FontWeight.Medium, fontSize = 12.sp, lineHeight = 17.sp),
    labelSmall = TextStyle(fontFamily = FontFamily.SansSerif, fontWeight = FontWeight.Medium, fontSize = 11.sp, lineHeight = 16.sp)
)

@Composable fun isChatDark(theme: String): Boolean = when (theme) { "light" -> false; "system" -> isSystemInDarkTheme(); else -> true }

@Composable fun ChatTheme(theme: String, content: @Composable () -> Unit) {
    MaterialTheme(colorScheme = if (isChatDark(theme)) DarkChatColors else LightChatColors, typography = ChatTypography, content = content)
}
