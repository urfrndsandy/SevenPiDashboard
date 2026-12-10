package com.sevenpi.app.ui.conversations

import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.automirrored.filled.Logout
import androidx.compose.material.icons.filled.Edit
import androidx.compose.material.icons.filled.MoreVert
import androidx.compose.material.icons.filled.PrivacyTip
import androidx.compose.material.icons.filled.Refresh
import androidx.compose.material.icons.filled.Search
import androidx.compose.material3.Badge
import androidx.compose.material3.DropdownMenu
import androidx.compose.material3.DropdownMenuItem
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.ExtendedFloatingActionButton
import androidx.compose.material3.HorizontalDivider
import androidx.compose.material3.Icon
import androidx.compose.material3.IconButton
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.Scaffold
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.material3.TopAppBar
import androidx.compose.material3.pulltorefresh.PullToRefreshBox
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalUriHandler
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import com.sevenpi.app.BuildConfig
import com.sevenpi.app.SevenPiApp
import com.sevenpi.app.data.ConnectionState
import com.sevenpi.app.data.Conversation
import com.sevenpi.app.ui.common.Avatar
import com.sevenpi.app.ui.common.shortTime
import kotlinx.coroutines.launch

@OptIn(ExperimentalMaterial3Api::class)
@Composable
fun ConversationsScreen(app: SevenPiApp, onOpen: (String) -> Unit, onNewChat: () -> Unit) {
    val chat = app.chat
    val conversations by chat.conversations.collectAsStateWithLifecycle()
    val error by chat.conversationsError.collectAsStateWithLifecycle()
    val presence by chat.presence.collectAsStateWithLifecycle()
    val connection by chat.connection.collectAsStateWithLifecycle()
    val typing by chat.typing.collectAsStateWithLifecycle()
    val session by app.sessions.session.collectAsStateWithLifecycle()
    val scope = rememberCoroutineScope()
    var refreshing by remember { mutableStateOf(false) }
    var filter by rememberSaveable { mutableStateOf("") }
    var searching by rememberSaveable { mutableStateOf(false) }
    var menu by remember { mutableStateOf(false) }
    val uriHandler = LocalUriHandler.current

    LaunchedEffect(Unit) { chat.refreshConversations() }

    val shown = remember(conversations, filter) {
        val f = filter.trim()
        if (f.isEmpty()) conversations
        else conversations.filter { it.title.contains(f, true) || it.participants.contains(f, true) || it.lastMessage.contains(f, true) }
    }

    Scaffold(
        topBar = {
            TopAppBar(
                title = {
                    if (searching) {
                        OutlinedTextField(
                            value = filter,
                            onValueChange = { filter = it },
                            placeholder = { Text("Search chats") },
                            singleLine = true,
                            modifier = Modifier.fillMaxWidth().padding(end = 8.dp),
                        )
                    } else {
                        Column {
                            Text("Chats", fontWeight = FontWeight.SemiBold)
                            Text(
                                when (connection) {
                                    ConnectionState.Connected -> session?.user?.displayName.orEmpty()
                                    ConnectionState.Connecting -> "Connecting…"
                                    ConnectionState.Disconnected -> "Offline"
                                },
                                style = MaterialTheme.typography.labelMedium,
                                color = MaterialTheme.colorScheme.onSurfaceVariant,
                            )
                        }
                    }
                },
                actions = {
                    IconButton(onClick = { searching = !searching; if (!searching) filter = "" }) {
                        Icon(Icons.Filled.Search, contentDescription = "Search")
                    }
                    Box {
                        IconButton(onClick = { menu = true }) { Icon(Icons.Filled.MoreVert, contentDescription = "More") }
                        DropdownMenu(expanded = menu, onDismissRequest = { menu = false }) {
                            DropdownMenuItem(
                                text = { Text("Refresh") },
                                leadingIcon = { Icon(Icons.Filled.Refresh, null) },
                                onClick = { menu = false; scope.launch { chat.refreshConversations() } },
                            )
                            DropdownMenuItem(
                                text = { Text("Privacy policy") },
                                leadingIcon = { Icon(Icons.Filled.PrivacyTip, null) },
                                onClick = { menu = false; uriHandler.openUri(BuildConfig.PRIVACY_POLICY_URL) },
                            )
                            DropdownMenuItem(
                                text = { Text("Sign out") },
                                leadingIcon = { Icon(Icons.AutoMirrored.Filled.Logout, null) },
                                onClick = { menu = false; scope.launch { app.sessions.signOut() } },
                            )
                        }
                    }
                },
            )
        },
        floatingActionButton = {
            ExtendedFloatingActionButton(
                onClick = onNewChat,
                icon = { Icon(Icons.Filled.Edit, null) },
                text = { Text("New chat") },
            )
        },
    ) { padding ->
        PullToRefreshBox(
            isRefreshing = refreshing,
            onRefresh = {
                scope.launch {
                    refreshing = true
                    chat.refreshConversations()
                    refreshing = false
                }
            },
            modifier = Modifier.fillMaxSize().padding(padding),
        ) {
            when {
                shown.isEmpty() && error != null -> Message(error!!) { scope.launch { chat.refreshConversations() } }
                shown.isEmpty() && filter.isNotBlank() -> Message("No chats match \"$filter\".", null)
                shown.isEmpty() -> Message("No chats yet. Tap New chat to message someone.", null)
                else -> LazyColumn(Modifier.fillMaxSize()) {
                    items(shown, key = { it.id }) { conversation ->
                        ConversationRow(
                            conversation = conversation,
                            presence = directPresence(conversation, session?.user?.employeeId, presence),
                            typingNames = typing[conversation.id]?.values?.toList().orEmpty(),
                            onClick = { onOpen(conversation.id) },
                        )
                        HorizontalDivider(Modifier.padding(start = 76.dp), thickness = 0.5.dp)
                    }
                }
            }
        }
    }
}

/** For a one-to-one chat, the other person's presence; groups show none. */
fun directPresence(conversation: Conversation, myId: String?, presence: Map<String, String>): String? {
    if (conversation.isGroup) return null
    val other = conversation.participantIds?.firstOrNull { it != myId } ?: return if (conversation.hasOnlineParticipant) "online" else "offline"
    return presence[other] ?: "offline"
}

@Composable
private fun ConversationRow(conversation: Conversation, presence: String?, typingNames: List<String>, onClick: () -> Unit) {
    val unread = conversation.unreadCount > 0
    Row(
        Modifier.fillMaxWidth().clickable(onClick = onClick).padding(horizontal = 16.dp, vertical = 12.dp),
        verticalAlignment = Alignment.CenterVertically,
    ) {
        Avatar(conversation.title, presence = presence, group = conversation.isGroup)
        Spacer(Modifier.width(16.dp))
        Column(Modifier.weight(1f)) {
            Row(verticalAlignment = Alignment.CenterVertically) {
                Text(
                    conversation.title.ifBlank { conversation.participants },
                    style = MaterialTheme.typography.titleMedium,
                    fontWeight = if (unread) FontWeight.Bold else FontWeight.Medium,
                    maxLines = 1,
                    overflow = TextOverflow.Ellipsis,
                    modifier = Modifier.weight(1f),
                )
                Text(
                    shortTime(conversation.lastMessageAtUtc),
                    style = MaterialTheme.typography.labelSmall,
                    color = if (unread) MaterialTheme.colorScheme.primary else MaterialTheme.colorScheme.onSurfaceVariant,
                )
            }
            Row(verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                val typingText = when (typingNames.size) {
                    0 -> null
                    1 -> if (conversation.isGroup) "${typingNames[0].substringBefore(' ')} is typing…" else "typing…"
                    else -> "${typingNames.size} people are typing…"
                }
                Text(
                    typingText ?: conversation.lastMessage,
                    style = MaterialTheme.typography.bodyMedium,
                    color = if (typingText != null) MaterialTheme.colorScheme.primary else MaterialTheme.colorScheme.onSurfaceVariant,
                    fontWeight = if (unread && typingText == null) FontWeight.SemiBold else FontWeight.Normal,
                    maxLines = 1,
                    overflow = TextOverflow.Ellipsis,
                    modifier = Modifier.weight(1f),
                )
                if (unread) Badge { Text(if (conversation.unreadCount > 99) "99+" else conversation.unreadCount.toString()) }
            }
        }
    }
}

@Composable
private fun Message(text: String, retry: (() -> Unit)?) {
    Column(
        Modifier.fillMaxSize().padding(32.dp),
        verticalArrangement = Arrangement.Center,
        horizontalAlignment = Alignment.CenterHorizontally,
    ) {
        Text(text, style = MaterialTheme.typography.bodyLarge, color = MaterialTheme.colorScheme.onSurfaceVariant)
        if (retry != null) TextButton(onClick = retry) { Text("Try again") }
    }
}
