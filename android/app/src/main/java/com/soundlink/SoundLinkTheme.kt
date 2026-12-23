package com.soundlink

import android.app.Activity
import android.os.Build
import androidx.compose.foundation.isSystemInDarkTheme
import androidx.compose.material3.ColorScheme
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.darkColorScheme
import androidx.compose.material3.dynamicDarkColorScheme
import androidx.compose.material3.dynamicLightColorScheme
import androidx.compose.material3.lightColorScheme
import androidx.compose.runtime.Composable
import androidx.compose.runtime.SideEffect
import androidx.compose.runtime.remember
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.lerp
import androidx.compose.ui.platform.LocalView
import androidx.compose.ui.platform.LocalConfiguration
import androidx.compose.ui.platform.LocalContext
import androidx.core.view.WindowCompat

internal enum class Appearance(val label: String) {
    System("跟随系统"), Light("浅色"), Dark("深色")
}

internal enum class Palette(
    val label: String,
    val primary: Color,
    val onContainer: Color,
    val container: Color,
    val accentLight: Color,
    val accentDark: Color,
    val neutral: Color
) {
    Violet("紫藤", Color(0xFF65558F), Color(0xFF301D55), Color(0xFFEADDFF),
        Color(0xFFCFBDFE), Color(0xFF47366F), Color(0xFF655F73)),
    Blue("海蓝", Color(0xFF1E6191), Color(0xFF002E49), Color(0xFFCDE5FF),
        Color(0xFF9ACBFF), Color(0xFF024B77), Color(0xFF526679)),
    Green("松绿", Color(0xFF006B54), Color(0xFF00382C), Color(0xFF9AF5D3),
        Color(0xFF7BD8B8), Color(0xFF00513F), Color(0xFF48675D)),
    Amber("琥珀", Color(0xFF855300), Color(0xFF452800), Color(0xFFFFDDB1),
        Color(0xFFFFB95C), Color(0xFF663E00), Color(0xFF745F47)),
    Rose("蔷薇", Color(0xFF90476A), Color(0xFF521436), Color(0xFFFFD8E7),
        Color(0xFFFFAFD3), Color(0xFF723052), Color(0xFF755865)),
    Indigo("靛蓝", Color(0xFF414FA3), Color(0xFF112271), Color(0xFFDFE1FF),
        Color(0xFFBCC2FF), Color(0xFF293789), Color(0xFF575F79)),
    Coral("珊瑚", Color(0xFF9B442F), Color(0xFF5E1706), Color(0xFFFFDBD2),
        Color(0xFFFFB4A1), Color(0xFF7C2D19), Color(0xFF785E58)),
    Cyan("青瓷", Color(0xFF006972), Color(0xFF00363B), Color(0xFF9DF0FA),
        Color(0xFF81D4DE), Color(0xFF004F56), Color(0xFF506569)),
    // Android 8–11 have no Material You color scheme. Use the original accent there.
    System("跟随系统", Violet.primary, Violet.onContainer, Violet.container,
        Violet.accentLight, Violet.accentDark, Violet.neutral);

    fun swatch(dark: Boolean) = if (dark) accentLight else primary
}

internal data class Options(
    val palette: Palette = Palette.System,
    val appearance: Appearance = Appearance.System,
    val autoConnect: Boolean = true,
    val selectOnly: Boolean = true
)

/** Keep the surface hierarchy at the same relative contrast for all accents. */
private fun Palette.scheme(dark: Boolean): ColorScheme {
    fun surface(whiteFraction: Float) = lerp(neutral, Color.White, whiteFraction)
    fun shade(blackFraction: Float): Color {
        // Keep the low tones distinct on OLED panels, even for the darkest swatches.
        val f = 1f - blackFraction
        return Color(neutral.red * f, neutral.green * f, neutral.blue * f)
    }
    return if (dark) darkColorScheme(
        primary = accentLight, onPrimary = onContainer, primaryContainer = accentDark, onPrimaryContainer = container,
        secondary = surface(.72f), onSecondary = shade(.45f),
        secondaryContainer = shade(.26f), onSecondaryContainer = surface(.89f),
        background = shade(.83f), onBackground = surface(.86f),
        surface = shade(.83f), onSurface = surface(.87f), surfaceTint = accentLight,
        surfaceVariant = shade(.38f), onSurfaceVariant = surface(.66f),
        surfaceContainerLowest = shade(.88f), surfaceContainerLow = shade(.74f),
        surfaceContainer = shade(.68f), surfaceContainerHigh = shade(.57f),
        surfaceContainerHighest = shade(.46f), outline = surface(.38f), outlineVariant = shade(.23f),
        inverseSurface = surface(.86f), inverseOnSurface = shade(.53f), inversePrimary = primary
    ) else lightColorScheme(
        primary = primary, onPrimary = Color.White, primaryContainer = container, onPrimaryContainer = onContainer,
        secondary = neutral, onSecondary = Color.White, secondaryContainer = surface(.83f),
        onSecondaryContainer = shade(.58f), background = surface(.967f), onBackground = shade(.75f),
        surface = surface(.967f), onSurface = shade(.74f), surfaceTint = primary,
        surfaceVariant = surface(.83f), onSurfaceVariant = shade(.24f),
        surfaceContainerLowest = Color.White, surfaceContainerLow = surface(.94f),
        surfaceContainer = surface(.91f), surfaceContainerHigh = surface(.87f),
        surfaceContainerHighest = surface(.83f), outline = surface(.12f), outlineVariant = surface(.65f),
        inverseSurface = shade(.53f), inverseOnSurface = surface(.94f), inversePrimary = accentLight
    )
}

@Composable
internal fun systemColors(dark: Boolean): ColorScheme {
    val context = LocalContext.current
    return remember(context, LocalConfiguration.current, dark) {
        if (Build.VERSION.SDK_INT >= 31) {
            if (dark) dynamicDarkColorScheme(context) else dynamicLightColorScheme(context)
        } else Palette.Violet.scheme(dark)
    }
}

@Composable
internal fun SoundLinkTheme(options: Options, content: @Composable () -> Unit) {
    val dark = when (options.appearance) {
        Appearance.System -> isSystemInDarkTheme()
        Appearance.Light -> false
        Appearance.Dark -> true
    }
    val view = LocalView.current
    if (!view.isInEditMode) {
        SideEffect {
            val window = (view.context as? Activity)?.window
            if (window != null) {
                val bars = WindowCompat.getInsetsController(window, view)
                bars.isAppearanceLightStatusBars = !dark
                bars.isAppearanceLightNavigationBars = !dark
            }
        }
    }
    val colors = if (options.palette == Palette.System) systemColors(dark)
        else remember(dark, options.palette) { options.palette.scheme(dark) }
    MaterialTheme(colorScheme = colors, content = content)
}
