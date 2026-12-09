package com.sevenpi.app.ui.common

import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.Dp
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.sevenpi.app.data.parseUtc
import com.sevenpi.app.ui.theme.AwayAmber
import com.sevenpi.app.ui.theme.OnlineGreen
import java.time.LocalDate
import java.time.ZoneId
import java.time.format.DateTimeFormatter
import java.time.format.FormatStyle
import kotlin.math.absoluteValue

private val AvatarColors = listOf(
    Color(0xFF0E7490), Color(0xFF7C3AED), Color(0xFFDB2777), Color(0xFFEA580C),
    Color(0xFF16A34A), Color(0xFF2563EB), Color(0xFF9333EA), Color(0xFFCA8A04),
)

fun initials(name: String): String {
    val parts = name.trim().split(' ', '.', '_').filter { it.isNotBlank() }
    return when {
        parts.isEmpty() -> "?"
        parts.size == 1 -> parts[0].take(2).uppercase()
        else -> (parts[0].take(1) + parts.last().take(1)).uppercase()
    }
}

/** Coloured circle with initials, and a presence dot when [presence] is given. */
@Composable
fun Avatar(name: String, size: Dp = 44.dp, presence: String? = null, group: Boolean = false) {
    Box(Modifier.size(size)) {
        Box(
            Modifier.size(size).clip(CircleShape)
                .background(AvatarColors[name.hashCode().absoluteValue % AvatarColors.size]),
            contentAlignment = Alignment.Center,
        ) {
            Text(
                if (group) "#" else initials(name),
                color = Color.White,
                fontWeight = FontWeight.SemiBold,
                fontSize = (size.value * 0.38f).sp,
            )
        }
        val dot = when (presence) {
            "online" -> OnlineGreen
            "away" -> AwayAmber
            else -> null
        }
        if (dot != null) {
            Box(
                Modifier.size(size * 0.3f).align(Alignment.BottomEnd).clip(CircleShape)
                    .background(dot).border(2.dp, MaterialTheme.colorScheme.surface, CircleShape)
            )
        }
    }
}

private val TimeFormat = DateTimeFormatter.ofLocalizedTime(FormatStyle.SHORT)
private val DayFormat = DateTimeFormatter.ofPattern("d MMM")
private val FullDayFormat = DateTimeFormatter.ofPattern("EEEE, d MMMM yyyy")

/** "14:05" today, "Yesterday", weekday this week, otherwise "3 Dec". */
fun shortTime(utc: String?): String {
    val instant = parseUtc(utc) ?: return ""
    val zone = ZoneId.systemDefault()
    val date = instant.atZone(zone).toLocalDate()
    val today = LocalDate.now(zone)
    return when {
        date == today -> TimeFormat.format(instant.atZone(zone))
        date == today.minusDays(1) -> "Yesterday"
        date.isAfter(today.minusDays(7)) -> date.dayOfWeek.getDisplayName(java.time.format.TextStyle.SHORT, java.util.Locale.getDefault())
        else -> DayFormat.format(date)
    }
}

fun clockTime(utc: String?): String = parseUtc(utc)?.let { TimeFormat.format(it.atZone(ZoneId.systemDefault())) }.orEmpty()

fun localDate(utc: String?): LocalDate? = parseUtc(utc)?.atZone(ZoneId.systemDefault())?.toLocalDate()

fun dayHeader(date: LocalDate): String {
    val today = LocalDate.now()
    return when (date) {
        today -> "Today"
        today.minusDays(1) -> "Yesterday"
        else -> FullDayFormat.format(date)
    }
}

fun fileSize(bytes: Long): String = when {
    bytes >= 1024L * 1024 -> String.format(java.util.Locale.getDefault(), "%.1f MB", bytes / 1024.0 / 1024.0)
    bytes >= 1024 -> "${bytes / 1024} KB"
    else -> "$bytes B"
}
