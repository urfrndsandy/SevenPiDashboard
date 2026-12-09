package com.sevenpi.app.data

import kotlinx.serialization.builtins.ListSerializer
import okhttp3.HttpUrl
import okhttp3.MultipartBody
import okhttp3.Request
import okhttp3.RequestBody
import okhttp3.Response
import java.io.File

/** A file to attach to an outgoing email. */
class OutgoingFile(val name: String, val body: RequestBody)

/** The fields of the web dashboard's send / save-draft form. */
data class OutgoingMail(
    val to: String,
    val cc: String,
    val bcc: String,
    val subject: String,
    val bodyHtml: String,
    val mode: ComposeMode,
    val sourceFolder: String? = null,
    val sourceUid: Long? = null,
    val draftUid: Long? = null,
    val removedAttachments: List<Int> = emptyList(),
    val files: List<OutgoingFile> = emptyList(),
)

/**
 * My Emails, through the web dashboard API (/dash/api/my-emails). The server decides whose mailbox it
 * is from the session, and signs in again once if the dashboard token was refused.
 */
class MailApi(private val dash: DashClient) {
    // ---- account ----

    suspend fun account(): MailAccount = get(url("account")) { AppJson.decodeFromString(MailAccount.serializer(), it) }

    suspend fun connect(password: String) {
        call(url("account/connect"), { post(jsonBody(MailConnectRequest(password))) }) { }
    }

    suspend fun changePassword(current: String, new: String) {
        call(url("account/change-password"), { post(jsonBody(MailChangePasswordRequest(current, new))) }) { }
    }

    suspend fun settings(): MailSettings = get(url("settings")) { AppJson.decodeFromString(MailSettings.serializer(), it) }

    // ---- folders and lists ----

    suspend fun folders(): List<MailFolder> =
        get(url("folders")) { AppJson.decodeFromString(ListSerializer(MailFolder.serializer()), it) }

    suspend fun messages(folder: String, page: Int, search: String?, unreadOnly: Boolean): MailPage =
        get(url("messages") {
            addQueryParameter("folder", folder)
            addQueryParameter("page", page.toString())
            if (!search.isNullOrBlank()) addQueryParameter("search", search.trim())
            if (unreadOnly) addQueryParameter("unreadOnly", "true")
        }) { AppJson.decodeFromString(MailPage.serializer(), it) }

    suspend fun message(folder: String, uid: Long, showImages: Boolean): MailMessage =
        get(url("messages/$uid") {
            addQueryParameter("folder", folder)
            if (showImages) addQueryParameter("showImages", "true")
        }) { AppJson.decodeFromString(MailMessage.serializer(), it) }

    suspend fun contacts(query: String): List<MailContact> =
        get(url("contacts") { addQueryParameter("q", query) }) {
            AppJson.decodeFromString(ListSerializer(MailContact.serializer()), it)
        }

    // ---- actions ----

    suspend fun setFlags(folder: String, uids: List<Long>, seen: Boolean? = null, flagged: Boolean? = null) {
        call(url("messages/flags"), { post(jsonBody(MailBulkRequest(folder, uids, seen = seen, flagged = flagged))) }) { }
    }

    suspend fun move(folder: String, uids: List<Long>, target: String) {
        call(url("messages/move"), { post(jsonBody(MailBulkRequest(folder, uids, targetFolder = target))) }) { }
    }

    /** Moves to Deleted Items; deleting from Deleted Items removes the message for good. */
    suspend fun delete(folder: String, uids: List<Long>) {
        call(url("messages/delete"), { post(jsonBody(MailBulkRequest(folder, uids))) }) { }
    }

    /** [response] is "accept", "tentative" or "decline". */
    suspend fun respondToInvite(folder: String, uid: Long, response: String, displayName: String) {
        call(url("messages/$uid/invite") { addQueryParameter("displayName", displayName) },
            { post(jsonBody(MailInviteResponse(folder, response))) }) { }
    }

    suspend fun send(mail: OutgoingMail, displayName: String) {
        call(url("send"), { post(form(mail, displayName)) }) { }
    }

    suspend fun saveDraft(mail: OutgoingMail, displayName: String) {
        call(url("drafts"), { post(form(mail, displayName)) }) { }
    }

    private fun form(mail: OutgoingMail, displayName: String): RequestBody {
        val form = MultipartBody.Builder().setType(MultipartBody.FORM)
            .addFormDataPart("To", mail.to)
            .addFormDataPart("Cc", mail.cc)
            .addFormDataPart("Bcc", mail.bcc)
            .addFormDataPart("Subject", mail.subject)
            .addFormDataPart("BodyHtml", mail.bodyHtml.ifBlank { "<p></p>" })
            .addFormDataPart("displayName", displayName)
        if (mail.sourceUid != null && mail.sourceFolder != null) {
            val mode = when (mail.mode) {
                ComposeMode.Forward -> "forward"
                ComposeMode.Draft -> "draft"
                ComposeMode.Reply, ComposeMode.ReplyAll -> "reply"
                ComposeMode.New -> null
            }
            if (mode != null) form.addFormDataPart("Mode", mode)
            form.addFormDataPart("SourceFolder", mail.sourceFolder)
            form.addFormDataPart("SourceUid", mail.sourceUid.toString())
        }
        mail.removedAttachments.forEach { form.addFormDataPart("RemovedAttachments", it.toString()) }
        mail.draftUid?.let { form.addFormDataPart("DraftUid", it.toString()) }
        mail.files.forEach { form.addFormDataPart("Attachments", it.name, it.body) }
        return form.build()
    }

    // ---- project emails ----

    suspend fun projectFolders(): ProjectMailFolders =
        get(url("project-mail")) { AppJson.decodeFromString(ProjectMailFolders.serializer(), it) }

    suspend fun projectMessages(projectId: String, state: String, page: Int, search: String?): ProjectMailPage =
        get(url("project-mail", projectId, "messages") {
            addQueryParameter("state", state)
            addQueryParameter("page", page.toString())
            if (!search.isNullOrBlank()) addQueryParameter("q", search.trim())
        }) { AppJson.decodeFromString(ProjectMailPage.serializer(), it) }

    suspend fun projectMessage(projectId: String, state: String, file: String, showImages: Boolean): MailMessage =
        get(url("project-mail", projectId, "messages", file) {
            addQueryParameter("state", state)
            if (showImages) addQueryParameter("showImages", "true")
        }) { AppJson.decodeFromString(MailMessage.serializer(), it) }

    /** Moves a project email between its open and Closed folders (team positions ending in 1–3). */
    suspend fun moveProjectMessage(projectId: String, file: String, from: String, to: String) {
        call(url("project-mail", projectId, "messages", file, "move"), { post(jsonBody(ProjectMailMoveRequest(from, to))) }) { }
    }

    // ---- attachments ----

    /** Downloads attachment [index] of [ref] into [target] (overwritten). */
    suspend fun downloadAttachment(ref: MailRef, index: Int, target: File) {
        val url = when (ref) {
            is MailRef.Mailbox -> url("messages/${ref.uid}/attachments/$index") { addQueryParameter("folder", ref.folder) }
            is MailRef.Project -> url("project-mail", ref.projectId, "messages", ref.file, "attachments", index.toString()) {
                addQueryParameter("state", ref.state)
            }
        }
        call(url, { get() }) { response ->
            target.parentFile?.mkdirs()
            val tmp = File(target.path + ".part")
            response.body!!.byteStream().use { input -> tmp.outputStream().use { input.copyTo(it) } }
            if (!tmp.renameTo(target)) {
                tmp.copyTo(target, overwrite = true)
                tmp.delete()
            }
        }
    }

    // ---- plumbing ----

    private fun url(vararg segments: String, query: HttpUrl.Builder.() -> Unit = {}): HttpUrl = dash.url("my-emails", *segments, query = query)

    private suspend fun <T> get(url: HttpUrl, parse: (String) -> T): T = dash.get(url, parse)

    private suspend fun <T> call(url: HttpUrl, setup: Request.Builder.() -> Request.Builder, read: (Response) -> T): T =
        dash.call(url, setup, read)
}
