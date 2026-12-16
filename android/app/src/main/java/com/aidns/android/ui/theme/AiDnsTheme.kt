package com.aidns.android.ui.theme

import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.darkColorScheme
import androidx.compose.runtime.Composable
import androidx.compose.runtime.CompositionLocalProvider
import androidx.compose.runtime.staticCompositionLocalOf
import androidx.compose.ui.graphics.Color
import com.aidns.android.core.AiThemeId

data class AiDnsPalette(
    val shellBg: Color,
    val surface1: Color,
    val surface2: Color,
    val borderSubtle: Color,
    val borderStrong: Color,
    val textPrimary: Color,
    val textSecondary: Color,
    val textMuted: Color,
    val accent: Color,
    val accentSoft: Color,
    val good: Color,
    val goodSoft: Color,
    val warn: Color,
    val warnSoft: Color,
    val danger: Color,
    val dangerSoft: Color,
    val info: Color,
    val infoSoft: Color
)

private val ObsidianPalette = AiDnsPalette(
    shellBg = Color(0xFF090A0D),
    surface1 = Color(0xFF111319),
    surface2 = Color(0xFF171A22),
    borderSubtle = Color(0x14FFFFFF),
    borderStrong = Color(0x30FFFFFF),
    textPrimary = Color(0xFFF3F5F9),
    textSecondary = Color(0xFFA1AAB8),
    textMuted = Color(0xFF6C7587),
    accent = Color(0xFFFF3B5C),
    accentSoft = Color(0x22FF3B5C),
    good = Color(0xFF10D68A),
    goodSoft = Color(0x1F10D68A),
    warn = Color(0xFFF5A623),
    warnSoft = Color(0x1FF5A623),
    danger = Color(0xFFF05252),
    dangerSoft = Color(0x22F05252),
    info = Color(0xFF4D8DFF),
    infoSoft = Color(0x1F4D8DFF)
)

private val NordicPalette = ObsidianPalette.copy(
    shellBg = Color(0xFF0D0F14),
    surface1 = Color(0xFF141821),
    surface2 = Color(0xFF1B202C),
    accent = Color(0xFF6366F1),
    accentSoft = Color(0x246366F1),
    good = Color(0xFF34D399),
    goodSoft = Color(0x1F34D399)
)

private val TacticalPalette = ObsidianPalette.copy(
    shellBg = Color(0xFF07090C),
    surface1 = Color(0xFF0F131A),
    surface2 = Color(0xFF151B24),
    borderSubtle = Color(0x1822D3EE),
    borderStrong = Color(0x4D22D3EE),
    accent = Color(0xFF06B6D4),
    accentSoft = Color(0x2406B6D4),
    good = Color(0xFF22C55E),
    goodSoft = Color(0x1F22C55E)
)

private val MicaPalette = ObsidianPalette.copy(
    shellBg = Color(0xFF0F1219),
    surface1 = Color(0xFF1A1F2C),
    surface2 = Color(0xFF232A3A),
    borderStrong = Color(0x5538BDF8),
    accent = Color(0xFF38BDF8),
    accentSoft = Color(0x2438BDF8),
    good = Color(0xFF34D399),
    goodSoft = Color(0x2134D399)
)

val LocalAiDnsPalette = staticCompositionLocalOf { ObsidianPalette }

fun paletteFor(themeId: AiThemeId): AiDnsPalette = when (themeId) {
    AiThemeId.OBSIDIAN -> ObsidianPalette
    AiThemeId.NORDIC -> NordicPalette
    AiThemeId.TACTICAL -> TacticalPalette
    AiThemeId.MICA -> MicaPalette
}

@Composable
fun AiDnsTheme(
    themeId: AiThemeId,
    content: @Composable () -> Unit
) {
    val palette = paletteFor(themeId)
    val colorScheme = darkColorScheme(
        primary = palette.accent,
        onPrimary = Color.White,
        secondary = palette.info,
        background = palette.shellBg,
        surface = palette.surface1,
        surfaceVariant = palette.surface2,
        onBackground = palette.textPrimary,
        onSurface = palette.textPrimary,
        onSurfaceVariant = palette.textSecondary,
        outline = palette.borderSubtle,
        error = palette.danger
    )
    CompositionLocalProvider(LocalAiDnsPalette provides palette) {
        MaterialTheme(
            colorScheme = colorScheme,
            content = content
        )
    }
}
