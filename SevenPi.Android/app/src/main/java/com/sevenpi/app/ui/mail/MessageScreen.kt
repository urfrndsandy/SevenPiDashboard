package com.sevenpi.app.ui.mail

import android.content.Intent
import android.graphics.Color as AndroidColor
import android.view.ViewGroup
import android.webkit.WebResourceRequest
import android.webkit.WebView
import android.webkit.WebViewClient
import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.ExperimentalLayoutApi
import androidx.compose.foundation.layout.FlowRow
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.automirrored.filled.ArrowBack
import androidx.compose.material.icons.automirrored.filled.DriveFileMove
import androidx.compose.material.icons.automirrored.filled.Forward
import androidx.compose.material.icons.automirrored.filled.Reply
import androidx.compose.material.icons.automirrored.filled.ReplyAll
import androidx.compose.material.icons.filled.AttachFile
import androidx.compose.material.icons.filled.Delete
import androidx.compose.material.icons.filled.Edit
import androidx.compose.material.icons.filled.Event
import androidx.compose.material.icons.filled.Flag
import androidx.compose.material.icons.filled.Image
import androidx.compose.material.icons.filled.MarkEmailUnread
import androidx.compose.material.icons.filled.MoreVert
import androidx.compose.material.icons.filled.Unarchive
import androidx.compose.material.icons.filled.Archive
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.AssistChip
import androidx.compose.material3.Button
import androidx.compose.material3.Card
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.DropdownMenu
import androidx.compose.material3.DropdownMenuItem
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.ExtendedFloatingActionButton
import androidx.compose.material3.HorizontalDivider
import androidx.compose.material3.Icon
import androidx.compose.material3.IconButton
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.Scaffold
import androidx.compose.material3.SnackbarHost
import androidx.compose.material3.SnackbarHostState
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.material3.TopAppBar
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.dp
import androidx.compose.ui.viewinterop.AndroidView
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import com.sevenpi.app.data.ComposeMode
import com.sevenpi.app.data.MailAttachment
import com.sevenpi.app.data.MailMessage
import com.sevenpi.app.data.MailRef
import com.sevenpi.app.data.MailStore
import com.sevenpi.app.data.parseUtc
import com.sevenpi.app.ui.chat.safeFileName
import com.sevenpi.app.ui.chat.viewFile
import com.sevenpi.app.ui.common.Avatar
import com.sevenpi.app.ui.common.fileSize
import kotlinx.coroutines.launch
import java.io.File
import java.time.ZoneId
import java.time.format.DateTimeFormatter
import java.time.format.FormatStyle

private val FullDateTime = DateTimeFormatter.ofLocalizedDateTime(FormatStyle.MEDIUM, FormatStyle.SHORT)

fun fullDate(value: String?): String = parseUtc(value)?.let { FullDateTime.format(it.atZone(ZoneId.systemDefault())) }.orEmpty()

@OptIn(ExperimentalMaterial3Api::class, ExperimentalLayoutApi::class)
@Composable
fun MessageScreen(
    mail: MailStore,
    ref: MailRef,
    displayName: String,
    onBack: () -> Unit,
    onCompose: (ComposeMode, MailRef.Mailbox) -> Unit,
) {
    val context = LocalContext.current
    val scope = rememberCoroutineScope()
    val snackbar = remember { SnackbarHostState() }
    val folders by mail.folders.collectAsStateWithLifecycle()
    val projects by mail.projects.collectAsStateWithLifecycle()
    var message by remember { mutableStateOf<MailMessage?>(null) }
    var error by remember { mutableStateOf<String?>(null) }
    var showImages by remember { mutableStateOf(false) }
    var menu by remember { mutableStateOf(false) }
    var moving by remember { mutableStateOf(false) }
    var confirmDelete by remember { mutableStateOf(false) }
    var details by remember { mutableStateOf(false) }
    var downloading by remember { mutableStateOf<Int?>(null) }

    LaunchedEffect(ref, showImages) {
        error = null
        try {
            message = when (ref) {
                is MailRef.Mailbox -> mail.api.message(ref.folder, ref.uid, showImages)
                is MailRef.Project -> mail.api.projectMessage(ref.projectId, ref.state, ref.file, showImages)
            }
            mail.markOpened(ref)
        } catch (e: Exception) {
            error = e.message ?: "Couldn't open the message."
        }
    }

    fun act(done: String?, leave: Boolean, block: suspend () -> Unit) {
        scope.launch {
            try {
                block()
                if (leave) onBack() else done?.let { snackbar.showSnackbar(it) }
            } catch (e: Exception) {
                snackbar.showSnackbar(e.message ?: "That didn't work. Try again.")
            }
        }
    }

    fun openAttachment(attachment: MailAttachment) {
        if (downloading != null) return
        downloading = attachment.index
        scope.launch {
            val folder = when (ref) {
                is MailRef.Mailbox -> "mail/${ref.folder.hashCode()}-${ref.uid}"
                is MailRef.Project -> "project/${ref.projectId.hashCode()}-${ref.state}-${ref.file.hashCode()}"
            }
            val target = File(context.cacheDir, "attachments/$folder/${attachment.index}/${safeFileName(attachment.fileName)}")
            val problem = try {
                if (!target.exists() || target.length() == 0L) mail.api.downloadAttachment(ref, attachment.index, target)
                viewFile(context, target, attachment.contentType)
            } catch (e: Exception) {
                e.message ?: "Couldn't download the file."
            }
            downloading = null
            problem?.let { snackbar.showSnackbar(it) }
        }
    }

    val mailboxRef = ref as? MailRef.Mailbox
    val inTrash = mailboxRef != null && folders.firstOrNull { it.id == mailboxRef.folder }?.role == "trash"

    Scaffold(
        snackbarHost = { SnackbarHost(snackbar) },
        topBar = {
            TopAppBar(
                title = {},
                navigationIcon = { IconButton(onClick = onBack) { Icon(Icons.AutoMirrored.Filled.ArrowBack, "Back") } },
                actions = {
                    val m = message
                    if (mailboxRef != null && m != null) {
                        if (!m.isDraft) IconButton(onClick = { onCompose(ComposeMode.Reply, mailboxRef) }) {
                            Icon(Icons.AutoMirrored.Filled.Reply, "Reply")
                        }
                        IconButton(onClick = {
                            if (inTrash) confirmDelete = true
                            else act(null, leave = true) { mail.delete(mailboxRef) }
                        }) { Icon(Icons.Filled.Delete, "Delete") }
                        Box {
                            IconButton(onClick = { menu = true }) { Icon(Icons.Filled.MoreVert, "More") }
                            DropdownMenu(expanded = menu, onDismissRequest = { menu = false }) {
                                if (!m.isDraft) {
                                    DropdownMenuItem(
                                        text = { Text("Reply all") },
                                        leadingIcon = { Icon(Icons.AutoMirrored.Filled.ReplyAll, null) },
                                        onClick = { menu = false; onCompose(ComposeMode.ReplyAll, mailboxRef) },
                                    )
                                    DropdownMenuItem(
                                        text = { Text("Forward") },
                                        leadingIcon = { Icon(Icons.AutoMirrored.Filled.Forward, null) },
                                        onClick = { menu = false; onCompose(ComposeMode.Forward, mailboxRef) },
                                    )
                                }
                                DropdownMenuItem(
                                    text = { Text("Mark as unread") },
                                    leadingIcon = { Icon(Icons.Filled.MarkEmailUnread, null) },
                                    onClick = { menu = false; act(null, leave = true) { mail.setSeen(mailboxRef, false) } },
                                )
                                DropdownMenuItem(
                                    text = { Text(if (m.flagged) "Remove flag" else "Flag") },
                                    leadingIcon = { Icon(Icons.Filled.Flag, null) },
                                    onClick = {
                                        menu = false
                                        act(if (m.flagged) "Flag removed" else "Flagged", leave = false) {
                                            mail.setFlagged(mailboxRef, !m.flagged)
                                            message = m.copy(flagged = !m.flagged)
                                        }
                                    },
                                )
                                DropdownMenuItem(
                                    text = { Text("Move to…") },
                                    leadingIcon = { Icon(Icons.AutoMirrored.Filled.DriveFileMove, null) },
                                    onClick = { menu = false; moving = true },
                                )
                            }
                        }
                    }
                    val projectRef = ref as? MailRef.Project
                    if (projectRef != null && m != null && projects.canMove) {
                        val closing = projectRef.state == "open"
                        IconButton(onClick = {
                            act(null, leave = true) { mail.moveProject(projectRef, if (closing) "closed" else "open") }
                        }) {
                            Icon(if (closing) Icons.Filled.Archive else Icons.Filled.Unarchive, if (closing) "Close" else "Reopen")
                        }
                    }
                },
            )
        },
        floatingActionButton = {
            val m = message
            if (mailboxRef != null && m != null && m.isDraft) ExtendedFloatingActionButton(
                onClick = { onCompose(ComposeMode.Draft, mailboxRef) },
                icon = { Icon(Icons.Filled.Edit, null) },
                text = { Text("Edit draft") },
            )
        },
    ) { padding ->
        val m = message
        when {
            m == null && error != null -> Box(Modifier.padding(padding)) {
                CenterMessage(error!!, "Back", onBack)
            }
            m == null -> Box(Modifier.fillMaxSize().padding(padding), contentAlignment = Alignment.Center) { CircularProgressIndicator() }
            else -> Column(Modifier.fillMaxSize().padding(padding).verticalScroll(rememberScrollState())) {
                Text(
                    m.subject.ifBlank { "(no subject)" },
                    style = MaterialTheme.typography.titleLarge,
                    modifier = Modifier.padding(horizontal = 16.dp, vertical = 8.dp),
                )
                Row(
                    Modifier.fillMaxWidth().clickable { details = !details }.padding(horizontal = 16.dp, vertical = 8.dp),
                    verticalAlignment = Alignment.CenterVertically,
                ) {
                    Avatar(m.from?.label ?: "?", size = 40.dp)
                    Spacer(Modifier.width(12.dp))
                    Column(Modifier.weight(1f)) {
                        Text(m.from?.label ?: "(unknown sender)", style = MaterialTheme.typography.titleSmall, fontWeight = FontWeight.SemiBold)
                        Text(
                            if (details) m.from?.address.orEmpty()
                            else "to " + (m.to + m.cc).joinToString(", ") { if (it.address.equals(mail.myAddress, true)) "me" else it.label }
                                .ifBlank { "undisclosed recipients" },
                            style = MaterialTheme.typography.bodySmall,
                            color = MaterialTheme.colorScheme.onSurfaceVariant,
                            maxLines = if (details) 3 else 1,
                        )
                    }
                    Text(fullDate(m.date), style = MaterialTheme.typography.labelSmall, color = MaterialTheme.colorScheme.onSurfaceVariant)
                }
                if (details) Column(Modifier.padding(start = 68.dp, end = 16.dp, bottom = 8.dp)) {
                    DetailLine("To", m.to.joinToString(", "))
                    DetailLine("Cc", m.cc.joinToString(", "))
                    DetailLine("Bcc", m.bcc.joinToString(", "))
                    DetailLine("Reply to", m.replyTo.joinToString(", "))
                }

                m.invite?.let { invite ->
                    Card(Modifier.fillMaxWidth().padding(horizontal = 16.dp, vertical = 8.dp)) {
                        Column(Modifier.padding(16.dp), verticalArrangement = Arrangement.spacedBy(4.dp)) {
                            Row(verticalAlignment = Alignment.CenterVertically) {
                                Icon(Icons.Filled.Event, null)
                                Spacer(Modifier.width(8.dp))
                                Text(invite.summary.ifBlank { "Meeting" }, style = MaterialTheme.typography.titleSmall)
                            }
                            val whenText = if (invite.allDay) fullDate(invite.start).substringBeforeLast(',')
                                else listOf(fullDate(invite.start), fullDate(invite.end)).filter { it.isNotBlank() }.joinToString(" – ")
                            if (whenText.isNotBlank()) Text(whenText, style = MaterialTheme.typography.bodySmall)
                            invite.location?.takeIf { it.isNotBlank() }?.let { Text(it, style = MaterialTheme.typography.bodySmall) }
                            invite.organizerName?.takeIf { it.isNotBlank() }?.let {
                                Text("Organizer: $it", style = MaterialTheme.typography.bodySmall)
                            }
                            if (invite.canRespond && mailboxRef != null) Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                                listOf("accept" to "Accept", "tentative" to "Maybe", "decline" to "Decline").forEach { (value, label) ->
                                    OutlinedButton(onClick = {
                                        act("Response sent", leave = false) {
                                            mail.api.respondToInvite(mailboxRef.folder, mailboxRef.uid, value, displayName)
                                        }
                                    }) { Text(label) }
                                }
                            }
                        }
                    }
                }

                if (m.hasRemoteImages && !showImages && m.html.contains("data-blocked")) {
                    Row(
                        Modifier.fillMaxWidth().padding(horizontal = 16.dp, vertical = 4.dp)
                            .background(MaterialTheme.colorScheme.surfaceVariant, MaterialTheme.shapes.small)
                            .padding(horizontal = 12.dp, vertical = 4.dp),
                        verticalAlignment = Alignment.CenterVertically,
                    ) {
                        Icon(Icons.Filled.Image, null, Modifier.size(18.dp))
                        Spacer(Modifier.width(8.dp))
                        Text("Pictures from the internet are hidden.", style = MaterialTheme.typography.bodySmall, modifier = Modifier.weight(1f))
                        TextButton(onClick = { showImages = true }) { Text("Show") }
                    }
                }

                if (m.attachments.isNotEmpty()) FlowRow(
                    Modifier.fillMaxWidth().padding(horizontal = 16.dp),
                    horizontalArrangement = Arrangement.spacedBy(8.dp),
                ) {
                    m.attachments.forEach { attachment ->
                        AssistChip(
                            onClick = { openAttachment(attachment) },
                            leadingIcon = {
                                if (downloading == attachment.index) CircularProgressIndicator(Modifier.size(16.dp), strokeWidth = 2.dp)
                                else Icon(Icons.Filled.AttachFile, null, Modifier.size(16.dp))
                            },
                            label = { Text("${attachment.fileName} · ${fileSize(attachment.size)}", maxLines = 1) },
                        )
                    }
                }

                HorizontalDivider(Modifier.padding(top = 8.dp))
                MailBody(m.html.ifBlank { "<pre style=\"white-space:pre-wrap;font-family:inherit\">" + escapeHtml(m.text) + "</pre>" }, allowNetwork = showImages)
                Spacer(Modifier.height(96.dp))
            }
        }
    }

    if (moving && mailboxRef != null) {
        AlertDialog(
            onDismissRequest = { moving = false },
            title = { Text("Move to") },
            text = {
                Column(Modifier.verticalScroll(rememberScrollState())) {
                    folders.filter { it.canSelect && it.id != mailboxRef.folder }.forEach { folder ->
                        TextButton(onClick = {
                            moving = false
                            act(null, leave = true) { mail.move(mailboxRef, folder.id) }
                        }, Modifier.fillMaxWidth()) { Text(folder.name, Modifier.fillMaxWidth()) }
                    }
                }
            },
            confirmButton = { TextButton(onClick = { moving = false }) { Text("Cancel") } },
        )
    }

    if (confirmDelete && mailboxRef != null) {
        AlertDialog(
            onDismissRequest = { confirmDelete = false },
            title = { Text("Delete for good?") },
            text = { Text("This message is already in Deleted Items. Deleting it here removes it permanently.") },
            confirmButton = {
                Button(onClick = { confirmDelete = false; act(null, leave = true) { mail.delete(mailboxRef) } }) { Text("Delete") }
            },
            dismissButton = { TextButton(onClick = { confirmDelete = false }) { Text("Cancel") } },
        )
    }
}

@Composable
private fun DetailLine(label: String, value: String) {
    if (value.isBlank()) return
    Text("$label: $value", style = MaterialTheme.typography.bodySmall, color = MaterialTheme.colorScheme.onSurfaceVariant)
}

fun escapeHtml(text: String): String =
    text.replace("&", "&amp;").replace("<", "&lt;").replace(">", "&gt;").replace("\"", "&quot;")

/**
 * The email body. The server has already cleaned the HTML; on top of that, JavaScript and file access
 * are off, the internet is only reached after "Show" (pictures), and tapped links open in the browser.
 */
@Composable
private fun MailBody(html: String, allowNetwork: Boolean) {
    val page = remember(html) {
        "<!doctype html><html><head><meta charset=\"utf-8\">" +
            "<meta name=\"viewport\" content=\"width=device-width, initial-scale=1\">" +
            "<style>body{margin:12px 16px;font-family:sans-serif;font-size:15px;color:#111;background:#fff;overflow-wrap:anywhere}" +
            "img{max-width:100%;height:auto}blockquote{margin-left:8px}</style></head><body>" + html + "</body></html>"
    }
    Box(Modifier.fillMaxWidth().background(Color.White)) {
        AndroidView(
            factory = { context ->
                WebView(context).apply {
                    layoutParams = ViewGroup.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT)
                    setBackgroundColor(AndroidColor.WHITE)
                    isVerticalScrollBarEnabled = false
                    settings.javaScriptEnabled = false
                    settings.allowFileAccess = false
                    settings.allowContentAccess = false
                    settings.builtInZoomControls = true
                    settings.displayZoomControls = false
                    webViewClient = object : WebViewClient() {
                        override fun shouldOverrideUrlLoading(view: WebView, request: WebResourceRequest): Boolean {
                            val uri = request.url
                            if (uri.scheme in setOf("http", "https", "mailto", "tel")) {
                                runCatching {
                                    view.context.startActivity(Intent(Intent.ACTION_VIEW, uri).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK))
                                }
                            }
                            return true
                        }
                    }
                }
            },
            update = { view ->
                view.settings.blockNetworkLoads = !allowNetwork
                if (view.tag != page) {
                    view.tag = page
                    view.loadDataWithBaseURL("about:blank", page, "text/html", "utf-8", null)
                }
            },
            modifier = Modifier.fillMaxWidth(),
        )
    }
}
