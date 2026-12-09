package com.sevenpi.app.data

import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Job
import kotlinx.coroutines.delay
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.flow.update
import kotlinx.coroutines.launch
import okhttp3.RequestBody

/** What one chat screen shows. */
data class ConversationMessages(
    val messages: List<ChatMessage> = emptyList(),
    val loading: Boolean = false,
    val reachedStart: Boolean = false,
    val error: String? = null,
)

/** Callbacks for things the user should notice while not looking at that chat. */
interface ChatAlerts {
    fun newMessage(message: ChatMessage, conversationTitle: String)
    fun buzz(event: BuzzEvent)
    fun clear(conversationId: String)
}

/**
 * The app's chat state, shared by all screens: conversation list, loaded messages, typing and
 * presence. Kept up to date by the live connection; REST is used for loading and catching up.
 */
class ChatRepository(
    private val api: ChatApi,
    private val hub: ChatHubClient,
    private val sessions: SessionManager,
    private val scope: CoroutineScope,
    private val alerts: ChatAlerts,
) {
    private val _conversations = MutableStateFlow<List<Conversation>>(emptyList())
    val conversations: StateFlow<List<Conversation>> = _conversations.asStateFlow()

    private val _conversationsError = MutableStateFlow<String?>(null)
    val conversationsError: StateFlow<String?> = _conversationsError.asStateFlow()

    private val _messages = MutableStateFlow<Map<String, ConversationMessages>>(emptyMap())
    val messages: StateFlow<Map<String, ConversationMessages>> = _messages.asStateFlow()

    /** Conversation id -> names of people typing there now. */
    private val _typing = MutableStateFlow<Map<String, Map<String, String>>>(emptyMap())
    val typing: StateFlow<Map<String, Map<String, String>>> = _typing.asStateFlow()

    val presence get() = hub.presence
    val connection get() = hub.state

    /** The chat on screen right now (null when none, or when the app is in the background). */
    @Volatile var visibleConversationId: String? = null
        private set
    @Volatile private var appVisible = true
    private var openConversationId: String? = null

    private var listRefresh: Job? = null
    private val receiptRefresh = mutableMapOf<String, Job>()
    private val typingExpiry = mutableMapOf<String, Job>()

    init {
        scope.launch { hub.events.collect(::handle) }
    }

    val myId: String? get() = sessions.current?.user?.employeeId

    fun conversation(id: String) = _conversations.value.firstOrNull { it.id == id }

    // ---- screens ----

    fun setAppVisible(visible: Boolean) {
        appVisible = visible
        updateVisible()
        hub.setAway(!visible)
    }

    fun openConversation(id: String?) {
        openConversationId = id
        updateVisible()
    }

    private fun updateVisible() {
        visibleConversationId = openConversationId.takeIf { appVisible }
        visibleConversationId?.let { id ->
            alerts.clear(id)
            markLatestRead(id)
        }
    }

    suspend fun refreshConversations() {
        try {
            _conversations.value = api.conversations().sortedByDescending { parseUtc(it.lastMessageAtUtc) }
            _conversationsError.value = null
        } catch (e: Exception) {
            _conversationsError.value = e.message ?: "Couldn't load chats."
        }
    }

    suspend fun loadLatest(conversationId: String) {
        _messages.update { it + (conversationId to (it[conversationId] ?: ConversationMessages()).copy(loading = true, error = null)) }
        try {
            val page = api.messages(conversationId)
            _messages.update { all ->
                val existing = all[conversationId]?.messages.orEmpty()
                all + (conversationId to ConversationMessages(
                    messages = merge(existing, page),
                    reachedStart = all[conversationId]?.reachedStart == true || page.isEmpty(),
                ))
            }
            markLatestRead(conversationId)
        } catch (e: Exception) {
            _messages.update { it + (conversationId to (it[conversationId] ?: ConversationMessages()).copy(loading = false, error = e.message)) }
        }
    }

    suspend fun loadOlder(conversationId: String) {
        val current = _messages.value[conversationId] ?: return
        if (current.loading || current.reachedStart) return
        val oldest = current.messages.firstOrNull()?.id ?: return loadLatest(conversationId)
        _messages.update { it + (conversationId to current.copy(loading = true)) }
        try {
            val page = api.messages(conversationId, beforeMessageId = oldest)
            _messages.update { all ->
                val now = all[conversationId] ?: ConversationMessages()
                all + (conversationId to now.copy(messages = merge(now.messages, page), loading = false, reachedStart = page.isEmpty()))
            }
        } catch (e: Exception) {
            _messages.update { it + (conversationId to current.copy(loading = false, error = e.message)) }
        }
    }

    suspend fun send(conversationId: String, text: String) {
        hub.sendMessage(conversationId, text)
    }

    suspend fun edit(conversationId: String, messageId: Long, text: String) {
        hub.editMessage(conversationId, messageId, text)
    }

    suspend fun sendFile(conversationId: String, fileName: String, contentType: String?, body: RequestBody, caption: String) {
        val message = api.sendAttachment(conversationId, fileName, contentType, body, caption)
        addMessage(message) // the live echo is merged by id, so this cannot duplicate it
    }

    suspend fun buzz(conversationId: String) = hub.buzz(conversationId)

    suspend fun startDirectChat(employeeId: String): String {
        val id = api.createConversation(isGroup = false, title = null, memberIds = listOf(employeeId))
        refreshConversations()
        return id
    }

    suspend fun startGroupChat(title: String, memberIds: List<String>): String {
        val id = api.createConversation(isGroup = true, title = title, memberIds = memberIds)
        refreshConversations()
        return id
    }

    suspend fun searchPeople(query: String) = api.searchUsers(query)

    fun typing(conversationId: String, active: Boolean) {
        if (active) hub.startTyping(conversationId) else hub.stopTyping(conversationId)
    }

    fun clear() {
        _conversations.value = emptyList()
        _messages.value = emptyMap()
        _typing.value = emptyMap()
    }

    // ---- live events ----

    private fun handle(event: HubEvent) {
        when (event) {
            is HubEvent.MessageReceived -> onMessage(event.message)
            is HubEvent.MessageEdited -> _messages.update { all ->
                val conv = all[event.edit.conversationId] ?: return@update all
                all + (event.edit.conversationId to conv.copy(messages = conv.messages.map {
                    if (it.id == event.edit.messageId) it.copy(body = event.edit.body, editedAtUtc = event.edit.editedAtUtc ?: it.sentAtUtc) else it
                }))
            }
            is HubEvent.ConversationChanged -> {
                hub.joinConversation(event.conversationId)
                scheduleListRefresh()
            }
            is HubEvent.ReceiptChanged -> scheduleReceiptRefresh(event.conversationId)
            is HubEvent.TypingStarted -> setTyping(event.event, true)
            is HubEvent.TypingStopped -> setTyping(event.event, false)
            is HubEvent.Buzz -> alerts.buzz(event.event)
            HubEvent.Reconnected -> scope.launch {
                refreshConversations()
                openConversationId?.let { loadLatest(it) }
            }
        }
    }

    private fun onMessage(message: ChatMessage) {
        addMessage(message)
        setTyping(TypingEvent(message.conversationId, message.senderEmployeeId), false)
        val mine = message.senderEmployeeId == myId
        if (!mine) {
            if (visibleConversationId == message.conversationId) {
                markLatestRead(message.conversationId)
            } else {
                val title = conversation(message.conversationId)?.title?.takeIf { it.isNotBlank() } ?: message.senderDisplayName
                alerts.newMessage(message, title)
            }
        }
        // Update the list's last message / unread count straight away, then catch up from the server.
        _conversations.update { list ->
            val updated = list.map {
                if (it.id != message.conversationId) it else it.copy(
                    lastMessage = message.body.ifBlank { message.attachmentName ?: "" },
                    lastMessageAtUtc = message.sentAtUtc,
                    unreadCount = if (mine || visibleConversationId == it.id) it.unreadCount else it.unreadCount + 1,
                )
            }
            updated.sortedByDescending { parseUtc(it.lastMessageAtUtc) }
        }
        if (conversation(message.conversationId) == null) scheduleListRefresh()
    }

    private fun addMessage(message: ChatMessage) {
        _messages.update { all ->
            val conv = all[message.conversationId] ?: return@update all // not loaded yet: loaded when opened
            all + (message.conversationId to conv.copy(messages = merge(conv.messages, listOf(message))))
        }
    }

    private fun markLatestRead(conversationId: String) {
        val latest = _messages.value[conversationId]?.messages?.lastOrNull() ?: return
        val conv = conversation(conversationId)
        if (conv != null && conv.unreadCount == 0 && conv.lastReadMessageId >= latest.id) return
        _conversations.update { list -> list.map { if (it.id == conversationId) it.copy(unreadCount = 0, lastReadMessageId = latest.id) else it } }
        scope.launch { runCatching { api.markRead(conversationId, latest.id) } }
    }

    private fun setTyping(event: TypingEvent, active: Boolean) {
        val key = event.conversationId + "|" + event.employeeId
        typingExpiry.remove(key)?.cancel()
        _typing.update { all ->
            val people = all[event.conversationId].orEmpty().toMutableMap()
            if (active) people[event.employeeId] = event.displayName else people.remove(event.employeeId)
            all + (event.conversationId to people)
        }
        if (active) {
            // A "stopped typing" can be lost when someone's connection drops; forget them after a while.
            typingExpiry[key] = scope.launch {
                delay(8_000)
                setTyping(event, false)
            }
        }
    }

    private fun scheduleListRefresh() {
        listRefresh?.cancel()
        listRefresh = scope.launch {
            delay(400)
            refreshConversations()
        }
    }

    /** Read/delivered ticks changed: reload the newest page of that chat (if it's loaded) to get the new counts. */
    private fun scheduleReceiptRefresh(conversationId: String) {
        if (_messages.value[conversationId] == null) return
        receiptRefresh.remove(conversationId)?.cancel()
        receiptRefresh[conversationId] = scope.launch {
            delay(600)
            runCatching { api.messages(conversationId) }.onSuccess { page ->
                _messages.update { all ->
                    val conv = all[conversationId] ?: return@update all
                    all + (conversationId to conv.copy(messages = merge(conv.messages, page)))
                }
            }
        }
    }

    private fun merge(existing: List<ChatMessage>, incoming: List<ChatMessage>): List<ChatMessage> {
        if (incoming.isEmpty()) return existing
        val byId = LinkedHashMap<Long, ChatMessage>(existing.size + incoming.size)
        existing.forEach { byId[it.id] = it }
        incoming.forEach { byId[it.id] = it }
        return byId.values.sortedBy { it.id }
    }
}
