package com.sevenpi.app.notify

import android.Manifest
import android.app.NotificationChannel
import android.app.NotificationManager
import android.app.PendingIntent
import android.content.Context
import android.content.Intent
import android.content.pm.PackageManager
import android.os.Build
import android.os.VibrationEffect
import android.os.Vibrator
import android.os.VibratorManager
import androidx.core.app.NotificationCompat
import androidx.core.app.NotificationManagerCompat
import androidx.core.content.ContextCompat
import com.sevenpi.app.R
import com.sevenpi.app.data.BuzzEvent
import com.sevenpi.app.data.ChatAlerts
import com.sevenpi.app.data.ChatMessage
import com.sevenpi.app.ui.MainActivity

/** Phone notifications for new chat messages and buzzes, one notification per conversation. */
class Notifier(private val context: Context) : ChatAlerts {

    init {
        val manager = context.getSystemService(NotificationManager::class.java)
        manager.createNotificationChannel(
            NotificationChannel(CHANNEL_MESSAGES, "Chat messages", NotificationManager.IMPORTANCE_HIGH)
                .apply { description = "New messages in 7Pi chat" }
        )
        manager.createNotificationChannel(
            NotificationChannel(CHANNEL_BUZZ, "Buzz", NotificationManager.IMPORTANCE_HIGH).apply {
                description = "When someone buzzes you to get your attention"
                enableVibration(true)
                vibrationPattern = BUZZ_PATTERN
            }
        )
    }

    override fun newMessage(message: ChatMessage, conversationTitle: String) {
        val text = when {
            message.body.isNotBlank() -> message.body
            message.attachmentName != null -> "📎 ${message.attachmentName}"
            else -> "New message"
        }
        val group = conversationTitle != message.senderDisplayName
        show(
            id = message.conversationId.hashCode(),
            channel = CHANNEL_MESSAGES,
            title = conversationTitle,
            text = if (group) "${message.senderDisplayName}: $text" else text,
            conversationId = message.conversationId,
        )
    }

    override fun buzz(event: BuzzEvent) {
        vibrate()
        show(
            id = event.conversationId.hashCode() + 1,
            channel = CHANNEL_BUZZ,
            title = "${event.senderDisplayName} buzzed you",
            text = "Tap to open the chat",
            conversationId = event.conversationId,
        )
    }

    override fun clear(conversationId: String) {
        NotificationManagerCompat.from(context).cancel(conversationId.hashCode())
        NotificationManagerCompat.from(context).cancel(conversationId.hashCode() + 1)
    }

    private fun show(id: Int, channel: String, title: String, text: String, conversationId: String) {
        if (Build.VERSION.SDK_INT >= 33 &&
            ContextCompat.checkSelfPermission(context, Manifest.permission.POST_NOTIFICATIONS) != PackageManager.PERMISSION_GRANTED
        ) return

        val open = Intent(context, MainActivity::class.java)
            .setFlags(Intent.FLAG_ACTIVITY_NEW_TASK or Intent.FLAG_ACTIVITY_CLEAR_TOP)
            .putExtra(MainActivity.EXTRA_CONVERSATION_ID, conversationId)
        val pending = PendingIntent.getActivity(
            context, conversationId.hashCode(), open,
            PendingIntent.FLAG_UPDATE_CURRENT or PendingIntent.FLAG_IMMUTABLE,
        )
        val notification = NotificationCompat.Builder(context, channel)
            .setSmallIcon(R.drawable.ic_notification)
            .setColor(ContextCompat.getColor(context, R.color.brand))
            .setContentTitle(title)
            .setContentText(text)
            .setStyle(NotificationCompat.BigTextStyle().bigText(text))
            .setCategory(NotificationCompat.CATEGORY_MESSAGE)
            .setPriority(NotificationCompat.PRIORITY_HIGH)
            .setAutoCancel(true)
            .setContentIntent(pending)
            .build()
        runCatching { NotificationManagerCompat.from(context).notify(id, notification) }
    }

    private fun vibrate() {
        val vibrator = if (Build.VERSION.SDK_INT >= 31) {
            context.getSystemService(VibratorManager::class.java)?.defaultVibrator
        } else {
            @Suppress("DEPRECATION")
            context.getSystemService(Vibrator::class.java)
        }
        runCatching { vibrator?.vibrate(VibrationEffect.createWaveform(BUZZ_PATTERN, -1)) }
    }

    private companion object {
        const val CHANNEL_MESSAGES = "chat_messages"
        const val CHANNEL_BUZZ = "chat_buzz"
        val BUZZ_PATTERN = longArrayOf(0, 300, 150, 300, 150, 500)
    }
}
