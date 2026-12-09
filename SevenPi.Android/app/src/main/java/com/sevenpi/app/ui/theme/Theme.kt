package com.sevenpi.app.ui.theme

import androidx.compose.foundation.isSystemInDarkTheme
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.darkColorScheme
import androidx.compose.material3.lightColorScheme
import androidx.compose.runtime.Composable
import androidx.compose.ui.graphics.Color

private val Teal700 = Color(0xFF0E7490)
private val Teal600 = Color(0xFF0891B2)
private val Teal300 = Color(0xFF67E8F9)
private val Slate900 = Color(0xFF0F172A)
private val Slate800 = Color(0xFF1E293B)

private val Light = lightColorScheme(
    primary = Teal700,
    onPrimary = Color.White,
    primaryContainer = Color(0xFFCFFAFE),
    onPrimaryContainer = Color(0xFF083344),
    secondary = Teal600,
    surfaceVariant = Color(0xFFF1F5F9),
)

private val Dark = darkColorScheme(
    primary = Teal300,
    onPrimary = Color(0xFF083344),
    primaryContainer = Color(0xFF155E75),
    onPrimaryContainer = Color(0xFFCFFAFE),
    secondary = Teal300,
    background = Slate900,
    surface = Slate900,
    surfaceVariant = Slate800,
)

val OnlineGreen = Color(0xFF22C55E)
val AwayAmber = Color(0xFFF59E0B)

@Composable
fun SevenPiTheme(content: @Composable () -> Unit) {
    MaterialTheme(colorScheme = if (isSystemInDarkTheme()) Dark else Light, content = content)
}
