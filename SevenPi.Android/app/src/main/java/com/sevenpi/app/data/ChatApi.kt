package com.sevenpi.app.data

import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext
import kotlinx.serialization.builtins.ListSerializer
import okhttp3.HttpUrl.Companion.toHttpUrl
import okhttp3.MediaType.Companion.toMediaTypeOrNull
import okhttp3.MultipartBody
import okhttp3.OkHttpClient
import okhttp3.Request
import okhttp3.RequestBody
import okhttp3.Response
import java.io.File

/** REST calls to the 7Pi Chat service. Every call signs in again once if the token was rejected. */
class ChatApi(
    private val http: OkHttpClient,
    private val sessions: SessionManager,
    private val serverUrl: String,
) {
    suspend fun conversations(): List<Conversation> =
        getJson("/api/chat/conversations") { AppJson.decodeFromString(ListSerializer(Conversation.serializer()), it) }

    /** Newest page of messages, or the page before [beforeMessageId]; returned oldest first. */
    suspend fun messages(conversationId: String, beforeMessageId: Long? = null): List<ChatMessage> {
        val url = "$serverUrl/api/chat/conversations/$conversationId/messages".toHttpUrl().newBuilder()
            .apply { if (beforeMessageId != null) addQueryParameter("beforeMessageId", beforeMessageId.toString()) }
            .build().toString()
        return getJsonUrl(url) { AppJson.decodeFromString(ListSerializer(ChatMessage.serializer()), it) }
            .sortedBy { it.id }
    }

    suspend fun searchUsers(query: String): List<DirectoryUser> {
        val url = "$serverUrl/api/chat/users".toHttpUrl().newBuilder().addQueryParameter("query", query).build().toString()
        return getJsonUrl(url) { AppJson.decodeFromString(ListSerializer(DirectoryUser.serializer()), it) }
    }

    suspend fun createConversation(isGroup: Boolean, title: String?, memberIds: List<String>): String =
        send("/api/chat/conversations", { post(jsonBody(CreateConversationRequest(isGroup, title, memberIds))) }) {
            AppJson.decodeFromString<CreateConversationResponse>(it).conversationId
        }

    suspend fun markRead(conversationId: String, lastMessageId: Long) {
        send("/api/chat/conversations/$conversationId/read", { post(jsonBody(MarkReadRequest(lastMessageId))) }) { }
    }

    suspend fun sendAttachment(conversationId: String, fileName: String, contentType: String?, body: RequestBody, caption: String): ChatMessage =
        send("/api/chat/conversations/$conversationId/attachments", {
            post(
                MultipartBody.Builder().setType(MultipartBody.FORM)
                    .addFormDataPart("caption", caption)
                    .addFormDataPart("file", fileName, body)
                    .build()
            )
        }) { AppJson.decodeFromString(ChatMessage.serializer(), it) }

    /** Downloads an attachment into [target] (overwritten). */
    suspend fun download(attachmentId: String, target: File) {
        call("/api/chat/attachments/$attachmentId", { get() }) { response ->
            target.parentFile?.mkdirs()
            val tmp = File(target.path + ".part")
            response.body!!.byteStream().use { input -> tmp.outputStream().use { input.copyTo(it) } }
            if (!tmp.renameTo(target)) {
                tmp.copyTo(target, overwrite = true)
                tmp.delete()
            }
        }
    }

    fun attachmentUrl(attachmentId: String) = "$serverUrl/api/chat/attachments/$attachmentId"

    // ---- plumbing ----

    private suspend fun <T> getJson(path: String, parse: (String) -> T): T = getJsonUrl(serverUrl + path, parse)

    private suspend fun <T> getJsonUrl(url: String, parse: (String) -> T): T =
        callUrl(url, { get() }) { parse(it.body!!.string()) }

    private suspend fun <T> send(path: String, setup: Request.Builder.() -> Request.Builder, parse: (String) -> T): T =
        call(path, setup) { parse(it.body?.string().orEmpty()) }

    private suspend fun <T> call(path: String, setup: Request.Builder.() -> Request.Builder, read: (Response) -> T): T =
        callUrl(serverUrl + path, setup, read)

    // Response bodies are read inside [read], which is network I/O: keep it off the main thread.
    private suspend fun <T> callUrl(url: String, setup: Request.Builder.() -> Request.Builder, read: (Response) -> T): T =
        withContext(Dispatchers.IO) { callUrlOnIo(url, setup, read) }

    private suspend fun <T> callUrlOnIo(url: String, setup: Request.Builder.() -> Request.Builder, read: (Response) -> T): T {
        var session = sessions.current ?: throw ApiException(401, "You're signed out.")
        repeat(2) { attempt ->
            val request = Request.Builder().url(url).bearer(session.chatToken).setup().build()
            http.newCall(request).await().use { response ->
                if (response.code == 401 && attempt == 0) {
                    session = sessions.refresh(session.chatToken) ?: throw ApiException(401, "Your sign-in has expired. Sign in again.")
                    return@use
                }
                if (!response.isSuccessful) throw ApiException(response.code, response.errorText())
                return read(response)
            }
        }
        throw ApiException(401, "Your sign-in has expired. Sign in again.")
    }
}

fun String?.toMediaTypeOrDefault() = (this ?: "application/octet-stream").toMediaTypeOrNull()
