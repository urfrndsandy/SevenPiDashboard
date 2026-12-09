package com.sevenpi.app.data

import kotlinx.serialization.Serializable

// Shapes of the 7Pi Chat service JSON (ASP.NET, camelCase). Unknown fields are ignored, so newer
// servers can add fields without breaking the app.

@Serializable
data class ChatLoginRequest(val userName: String, val password: String)

@Serializable
data class ChatUser(
    val employeeId: String,
    val displayName: String = "",
    val emailAddress: String = "",
)

@Serializable
data class ChatLoginResponse(
    val accessToken: String,
    val expiresAtUtc: String? = null,
    val user: ChatUser,
)

@Serializable
data class DirectoryUser(
    val employeeId: String,
    val displayName: String = "",
    val emailAddress: String = "",
    val isOnline: Boolean = false,
    val presence: String = "offline",
)

@Serializable
data class Conversation(
    val id: String,
    val isGroup: Boolean = false,
    val title: String = "",
    val participants: String = "",
    val lastMessage: String = "",
    val lastMessageAtUtc: String? = null,
    val unreadCount: Int = 0,
    val hasOnlineParticipant: Boolean = false,
    val lastReadMessageId: Long = 0,
    val participantIds: List<String>? = null,
)

@Serializable
data class ChatMessage(
    val id: Long,
    val conversationId: String,
    val senderEmployeeId: String,
    val senderDisplayName: String = "",
    val body: String = "",
    val sentAtUtc: String,
    val readByCount: Int = 0,
    val deliveredCount: Int = 0,
    val recipientCount: Int = 0,
    val attachmentId: String? = null,
    val attachmentName: String? = null,
    val attachmentSize: Long = 0,
    val attachmentContentType: String? = null,
    val editedAtUtc: String? = null,
) {
    val isImage: Boolean get() = attachmentContentType?.startsWith("image/") == true
}

@Serializable
data class MessageEdit(val conversationId: String, val messageId: Long, val body: String, val editedAtUtc: String? = null)

@Serializable
data class TypingEvent(val conversationId: String, val employeeId: String, val displayName: String = "")

@Serializable
data class BuzzEvent(val conversationId: String, val senderEmployeeId: String, val senderDisplayName: String = "")

@Serializable
data class BuzzResult(val delivered: Int = 0, val offline: Int = 0)

@Serializable
data class CreateConversationRequest(val isGroup: Boolean, val title: String?, val memberEmployeeIds: List<String>)

@Serializable
data class CreateConversationResponse(val conversationId: String)

@Serializable
data class MarkReadRequest(val lastMessageId: Long)

@Serializable
data class ServerMessage(val message: String? = null, val error: String? = null, val code: String? = null)

// ---- 7Pi web dashboard (/dash/) ----

@Serializable
data class DashLoginRequest(val username: String, val password: String)

@Serializable
data class DashUser(
    val name: String = "",
    val teamposition: String? = null,
    val sessionToken: String? = null,
    val sessionExpiresAtUtc: String? = null,
)

@Serializable
data class DashLoginResponse(val success: Boolean = false, val message: String? = null, val user: DashUser? = null)
