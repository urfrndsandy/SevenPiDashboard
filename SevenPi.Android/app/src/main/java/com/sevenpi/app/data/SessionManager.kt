package com.sevenpi.app.data

import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.async
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.sync.Mutex
import kotlinx.coroutines.sync.withLock
import kotlinx.coroutines.withContext
import okhttp3.OkHttpClient
import okhttp3.Request
import okhttp3.RequestBody.Companion.toRequestBody
import java.io.IOException

/** Who is signed in. [dashToken] is null when only chat could be signed in to. */
data class Session(
    val user: ChatUser,
    val chatToken: String,
    val dashToken: String?,
    val teamPosition: String?,
) {
    /** The part of the team position after the team letter: "1" for T1, "2" for S2. */
    val rank: String get() = teamPosition?.trim()?.drop(1)?.trim().orEmpty()

    /** Email is for team positions ranked 1 and 2 (T1, T2, S1, S2, …) for now. */
    val canUseEmail: Boolean get() = rank == "1" || rank == "2"
}

/**
 * Signs in to both backends with one name and password, keeps the tokens, and signs in again
 * quietly when a token stops working (the chat service forgets sign-ins when it restarts).
 */
class SessionManager(
    private val http: OkHttpClient,
    private val store: SecureStore,
    private val serverUrl: String,
) {
    private val _session = MutableStateFlow(restore())
    val session: StateFlow<Session?> = _session.asStateFlow()

    private val refreshLock = Mutex()

    val current: Session? get() = _session.value

    /** Signs in to chat (required) and the web dashboard (best effort). Throws with a readable message. */
    suspend fun signIn(userName: String, password: String) {
        val name = userName.trim()
        val session = authenticate(name, password)
        store.put(KEY_NAME, name)
        store.put(KEY_PASSWORD, password)
        save(session)
        _session.value = session
    }

    /**
     * Called when a request was refused with 401. Signs in again once with the saved credentials,
     * however many requests failed at the same moment. Returns the new session, or null when the
     * saved password no longer works (then the user is signed out).
     */
    suspend fun refresh(rejectedChatToken: String?): Session? =
        refreshWhen { now -> rejectedChatToken == null || now.chatToken == rejectedChatToken }

    /**
     * Same as [refresh], for a web dashboard token that was refused (or is missing because the web
     * sign-in failed at the time).
     */
    suspend fun refreshDash(rejectedDashToken: String?): Session? =
        refreshWhen { now -> now.dashToken == null || now.dashToken == rejectedDashToken }

    private suspend fun refreshWhen(stillStale: (Session) -> Boolean): Session? = refreshLock.withLock {
        val now = _session.value ?: return null
        if (!stillStale(now)) return now // someone else already refreshed
        val name = store.get(KEY_NAME)
        val password = store.get(KEY_PASSWORD)
        if (name == null || password == null) {
            signOutLocal()
            return null
        }
        return try {
            authenticate(name, password).also {
                save(it)
                _session.value = it
            }
        } catch (e: ApiException) {
            if (e.status == 401) signOutLocal() // password changed elsewhere
            null
        } catch (_: IOException) {
            null // offline: keep the session and try again later
        }
    }

    /** Tells both servers to forget the tokens, then forgets everything on the phone. */
    suspend fun signOut() {
        val session = _session.value
        signOutLocal()
        if (session == null) return
        withContext(Dispatchers.IO) {
            runCatching {
                http.newCall(Request.Builder().url("$serverUrl/api/auth/logout").bearer(session.chatToken)
                    .post(ByteArray(0).toRequestBody()).build()).execute().close()
            }
            if (session.dashToken != null) runCatching {
                http.newCall(Request.Builder().url("$serverUrl/dash/api/Auth/logout").bearer(session.dashToken)
                    .post(ByteArray(0).toRequestBody()).build()).execute().close()
            }
        }
    }

    private fun signOutLocal() {
        store.clear()
        _session.value = null
    }

    /** Both sign-ins run on the I/O pool: reading a response body is network I/O, which Android forbids on the main thread. */
    private suspend fun authenticate(name: String, password: String): Session = withContext(Dispatchers.IO) {
        val dash = async { runCatching { dashSignIn(name, password) }.getOrNull() }
        val chat = chatSignIn(name, password)
        val dashUser = dash.await()
        Session(
            user = chat.user,
            chatToken = chat.accessToken,
            dashToken = dashUser?.sessionToken,
            teamPosition = dashUser?.teamposition,
        )
    }

    private suspend fun chatSignIn(name: String, password: String): ChatLoginResponse {
        val request = Request.Builder().url("$serverUrl/api/auth/login")
            .post(jsonBody(ChatLoginRequest(name, password))).build()
        http.newCall(request).await().use { response ->
            if (response.code == 401) throw ApiException(401, "Wrong email or password.")
            if (!response.isSuccessful) throw ApiException(response.code, response.errorText())
            return AppJson.decodeFromString(response.body!!.string())
        }
    }

    private suspend fun dashSignIn(name: String, password: String): DashUser? {
        val request = Request.Builder().url("$serverUrl/dash/api/Auth/login")
            .post(jsonBody(DashLoginRequest(name, password))).build()
        http.newCall(request).await().use { response ->
            if (!response.isSuccessful) return null
            val parsed = AppJson.decodeFromString<DashLoginResponse>(response.body!!.string())
            return parsed.user?.takeIf { parsed.success && !it.sessionToken.isNullOrBlank() }
        }
    }

    private fun save(session: Session) {
        store.put(KEY_SESSION, AppJson.encodeToString(StoredSession.serializer(), StoredSession(
            session.user.employeeId, session.user.displayName, session.user.emailAddress,
            session.chatToken, session.dashToken, session.teamPosition)))
    }

    private fun restore(): Session? {
        val raw = store.get(KEY_SESSION) ?: return null
        return runCatching {
            val s = AppJson.decodeFromString(StoredSession.serializer(), raw)
            Session(ChatUser(s.employeeId, s.displayName, s.email), s.chatToken, s.dashToken, s.teamPosition)
        }.getOrNull()
    }

    @kotlinx.serialization.Serializable
    private data class StoredSession(
        val employeeId: String,
        val displayName: String,
        val email: String,
        val chatToken: String,
        val dashToken: String?,
        val teamPosition: String?,
    )

    private companion object {
        const val KEY_NAME = "name"
        const val KEY_PASSWORD = "password"
        const val KEY_SESSION = "session"
    }
}
