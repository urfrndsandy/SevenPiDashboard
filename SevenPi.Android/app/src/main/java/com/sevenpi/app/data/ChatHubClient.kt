package com.sevenpi.app.data

import android.util.Log
import com.google.gson.JsonElement
import com.microsoft.signalr.Action1
import com.microsoft.signalr.Action2
import com.microsoft.signalr.HubConnection
import com.microsoft.signalr.HubConnectionBuilder
import com.microsoft.signalr.HubConnectionState
import io.reactivex.rxjava3.core.Single
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.delay
import kotlinx.coroutines.flow.MutableSharedFlow
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.SharedFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asSharedFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.launch
import kotlinx.coroutines.rx3.await
import kotlinx.coroutines.sync.Mutex
import kotlinx.coroutines.sync.withLock
import kotlinx.serialization.KSerializer
import kotlinx.serialization.builtins.ListSerializer
import kotlinx.serialization.builtins.serializer

/** Something the chat server pushed over the live connection. */
sealed interface HubEvent {
    data class MessageReceived(val message: ChatMessage) : HubEvent
    data class MessageEdited(val edit: MessageEdit) : HubEvent
    data class ConversationChanged(val conversationId: String) : HubEvent
    data class ReceiptChanged(val conversationId: String) : HubEvent
    data class TypingStarted(val event: TypingEvent) : HubEvent
    data class TypingStopped(val event: TypingEvent) : HubEvent
    data class Buzz(val event: BuzzEvent) : HubEvent
    data object Reconnected : HubEvent
}

enum class ConnectionState { Disconnected, Connecting, Connected }

/**
 * The SignalR connection to /hubs/chat. The Java client has no automatic reconnect, so this keeps
 * the connection up itself (with backoff) while [start] is in effect, and re-signs-in when the
 * server rejects the token.
 */
class ChatHubClient(
    private val sessions: SessionManager,
    private val serverUrl: String,
    private val scope: CoroutineScope,
) {
    private val _events = MutableSharedFlow<HubEvent>(extraBufferCapacity = 256)
    val events: SharedFlow<HubEvent> = _events.asSharedFlow()

    private val _state = MutableStateFlow(ConnectionState.Disconnected)
    val state: StateFlow<ConnectionState> = _state.asStateFlow()

    /** Employee id -> "online" / "away"; anyone missing is offline. */
    private val _presence = MutableStateFlow<Map<String, String>>(emptyMap())
    val presence: StateFlow<Map<String, String>> = _presence.asStateFlow()

    private var connection: HubConnection? = null
    private var keepAlive: Job? = null
    private val lock = Mutex()
    private var wanted = false
    private var away = false

    fun start() {
        wanted = true
        if (keepAlive?.isActive == true) return
        keepAlive = scope.launch(Dispatchers.IO) {
            var backoffMs = 1_000L
            while (wanted) {
                val connected = runCatching { connectOnce() }.onFailure { Log.w(TAG, "Chat connection failed: ${it.message}") }.isSuccess
                if (connected) {
                    backoffMs = 1_000L
                    // Wait here until the connection drops.
                    while (wanted && connection?.connectionState == HubConnectionState.CONNECTED) delay(1_000)
                }
                if (!wanted) break
                _state.value = ConnectionState.Connecting
                delay(backoffMs)
                backoffMs = (backoffMs * 2).coerceAtMost(30_000)
            }
        }
    }

    fun stop() {
        wanted = false
        keepAlive?.cancel()
        keepAlive = null
        scope.launch(Dispatchers.IO) {
            lock.withLock {
                runCatching { connection?.stop()?.blockingAwait() }
                connection = null
            }
            _state.value = ConnectionState.Disconnected
        }
    }

    /** Sends a message; throws with the server's message (e.g. not a member) if it was refused. */
    suspend fun sendMessage(conversationId: String, body: String) = invoke("SendMessage", conversationId, body)

    suspend fun editMessage(conversationId: String, messageId: Long, body: String) = invoke("EditMessage", conversationId, messageId, body)

    suspend fun buzz(conversationId: String): BuzzResult {
        val hub = connected()
        val result = hub.invoke(JsonElement::class.java, "Buzz", conversationId).await()
        return AppJson.decodeFromString(BuzzResult.serializer(), result.toString())
    }

    fun startTyping(conversationId: String) = fireAndForget("StartTyping", conversationId)
    fun stopTyping(conversationId: String) = fireAndForget("StopTyping", conversationId)

    /** The app went to the background (away) or came back. */
    fun setAway(isAway: Boolean) {
        away = isAway
        fireAndForget("SetAway", isAway)
    }

    fun joinConversation(conversationId: String) = fireAndForget("JoinConversation", conversationId)

    // ---- connection ----

    private suspend fun connectOnce() = lock.withLock {
        if (sessions.current == null) throw IllegalStateException("signed out")
        _state.value = ConnectionState.Connecting
        runCatching { connection?.stop()?.blockingAwait() }

        val hub = HubConnectionBuilder.create("$serverUrl/hubs/chat")
            .withAccessTokenProvider(Single.defer { Single.just(sessions.current?.chatToken.orEmpty()) })
            .build()
        register(hub)
        hub.onClosed { error -> if (error != null) Log.i(TAG, "Chat connection closed: ${error.message}") }

        try {
            hub.start().await()
        } catch (e: Exception) {
            // A rejected token shows up as a failed negotiate (401): sign in again, then retry.
            if (e.message?.contains("401") == true) sessions.refresh(sessions.current?.chatToken)
            throw e
        }
        connection = hub
        _state.value = ConnectionState.Connected
        if (away) fireAndForget("SetAway", true)
        _events.tryEmit(HubEvent.Reconnected)
    }

    private fun register(hub: HubConnection) {
        on(hub, "MessageReceived", ChatMessage.serializer()) { _events.tryEmit(HubEvent.MessageReceived(it)) }
        on(hub, "MessageEdited", MessageEdit.serializer()) { _events.tryEmit(HubEvent.MessageEdited(it)) }
        on(hub, "TypingChanged", TypingEvent.serializer()) { _events.tryEmit(HubEvent.TypingStarted(it)) }
        on(hub, "TypingStopped", TypingEvent.serializer()) { _events.tryEmit(HubEvent.TypingStopped(it)) }
        on(hub, "Buzz", BuzzEvent.serializer()) { _events.tryEmit(HubEvent.Buzz(it)) }
        on(hub, "ReadReceipt", ConversationRef.serializer()) { _events.tryEmit(HubEvent.ReceiptChanged(it.conversationId)) }
        on(hub, "DeliveryReceipt", ConversationRef.serializer()) { _events.tryEmit(HubEvent.ReceiptChanged(it.conversationId)) }
        hub.on("ConversationChanged", Action1<String> { _events.tryEmit(HubEvent.ConversationChanged(it)) }, String::class.java)

        val ids = ListSerializer(String.serializer())
        on(hub, "PresenceSnapshot", ids) { online -> _presence.value = online.associateWith { "online" } }
        on(hub, "AwaySnapshot", ids) { awayIds ->
            _presence.value = _presence.value.toMutableMap().apply { awayIds.forEach { put(it, "away") } }
        }
        hub.on("PresenceStatusChanged", Action2<String, String> { id, status ->
            _presence.value = _presence.value.toMutableMap().apply { if (status == "offline") remove(id) else put(id, status) }
        }, String::class.java, String::class.java)
    }

    /** Hub arguments arrive as Gson trees; they are re-read with the app's own models. */
    private fun <T> on(hub: HubConnection, name: String, serializer: KSerializer<T>, handler: (T) -> Unit) {
        hub.on(name, Action1<JsonElement> { element ->
            runCatching { AppJson.decodeFromString(serializer, element.toString()) }
                .onSuccess(handler)
                .onFailure { Log.w(TAG, "Could not read $name: ${it.message}") }
        }, JsonElement::class.java)
    }

    private fun connected(): HubConnection =
        connection?.takeIf { it.connectionState == HubConnectionState.CONNECTED }
            ?: throw ApiException(0, "Not connected to chat. Check your connection and try again.")

    private suspend fun invoke(method: String, vararg args: Any) {
        try {
            connected().invoke(method, *args).await()
        } catch (e: ApiException) {
            throw e
        } catch (e: Exception) {
            throw ApiException(0, e.message?.substringAfter("HubException: ")?.takeIf { it.isNotBlank() } ?: "Chat didn't accept that. Try again.")
        }
    }

    private fun fireAndForget(method: String, vararg args: Any) {
        val hub = connection?.takeIf { it.connectionState == HubConnectionState.CONNECTED } ?: return
        runCatching { hub.send(method, *args) }
    }

    @kotlinx.serialization.Serializable
    private data class ConversationRef(val conversationId: String)

    private companion object {
        const val TAG = "SevenPiHub"
    }
}
