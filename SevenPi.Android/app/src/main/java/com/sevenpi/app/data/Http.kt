package com.sevenpi.app.data

import kotlinx.coroutines.suspendCancellableCoroutine
import kotlinx.serialization.encodeToString
import kotlinx.serialization.json.Json
import okhttp3.Call
import okhttp3.Callback
import okhttp3.MediaType.Companion.toMediaType
import okhttp3.Request
import okhttp3.RequestBody
import okhttp3.RequestBody.Companion.toRequestBody
import okhttp3.Response
import java.io.IOException
import java.time.Instant
import java.time.LocalDateTime
import java.time.ZoneOffset
import kotlin.coroutines.resume
import kotlin.coroutines.resumeWithException

val AppJson = Json {
    ignoreUnknownKeys = true
    explicitNulls = false
    coerceInputValues = true
}

val JsonMediaType = "application/json; charset=utf-8".toMediaType()

inline fun <reified T> jsonBody(value: T): RequestBody = AppJson.encodeToString(value).toRequestBody(JsonMediaType)

/** Thrown for any non-success HTTP answer; [message] is the server's own text where it sent one. */
class ApiException(val status: Int, message: String) : IOException(message)

/** Runs an OkHttp call without blocking the calling coroutine; cancelling the coroutine cancels the call. */
suspend fun Call.await(): Response = suspendCancellableCoroutine { continuation ->
    enqueue(object : Callback {
        override fun onResponse(call: Call, response: Response) = continuation.resume(response)
        override fun onFailure(call: Call, e: IOException) {
            if (!continuation.isCancelled) continuation.resumeWithException(e)
        }
    })
    continuation.invokeOnCancellation { runCatching { cancel() } }
}

/** Reads the error text the server sent ({"message": "..."}), or a plain description of the status. */
fun Response.errorText(): String {
    val raw = runCatching { body?.string() }.getOrNull().orEmpty()
    val serverText = runCatching { AppJson.decodeFromString<ServerMessage>(raw).message }.getOrNull()
    return serverText?.takeIf { it.isNotBlank() } ?: when (code) {
        401 -> "Your sign-in has expired. Sign in again."
        403 -> "You don't have access to that."
        404 -> "Not found."
        429 -> "Too many attempts. Wait a few minutes and try again."
        in 500..599 -> "The server had a problem. Try again shortly."
        else -> "Request failed ($code)."
    }
}

fun Request.Builder.bearer(token: String?): Request.Builder =
    if (token.isNullOrBlank()) this else header("Authorization", "Bearer $token")

/**
 * The chat service sends times either with a zone ("...Z") or, for values read back from MySQL,
 * without one; both are UTC.
 */
fun parseUtc(value: String?): Instant? {
    if (value.isNullOrBlank()) return null
    return runCatching { Instant.parse(value) }.getOrNull()
        ?: runCatching { java.time.OffsetDateTime.parse(value).toInstant() }.getOrNull()
        ?: runCatching { LocalDateTime.parse(value).toInstant(ZoneOffset.UTC) }.getOrNull()
}
