package com.sevenpi.app.ui.chat

import androidx.activity.compose.BackHandler
import androidx.compose.foundation.interaction.MutableInteractionSource
import androidx.compose.foundation.interaction.PressInteraction
import androidx.compose.material.icons.filled.Keyboard
import androidx.compose.material.icons.outlined.EmojiEmotions
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.ui.focus.FocusRequester
import androidx.compose.ui.focus.focusRequester
import androidx.compose.ui.focus.onFocusChanged
import androidx.compose.ui.platform.LocalSoftwareKeyboardController
import androidx.compose.ui.text.TextRange
import androidx.compose.ui.text.input.TextFieldValue
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.foundation.ExperimentalFoundationApi
import androidx.compose.foundation.background
import androidx.compose.foundation.combinedClickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.imePadding
import androidx.compose.foundation.layout.navigationBarsPadding
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.layout.widthIn
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.rememberLazyListState
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.automirrored.filled.ArrowBack
import androidx.compose.material.icons.automirrored.filled.Send
import androidx.compose.material.icons.filled.AttachFile
import androidx.compose.material.icons.filled.Done
import androidx.compose.material.icons.filled.DoneAll
import androidx.compose.material.icons.automirrored.filled.InsertDriveFile
import androidx.compose.material.icons.filled.NotificationsActive
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.DropdownMenu
import androidx.compose.material3.DropdownMenuItem
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.Icon
import androidx.compose.material3.IconButton
import androidx.compose.material3.LinearProgressIndicator
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.Scaffold
import androidx.compose.material3.SnackbarHost
import androidx.compose.material3.SnackbarHostState
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.material3.TopAppBar
import androidx.compose.runtime.Composable
import androidx.compose.runtime.DisposableEffect
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableLongStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.runtime.snapshotFlow
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.layout.ContentScale
import androidx.compose.ui.platform.LocalClipboardManager
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.text.AnnotatedString
import androidx.compose.ui.text.font.FontStyle
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import coil.compose.AsyncImage
import com.sevenpi.app.SevenPiApp
import com.sevenpi.app.data.ChatMessage
import com.sevenpi.app.data.ConnectionState
import com.sevenpi.app.ui.common.Avatar
import com.sevenpi.app.ui.common.clockTime
import com.sevenpi.app.ui.common.dayHeader
import com.sevenpi.app.ui.common.fileSize
import com.sevenpi.app.ui.common.localDate
import com.sevenpi.app.ui.conversations.directPresence
import kotlinx.coroutines.Job
import kotlinx.coroutines.delay
import kotlinx.coroutines.flow.distinctUntilChanged
import kotlinx.coroutines.flow.filter
import kotlinx.coroutines.launch

private sealed interface ListRow {
    data class Day(val label: String) : ListRow
    data class Msg(val message: ChatMessage, val showSender: Boolean) : ListRow
}

@OptIn(ExperimentalMaterial3Api::class)
@Composable
fun ChatScreen(app: SevenPiApp, conversationId: String, onBack: () -> Unit) {
    val chat = app.chat
    val context = LocalContext.current
    val conversations by chat.conversations.collectAsStateWithLifecycle()
    val allMessages by chat.messages.collectAsStateWithLifecycle()
    val presence by chat.presence.collectAsStateWithLifecycle()
    val typing by chat.typing.collectAsStateWithLifecycle()
    val connection by chat.connection.collectAsStateWithLifecycle()
    val conversation = conversations.firstOrNull { it.id == conversationId }
    val state = allMessages[conversationId]
    val myId = app.sessions.current?.user?.employeeId
    val scope = rememberCoroutineScope()
    val snackbar = remember { SnackbarHostState() }
    val listState = rememberLazyListState()

    var draft by rememberSaveable(conversationId) { mutableStateOf("") }
    var sending by remember { mutableStateOf(false) }
    var uploading by remember { mutableStateOf(false) }
    var editing by remember { mutableStateOf<ChatMessage?>(null) }
    var pendingFile by remember { mutableStateOf<PickedFile?>(null) }

    DisposableEffect(conversationId) {
        chat.openConversation(conversationId)
        onDispose {
            chat.openConversation(null)
            chat.typing(conversationId, false)
        }
    }
    LaunchedEffect(conversationId) {
        if (conversation == null) chat.refreshConversations()
        chat.loadLatest(conversationId)
    }

    // Newest at the bottom; reaching the oldest loaded message loads the page before it.
    val rows = remember(state?.messages, conversation?.isGroup) { buildRows(state?.messages.orEmpty(), conversation?.isGroup == true, myId) }
    LaunchedEffect(listState, rows.size) {
        snapshotFlow { listState.layoutInfo.visibleItemsInfo.lastOrNull()?.index ?: 0 }
            .distinctUntilChanged()
            .filter { rows.isNotEmpty() && it >= rows.size - 3 }
            .collect { chat.loadOlder(conversationId) }
    }
    // Keep the newest message in view when one arrives while the user is at the bottom.
    val newestId = state?.messages?.lastOrNull()?.id
    LaunchedEffect(newestId) {
        if (listState.firstVisibleItemIndex <= 2) listState.animateScrollToItem(0)
    }

    // Typing indicator to others: "started" at most every 3 s, "stopped" after 4 s without keys.
    var lastTypingSent by remember { mutableLongStateOf(0L) }
    var stopTypingJob by remember { mutableStateOf<Job?>(null) }
    fun onDraftChanged(text: String) {
        draft = text
        val now = System.currentTimeMillis()
        if (text.isNotBlank() && now - lastTypingSent > 3_000) {
            chat.typing(conversationId, true)
            lastTypingSent = now
        }
        stopTypingJob?.cancel()
        stopTypingJob = scope.launch {
            delay(4_000)
            chat.typing(conversationId, false)
            lastTypingSent = 0
        }
    }

    fun send() {
        val text = draft.trim()
        if (text.isEmpty() || sending) return
        sending = true
        scope.launch {
            try {
                chat.send(conversationId, text)
                draft = ""
                stopTypingJob?.cancel()
                chat.typing(conversationId, false)
                lastTypingSent = 0
            } catch (e: Exception) {
                snackbar.showSnackbar(e.message ?: "Couldn't send.")
            } finally {
                sending = false
            }
        }
    }

    val picker = rememberLauncherForActivityResult(ActivityResultContracts.GetContent()) { uri ->
        if (uri != null) {
            val picked = describePicked(context, uri)
            if (picked.size > MaxAttachmentBytes) {
                scope.launch { snackbar.showSnackbar("Files are limited to 25 MB.") }
            } else {
                pendingFile = picked
            }
        }
    }

    val title = conversation?.title?.ifBlank { conversation.participants } ?: ""
    val typingNames = typing[conversationId]?.values?.toList().orEmpty()
    val otherPresence = conversation?.let { directPresence(it, myId, presence) }
    val subtitle = when {
        connection != ConnectionState.Connected -> "Connecting…"
        typingNames.size == 1 && conversation?.isGroup == true -> "${typingNames[0].substringBefore(' ')} is typing…"
        typingNames.size > 1 -> "${typingNames.size} people are typing…"
        typingNames.isNotEmpty() -> "typing…"
        conversation?.isGroup == true -> conversation.participants
        otherPresence == "online" -> "Online"
        otherPresence == "away" -> "Away"
        else -> "Offline"
    }

    Scaffold(
        topBar = {
            TopAppBar(
                navigationIcon = { IconButton(onClick = onBack) { Icon(Icons.AutoMirrored.Filled.ArrowBack, "Back") } },
                title = {
                    Row(verticalAlignment = Alignment.CenterVertically) {
                        Avatar(title, size = 36.dp, presence = otherPresence, group = conversation?.isGroup == true)
                        Spacer(Modifier.width(12.dp))
                        Column {
                            Text(title, maxLines = 1, overflow = TextOverflow.Ellipsis, style = MaterialTheme.typography.titleMedium)
                            Text(
                                subtitle, maxLines = 1, overflow = TextOverflow.Ellipsis,
                                style = MaterialTheme.typography.labelMedium,
                                color = if (typingNames.isNotEmpty()) MaterialTheme.colorScheme.primary else MaterialTheme.colorScheme.onSurfaceVariant,
                            )
                        }
                    }
                },
                actions = {
                    IconButton(onClick = {
                        scope.launch {
                            val text = try {
                                val result = chat.buzz(conversationId)
                                when {
                                    result.delivered == 0 -> "Nobody in this chat is online to buzz."
                                    result.offline == 0 -> "Buzzed."
                                    else -> "Buzzed ${result.delivered}; ${result.offline} offline."
                                }
                            } catch (e: Exception) {
                                e.message ?: "Couldn't buzz."
                            }
                            snackbar.showSnackbar(text)
                        }
                    }) { Icon(Icons.Filled.NotificationsActive, "Buzz") }
                },
            )
        },
        snackbarHost = { SnackbarHost(snackbar) },
        bottomBar = {
            Composer(
                draft = draft,
                onDraftChanged = ::onDraftChanged,
                sending = sending,
                onSend = ::send,
                onAttach = { picker.launch("*/*") },
                uploading = uploading,
            )
        },
    ) { padding ->
        Box(Modifier.fillMaxSize().padding(padding)) {
            if (state?.loading == true && rows.isEmpty()) {
                CircularProgressIndicator(Modifier.align(Alignment.Center))
            } else if (rows.isEmpty()) {
                Text(
                    state?.error ?: "No messages yet. Say hello!",
                    modifier = Modifier.align(Alignment.Center).padding(32.dp),
                    color = MaterialTheme.colorScheme.onSurfaceVariant,
                )
            }
            LazyColumn(
                state = listState,
                reverseLayout = true,
                modifier = Modifier.fillMaxSize(),
                contentPadding = androidx.compose.foundation.layout.PaddingValues(horizontal = 12.dp, vertical = 8.dp),
                verticalArrangement = Arrangement.spacedBy(2.dp),
            ) {
                items(rows.size, key = { i -> rows[i].let { if (it is ListRow.Msg) "m${it.message.id}" else "d$i${(it as ListRow.Day).label}" } }) { i ->
                    when (val row = rows[i]) {
                        is ListRow.Day -> DayChip(row.label)
                        is ListRow.Msg -> MessageBubble(
                            message = row.message,
                            mine = row.message.senderEmployeeId == myId,
                            showSender = row.showSender,
                            onOpenAttachment = {
                                scope.launch { openAttachment(context, app.chatApi, row.message)?.let { snackbar.showSnackbar(it) } }
                            },
                            onEdit = { editing = row.message },
                        )
                    }
                }
                if (state?.loading == true && rows.isNotEmpty()) {
                    item { Box(Modifier.fillMaxWidth().padding(8.dp)) { CircularProgressIndicator(Modifier.size(20.dp).align(Alignment.Center), strokeWidth = 2.dp) } }
                }
            }
        }
    }

    editing?.let { message ->
        EditDialog(
            original = message.body,
            onDismiss = { editing = null },
            onSave = { text ->
                editing = null
                scope.launch {
                    try { chat.edit(conversationId, message.id, text) } catch (e: Exception) { snackbar.showSnackbar(e.message ?: "Couldn't edit.") }
                }
            },
        )
    }

    pendingFile?.let { file ->
        var caption by remember(file) { mutableStateOf("") }
        AlertDialog(
            onDismissRequest = { pendingFile = null },
            title = { Text("Send file") },
            text = {
                Column(verticalArrangement = Arrangement.spacedBy(8.dp)) {
                    Text("${file.name}${if (file.size >= 0) " · " + fileSize(file.size) else ""}")
                    OutlinedTextField(value = caption, onValueChange = { caption = it }, label = { Text("Message (optional)") })
                }
            },
            confirmButton = {
                TextButton(onClick = {
                    pendingFile = null
                    uploading = true
                    scope.launch {
                        try {
                            chat.sendFile(conversationId, file.name, file.contentType, UriRequestBody(context.contentResolver, file), caption.trim())
                        } catch (e: Exception) {
                            snackbar.showSnackbar(e.message ?: "Couldn't send the file.")
                        } finally {
                            uploading = false
                        }
                    }
                }) { Text("Send") }
            },
            dismissButton = { TextButton(onClick = { pendingFile = null }) { Text("Cancel") } },
        )
    }
}

/** Rows for a reversed list: index 0 is the newest message; a day label follows (sits above) each day's oldest message. */
private fun buildRows(messages: List<ChatMessage>, group: Boolean, myId: String?): List<ListRow> {
    val rows = ArrayList<ListRow>(messages.size + 8)
    for (i in messages.indices.reversed()) {
        val message = messages[i]
        val previous = messages.getOrNull(i - 1)
        val day = localDate(message.sentAtUtc)
        val newDay = previous == null || localDate(previous.sentAtUtc) != day
        val showSender = group && message.senderEmployeeId != myId && (newDay || previous?.senderEmployeeId != message.senderEmployeeId)
        rows += ListRow.Msg(message, showSender)
        if (newDay && day != null) rows += ListRow.Day(dayHeader(day))
    }
    return rows
}

@Composable
private fun DayChip(label: String) {
    Box(Modifier.fillMaxWidth().padding(vertical = 8.dp), contentAlignment = Alignment.Center) {
        Surface(shape = RoundedCornerShape(12.dp), color = MaterialTheme.colorScheme.surfaceVariant) {
            Text(label, style = MaterialTheme.typography.labelMedium, modifier = Modifier.padding(horizontal = 12.dp, vertical = 4.dp))
        }
    }
}

@OptIn(ExperimentalFoundationApi::class)
@Composable
private fun MessageBubble(
    message: ChatMessage,
    mine: Boolean,
    showSender: Boolean,
    onOpenAttachment: () -> Unit,
    onEdit: () -> Unit,
) {
    val clipboard = LocalClipboardManager.current
    var menu by remember { mutableStateOf(false) }
    val bubbleColor = if (mine) MaterialTheme.colorScheme.primaryContainer else MaterialTheme.colorScheme.surfaceVariant
    val textColor = if (mine) MaterialTheme.colorScheme.onPrimaryContainer else MaterialTheme.colorScheme.onSurface

    Box(Modifier.fillMaxWidth().padding(top = if (showSender) 6.dp else 0.dp), contentAlignment = if (mine) Alignment.CenterEnd else Alignment.CenterStart) {
        Column(
            Modifier.widthIn(max = 300.dp)
                .clip(RoundedCornerShape(16.dp, 16.dp, if (mine) 4.dp else 16.dp, if (mine) 16.dp else 4.dp))
                .background(bubbleColor)
                .combinedClickable(
                    onClick = { if (message.attachmentId != null) onOpenAttachment() },
                    onLongClick = { menu = true },
                )
                .padding(horizontal = 12.dp, vertical = 8.dp),
        ) {
            if (showSender) {
                Text(message.senderDisplayName, style = MaterialTheme.typography.labelMedium, color = MaterialTheme.colorScheme.primary, fontWeight = FontWeight.SemiBold)
            }
            if (message.attachmentId != null) {
                if (message.isImage) {
                    AsyncImage(
                        model = com.sevenpi.app.BuildConfig.SERVER_URL + "/api/chat/attachments/" + message.attachmentId,
                        contentDescription = message.attachmentName,
                        contentScale = ContentScale.Crop,
                        modifier = Modifier.padding(vertical = 4.dp).widthIn(max = 260.dp).heightIn(max = 260.dp).clip(RoundedCornerShape(10.dp)),
                    )
                } else {
                    Row(Modifier.padding(vertical = 4.dp), verticalAlignment = Alignment.CenterVertically) {
                        Icon(Icons.AutoMirrored.Filled.InsertDriveFile, null, tint = textColor)
                        Spacer(Modifier.width(8.dp))
                        Column {
                            Text(message.attachmentName ?: "File", color = textColor, fontWeight = FontWeight.Medium, maxLines = 2, overflow = TextOverflow.Ellipsis)
                            Text(fileSize(message.attachmentSize), style = MaterialTheme.typography.labelSmall, color = textColor.copy(alpha = 0.7f))
                        }
                    }
                }
            }
            if (message.body.isNotBlank()) {
                Text(message.body, color = textColor, style = MaterialTheme.typography.bodyLarge)
            }
            Row(Modifier.align(Alignment.End), verticalAlignment = Alignment.CenterVertically) {
                if (message.editedAtUtc != null) {
                    Text("edited ", style = MaterialTheme.typography.labelSmall, fontStyle = FontStyle.Italic, color = textColor.copy(alpha = 0.6f))
                }
                Text(clockTime(message.sentAtUtc), style = MaterialTheme.typography.labelSmall, color = textColor.copy(alpha = 0.6f))
                if (mine) {
                    Spacer(Modifier.width(4.dp))
                    Ticks(message)
                }
            }
        }
        DropdownMenu(expanded = menu, onDismissRequest = { menu = false }) {
            if (message.body.isNotBlank()) {
                DropdownMenuItem(text = { Text("Copy") }, onClick = { menu = false; clipboard.setText(AnnotatedString(message.body)) })
            }
            if (mine && message.attachmentId == null) {
                DropdownMenuItem(text = { Text("Edit") }, onClick = { menu = false; onEdit() })
            }
            if (message.attachmentId != null) {
                DropdownMenuItem(text = { Text("Open") }, onClick = { menu = false; onOpenAttachment() })
            }
        }
    }
}

/** ✓ sent, ✓✓ delivered to everyone, coloured ✓✓ read by everyone. */
@Composable
private fun Ticks(message: ChatMessage) {
    val everyone = message.recipientCount.coerceAtLeast(1)
    val read = message.readByCount >= everyone
    val delivered = read || message.deliveredCount >= everyone
    Icon(
        if (delivered) Icons.Filled.DoneAll else Icons.Filled.Done,
        contentDescription = when {
            read -> "Read"
            delivered -> "Delivered"
            else -> "Sent"
        },
        tint = if (read) Color(0xFF0EA5E9) else MaterialTheme.colorScheme.onSurfaceVariant,
        modifier = Modifier.size(16.dp),
    )
}

@Composable
private fun Composer(
    draft: String,
    onDraftChanged: (String) -> Unit,
    sending: Boolean,
    onSend: () -> Unit,
    onAttach: () -> Unit,
    uploading: Boolean,
) {
    // Kept as a TextFieldValue so emoji go in at the cursor; follows [draft] when it's changed elsewhere (sent, restored).
    var field by remember { mutableStateOf(TextFieldValue(draft, TextRange(draft.length))) }
    if (field.text != draft) field = TextFieldValue(draft, TextRange(draft.length))
    var showEmoji by rememberSaveable { mutableStateOf(false) }
    val keyboard = LocalSoftwareKeyboardController.current
    val focus = remember { FocusRequester() }

    fun insert(text: String) {
        val start = minOf(field.selection.start, field.selection.end)
        val end = maxOf(field.selection.start, field.selection.end)
        val updated = field.text.replaceRange(start, end, text)
        field = TextFieldValue(updated, TextRange(start + text.length))
        onDraftChanged(updated)
    }

    BackHandler(enabled = showEmoji) { showEmoji = false }

    Surface(tonalElevation = 3.dp) {
        Column(Modifier.navigationBarsPadding().imePadding()) {
            if (uploading) LinearProgressIndicator(Modifier.fillMaxWidth())
            Row(Modifier.fillMaxWidth().padding(8.dp), verticalAlignment = Alignment.Bottom) {
                IconButton(onClick = {
                    if (showEmoji) {
                        showEmoji = false
                        focus.requestFocus()
                        keyboard?.show()
                    } else {
                        keyboard?.hide()
                        showEmoji = true
                    }
                }) {
                    if (showEmoji) Icon(Icons.Filled.Keyboard, "Show keyboard")
                    else Icon(Icons.Outlined.EmojiEmotions, "Emoji")
                }
                OutlinedTextField(
                    value = field,
                    onValueChange = {
                        field = it
                        if (it.text != draft) onDraftChanged(it.text)
                    },
                    placeholder = { Text("Message") },
                    maxLines = 5,
                    shape = RoundedCornerShape(24.dp),
                    modifier = Modifier.weight(1f).focusRequester(focus)
                        .onFocusChanged { if (it.isFocused && showEmoji) keyboard?.hide() },
                    interactionSource = remember { MutableInteractionSource() }.also { source ->
                        // Tapping the box while the emoji panel is open switches back to the keyboard.
                        LaunchedEffect(source) {
                            source.interactions.collect { if (it is PressInteraction.Release && showEmoji) { showEmoji = false; keyboard?.show() } }
                        }
                    },
                )
                IconButton(onClick = onAttach, enabled = !uploading) { Icon(Icons.Filled.AttachFile, "Attach a file") }
                IconButton(onClick = onSend, enabled = draft.isNotBlank() && !sending) {
                    if (sending) CircularProgressIndicator(Modifier.size(20.dp), strokeWidth = 2.dp)
                    else Icon(Icons.AutoMirrored.Filled.Send, "Send", tint = if (draft.isNotBlank()) MaterialTheme.colorScheme.primary else MaterialTheme.colorScheme.onSurfaceVariant)
                }
            }
            if (showEmoji) EmojiPanel(onPick = ::insert)
        }
    }
}

@Composable
private fun EditDialog(original: String, onDismiss: () -> Unit, onSave: (String) -> Unit) {
    var text by remember { mutableStateOf(original) }
    AlertDialog(
        onDismissRequest = onDismiss,
        title = { Text("Edit message") },
        text = { OutlinedTextField(value = text, onValueChange = { text = it }, maxLines = 6) },
        confirmButton = { TextButton(onClick = { onSave(text.trim()) }, enabled = text.isNotBlank() && text.trim() != original) { Text("Save") } },
        dismissButton = { TextButton(onClick = onDismiss) { Text("Cancel") } },
    )
}
