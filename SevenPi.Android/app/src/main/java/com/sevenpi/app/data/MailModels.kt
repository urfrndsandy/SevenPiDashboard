package com.sevenpi.app.data

import kotlinx.serialization.Serializable

// Shapes of the web dashboard's My Emails API (/dash/api/my-emails).

@Serializable
data class MailAccount(
    val emailAddress: String = "",
    val displayName: String = "",
    val connected: Boolean = false,
    val usesDefaultPassword: Boolean = false,
    val mustChangePassword: Boolean = false,
    val canChangePassword: Boolean = false,
    val changePasswordUnavailableReason: String? = null,
)

@Serializable
data class MailFolder(
    val id: String,
    val name: String,
    val role: String = "",
    val total: Int = 0,
    val unread: Int = 0,
    val canSelect: Boolean = true,
)

@Serializable
data class MailAddress(val name: String = "", val address: String = "") {
    val label: String get() = name.ifBlank { address }
    override fun toString() = if (name.isBlank() || name == address) address else "$name <$address>"
}

@Serializable
data class MailSummary(
    val uid: Long,
    val subject: String = "",
    val from: MailAddress? = null,
    val to: List<MailAddress> = emptyList(),
    val date: String? = null,
    val seen: Boolean = true,
    val flagged: Boolean = false,
    val answered: Boolean = false,
    val hasAttachments: Boolean = false,
    val preview: String = "",
    val folder: String = "",
    val important: Boolean = false,
)

@Serializable
data class MailPage(
    val folder: String = "",
    val page: Int = 1,
    val pageSize: Int = 40,
    val total: Int = 0,
    val messages: List<MailSummary> = emptyList(),
)

@Serializable
data class MailAttachment(val index: Int, val fileName: String = "", val contentType: String = "", val size: Long = 0)

@Serializable
data class MailInvite(
    val method: String = "",
    val summary: String = "",
    val location: String? = null,
    val start: String? = null,
    val end: String? = null,
    val allDay: Boolean = false,
    val organizerName: String? = null,
    val organizerAddress: String? = null,
    val canRespond: Boolean = false,
)

@Serializable
data class MailMessage(
    val uid: Long = 0,
    val folder: String = "",
    val subject: String = "",
    val from: MailAddress? = null,
    val to: List<MailAddress> = emptyList(),
    val cc: List<MailAddress> = emptyList(),
    val bcc: List<MailAddress> = emptyList(),
    val replyTo: List<MailAddress> = emptyList(),
    val date: String? = null,
    val seen: Boolean = true,
    val flagged: Boolean = false,
    val isDraft: Boolean = false,
    val html: String = "",
    val text: String = "",
    val hasRemoteImages: Boolean = false,
    val invite: MailInvite? = null,
    val attachments: List<MailAttachment> = emptyList(),
)

@Serializable
data class MailContact(val name: String = "", val address: String = "", val source: String = "")

@Serializable
data class MailSettings(val signatureHtml: String = "", val blockRemoteImages: Boolean = false)

@Serializable
data class MailBulkRequest(
    val folder: String,
    val uids: List<Long>,
    val seen: Boolean? = null,
    val flagged: Boolean? = null,
    val targetFolder: String? = null,
)

@Serializable
data class MailConnectRequest(val password: String)

@Serializable
data class MailChangePasswordRequest(val currentPassword: String, val newPassword: String)

@Serializable
data class MailInviteResponse(val folder: String, val response: String)

// ---- Project Emails (read-only .eml store per project) ----

@Serializable
data class ProjectMailFolder(val projectId: String, val projectName: String = "", val open: Int = 0, val closed: Int = 0)

@Serializable
data class ProjectMailFolders(val storeAvailable: Boolean = false, val canMove: Boolean = false, val projects: List<ProjectMailFolder> = emptyList())

@Serializable
data class ProjectMailSummary(
    val file: String,
    val subject: String = "",
    val from: MailAddress? = null,
    val to: List<MailAddress> = emptyList(),
    val date: String? = null,
    val hasAttachments: Boolean = false,
)

@Serializable
data class ProjectMailPage(
    val projectId: String = "",
    val state: String = "open",
    val page: Int = 1,
    val pageSize: Int = 40,
    val total: Int = 0,
    val messages: List<ProjectMailSummary> = emptyList(),
)

@Serializable
data class ProjectMailMoveRequest(val from: String, val to: String)

/** What a message screen shows: a mailbox message, or a message filed in a project. */
sealed interface MailRef {
    data class Mailbox(val folder: String, val uid: Long) : MailRef
    data class Project(val projectId: String, val state: String, val file: String) : MailRef
}

/** A new message, or one based on an existing mailbox message. */
enum class ComposeMode { New, Reply, ReplyAll, Forward, Draft }
