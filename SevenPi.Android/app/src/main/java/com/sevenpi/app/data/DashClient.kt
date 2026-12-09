package com.sevenpi.app.data

import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext
import okhttp3.HttpUrl
import okhttp3.HttpUrl.Companion.toHttpUrl
import okhttp3.OkHttpClient
import okhttp3.Request
import okhttp3.Response

/**
 * Calls to the web dashboard API (/dash/api) with the dashboard session token. Signs in again once
 * when the token was refused (or is missing because the web sign-in failed at the time).
 */
class DashClient(
    private val http: OkHttpClient,
    private val sessions: SessionManager,
    serverUrl: String,
) {
    private val apiBase = "$serverUrl/dash/api"

    /**
     * Builds `/dash/api/<area>/...`. [segments] is either one relative path ("messages/12") or path
     * segments that are escaped one by one.
     */
    fun url(area: String, vararg segments: String, query: HttpUrl.Builder.() -> Unit = {}): HttpUrl {
        val builder = "$apiBase/$area".toHttpUrl().newBuilder()
        if (segments.size == 1) builder.addPathSegments(segments[0]) else segments.forEach { builder.addPathSegment(it) }
        return builder.apply(query).build()
    }

    suspend fun <T> get(url: HttpUrl, parse: (String) -> T): T = call(url, { get() }) { parse(it.body!!.string()) }

    // Response bodies are read inside [read], which is network I/O: keep it off the main thread.
    suspend fun <T> call(url: HttpUrl, setup: Request.Builder.() -> Request.Builder, read: (Response) -> T): T =
        withContext(Dispatchers.IO) { callOnIo(url, setup, read) }

    private suspend fun <T> callOnIo(url: HttpUrl, setup: Request.Builder.() -> Request.Builder, read: (Response) -> T): T {
        var session = sessions.current ?: throw ApiException(401, "You're signed out.")
        if (session.dashToken == null) session = sessions.refreshDash(null) ?: throw notSignedIn()
        repeat(2) { attempt ->
            val token = session.dashToken ?: throw notSignedIn()
            val request = Request.Builder().url(url).bearer(token).setup().build()
            http.newCall(request).await().use { response ->
                if (response.code == 401 && attempt == 0) {
                    session = sessions.refreshDash(token) ?: throw notSignedIn()
                    return@use
                }
                if (!response.isSuccessful) throw response.toApiException()
                return read(response)
            }
        }
        throw notSignedIn()
    }

    private fun notSignedIn() = ApiException(401, "Couldn't sign in to the 7Pi dashboard. Try again shortly.")
}
