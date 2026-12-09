package com.sevenpi.app.ui.mail

import android.widget.Toast
import androidx.activity.compose.BackHandler
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.foundation.verticalScroll
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.automirrored.filled.Send
import androidx.compose.material.icons.filled.AttachFile
import androidx.compose.material.icons.filled.Close
import androidx.compose.material.icons.filled.ExpandLess
import androidx.compose.material.icons.filled.ExpandMore
import androidx.compose.material.icons.filled.MoreVert
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.Checkbox
import androidx.compose.material3.DropdownMenu
import androidx.compose.material3.DropdownMenuItem
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.HorizontalDivider
import androidx.compose.material3.Icon
import androidx.compose.material3.IconButton
import androidx.compose.material3.InputChip
import androidx.compose.material3.LinearProgressIndicator
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Scaffold
import androidx.compose.material3.SnackbarHost
import androidx.compose.material3.SnackbarHostState
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.material3.TextField
import androidx.compose.material3.TextFieldDefaults
import androidx.compose.material3.TopAppBar
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateListOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.text.input.KeyboardCapitalization
import androidx.compose.ui.text.input.KeyboardType
import androidx.compose.ui.unit.dp
import androidx.compose.ui.window.PopupProperties
import com.sevenpi.app.data.ComposeMode
import com.sevenpi.app.data.MailAddress
import com.sevenpi.app.data.MailAttachment
import com.sevenpi.app.data.MailContact
import com.sevenpi.app.data.MailMessage
import com.sevenpi.app.data.MailRef
import com.sevenpi.app.data.MailStore
import com.sevenpi.app.data.OutgoingFile
import com.sevenpi.app.data.OutgoingMail
import com.sevenpi.app.ui.chat.PickedFile
import com.sevenpi.app.ui.chat.UriRequestBody
import com.sevenpi.app.ui.chat.describePicked
import com.sevenpi.app.ui.common.fileSize
import kotlinx.coroutines.delay
import kotlinx.coroutines.launch

@OptIn(ExperimentalMaterial3Api::class)
@Composable
fun ComposeScreen(
    mail: MailStore,
    mode: ComposeMode,
    source: MailRef.Mailbox?,
    displayName: String,
    onClose: () -> Unit,
) {
    val context = LocalContext.current
    val scope = rememberCoroutineScope()
    val snackbar = remember { SnackbarHostState() }
    var to by remember { mutableStateOf("") }
    var cc by remember { mutableStateOf("") }
    var bcc by remember { mutableStateOf("") }
    var subject by remember { mutableStateOf("") }
    var body by remember { mutableStateOf("") }
    var showCc by remember { mutableStateOf(false) }
    var original by remember { mutableStateOf<MailMessage?>(null) }
    var includeOriginal by remember { mutableStateOf(true) }
    var signature by remember { mutableStateOf("") }
    val sourceAttachments = remember { mutableStateListOf<MailAttachment>() }
    val removed = remember { mutableStateListOf<Int>() }
    val files = remember { mutableStateListOf<PickedFile>() }
    var loading by remember { mutableStateOf(source != null) }
    var busy by remember { mutableStateOf(false) }
    var dirty by remember { mutableStateOf(false) }
    var askLeave by remember { mutableStateOf(false) }
    var menu by remember { mutableStateOf(false) }

    val pick = rememberLauncherForActivityResult(ActivityResultContracts.OpenMultipleDocuments()) { uris ->
        uris.forEach { uri -> files.add(describePicked(context, uri)) }
        if (uris.isNotEmpty()) dirty = true
    }

    // Fill in the form from the message being replied to, forwarded or resumed.
    LaunchedEffect(Unit) {
        if (mode != ComposeMode.Draft) signature = mail.signatureHtml()
        if (source == null) return@LaunchedEffect
        try {
            val m = mail.api.message(source.folder, source.uid, showImages = true)
            original = m
            val me = mail.myAddress
            when (mode) {
                ComposeMode.Reply, ComposeMode.ReplyAll -> {
                    val target = m.replyTo.ifEmpty { listOfNotNull(m.from) }
                    to = target.joinToString(", ") { it.address }
                    if (mode == ComposeMode.ReplyAll) {
                        cc = (m.to + m.cc)
                            .filter { a -> !a.address.equals(me, true) && target.none { it.address.equals(a.address, true) } }
                            .distinctBy { it.address.lowercase() }
                            .joinToString(", ") { it.address }
                        showCc = cc.isNotBlank()
                    }
                    subject = prefixed("Re:", m.subject)
                }
                ComposeMode.Forward -> {
                    subject = prefixed("Fwd:", m.subject)
                    sourceAttachments.addAll(m.attachments)
                }
                ComposeMode.Draft -> {
                    to = m.to.joinToString(", ") { it.address }
                    cc = m.cc.joinToString(", ") { it.address }
                    bcc = m.bcc.joinToString(", ") { it.address }
                    showCc = cc.isNotBlank() || bcc.isNotBlank()
                    subject = if (m.subject == "(no subject)") "" else m.subject
                    body = m.text.trimEnd()
                    sourceAttachments.addAll(m.attachments)
                }
                ComposeMode.New -> Unit
            }
        } catch (e: Exception) {
            snackbar.showSnackbar(e.message ?: "Couldn't load the original message.")
        } finally {
            loading = false
        }
    }

    fun buildMail(): OutgoingMail {
        val m = original
        val parts = StringBuilder()
        parts.append("<div>").append(escapeHtml(body).replace("\n", "<br>")).append("</div>")
        if (signature.isNotBlank()) parts.append("<p><br></p><div data-signature=\"1\">").append(signature).append("</div>")
        if (m != null && includeOriginal) when (mode) {
            ComposeMode.Reply, ComposeMode.ReplyAll -> parts.append("<p><br></p><div>On ")
                .append(escapeHtml(fullDate(m.date))).append(", ").append(escapeHtml(m.from?.toString().orEmpty()))
                .append(" wrote:</div><blockquote style=\"margin:0 0 0 8px;padding-left:10px;border-left:3px solid #cbd5e1\">")
                .append(m.html).append("</blockquote>")
            ComposeMode.Forward -> parts.append("<p><br></p>").append(forwardHeader(m)).append("<br>").append(m.html)
            else -> Unit
        }
        return OutgoingMail(
            to = to.trim().trimEnd(','),
            cc = cc.trim().trimEnd(','),
            bcc = bcc.trim().trimEnd(','),
            subject = subject.trim(),
            bodyHtml = parts.toString(),
            mode = mode,
            sourceFolder = source?.folder,
            sourceUid = source?.uid,
            draftUid = if (mode == ComposeMode.Draft) source?.uid else null,
            removedAttachments = removed.toList(),
            files = files.map { OutgoingFile(it.name, UriRequestBody(context.contentResolver, it)) },
        )
    }

    fun submit(asDraft: Boolean) {
        if (busy) return
        if (!asDraft && listOf(to, cc, bcc).all { it.isBlank() }) {
            scope.launch { snackbar.showSnackbar("Add at least one recipient.") }
            return
        }
        busy = true
        scope.launch {
            try {
                val outgoing = buildMail()
                if (asDraft) mail.api.saveDraft(outgoing, displayName) else mail.api.send(outgoing, displayName)
                mail.refreshAll()
                Toast.makeText(context, if (asDraft) "Draft saved" else "Sent", Toast.LENGTH_SHORT).show()
                onClose()
            } catch (e: Exception) {
                snackbar.showSnackbar(e.message ?: if (asDraft) "Couldn't save the draft." else "Couldn't send. Your message is still here.")
            } finally {
                busy = false
            }
        }
    }

    BackHandler(enabled = dirty && !busy) { askLeave = true }

    Scaffold(
        snackbarHost = { SnackbarHost(snackbar) },
        topBar = {
            TopAppBar(
                title = {
                    Text(when (mode) {
                        ComposeMode.New -> "New message"
                        ComposeMode.Reply -> "Reply"
                        ComposeMode.ReplyAll -> "Reply all"
                        ComposeMode.Forward -> "Forward"
                        ComposeMode.Draft -> "Draft"
                    })
                },
                navigationIcon = {
                    IconButton(onClick = { if (dirty) askLeave = true else onClose() }) { Icon(Icons.Filled.Close, "Close") }
                },
                actions = {
                    IconButton(onClick = { pick.launch(arrayOf("*/*")) }, enabled = !busy) { Icon(Icons.Filled.AttachFile, "Attach files") }
                    IconButton(onClick = { submit(asDraft = false) }, enabled = !busy && !loading) {
                        Icon(Icons.AutoMirrored.Filled.Send, "Send")
                    }
                    Box {
                        IconButton(onClick = { menu = true }) { Icon(Icons.Filled.MoreVert, "More") }
                        DropdownMenu(expanded = menu, onDismissRequest = { menu = false }) {
                            DropdownMenuItem(text = { Text("Save draft") }, onClick = { menu = false; submit(asDraft = true) })
                        }
                    }
                },
            )
        },
    ) { padding ->
        Column(Modifier.fillMaxSize().padding(padding).verticalScroll(rememberScrollState())) {
            if (busy || loading) LinearProgressIndicator(Modifier.fillMaxWidth())
            Text("From: ${mail.myAddress}", style = MaterialTheme.typography.bodySmall,
                color = MaterialTheme.colorScheme.onSurfaceVariant, modifier = Modifier.padding(horizontal = 16.dp, vertical = 8.dp))
            RecipientField("To", to, { to = it; dirty = true }, mail) {
                IconButton(onClick = { showCc = !showCc }) {
                    Icon(if (showCc) Icons.Filled.ExpandLess else Icons.Filled.ExpandMore, if (showCc) "Hide Cc and Bcc" else "Show Cc and Bcc")
                }
            }
            if (showCc) {
                RecipientField("Cc", cc, { cc = it; dirty = true }, mail)
                RecipientField("Bcc", bcc, { bcc = it; dirty = true }, mail)
            }
            PlainField(subject, { subject = it; dirty = true }, "Subject", singleLine = true)

            if (sourceAttachments.isNotEmpty() || files.isNotEmpty()) {
                Column(Modifier.padding(horizontal = 16.dp, vertical = 4.dp)) {
                    sourceAttachments.filter { it.index !in removed }.forEach { a ->
                        AttachmentChip("${a.fileName} · ${fileSize(a.size)}") { removed.add(a.index); dirty = true }
                    }
                    files.toList().forEach { f ->
                        AttachmentChip(if (f.size >= 0) "${f.name} · ${fileSize(f.size)}" else f.name) { files.remove(f); dirty = true }
                    }
                }
                HorizontalDivider()
            }

            TextField(
                value = body,
                onValueChange = { body = it; dirty = true },
                placeholder = { Text("Write your message") },
                keyboardOptions = KeyboardOptions(capitalization = KeyboardCapitalization.Sentences),
                colors = transparentFieldColors(),
                modifier = Modifier.fillMaxWidth().heightIn(min = 200.dp),
            )
            if (signature.isNotBlank()) Text(
                "Your My Emails signature is added below your message.",
                style = MaterialTheme.typography.labelSmall,
                color = MaterialTheme.colorScheme.onSurfaceVariant,
                modifier = Modifier.padding(horizontal = 16.dp),
            )
            if (original != null && (mode == ComposeMode.Reply || mode == ComposeMode.ReplyAll)) {
                Row(Modifier.padding(horizontal = 4.dp), verticalAlignment = Alignment.CenterVertically) {
                    Checkbox(checked = includeOriginal, onCheckedChange = { includeOriginal = it })
                    Text("Include the original message", style = MaterialTheme.typography.bodySmall)
                }
            }
            if (original != null && mode == ComposeMode.Forward) Text(
                "The forwarded message is added below.",
                style = MaterialTheme.typography.labelSmall,
                color = MaterialTheme.colorScheme.onSurfaceVariant,
                modifier = Modifier.padding(horizontal = 16.dp, vertical = 8.dp),
            )
        }
    }

    if (askLeave) {
        AlertDialog(
            onDismissRequest = { askLeave = false },
            title = { Text("Save this message?") },
            text = { Text("You can save it to Drafts and finish it later, here or on the web.") },
            confirmButton = { TextButton(onClick = { askLeave = false; submit(asDraft = true) }) { Text("Save draft") } },
            dismissButton = {
                Row {
                    TextButton(onClick = { askLeave = false; onClose() }) { Text("Discard") }
                    TextButton(onClick = { askLeave = false }) { Text("Keep editing") }
                }
            },
        )
    }
}

private fun prefixed(prefix: String, subject: String): String {
    val s = subject.takeIf { it != "(no subject)" }.orEmpty().trim()
    val already = Regex("^(re|fw|fwd)\\s*:", RegexOption.IGNORE_CASE).find(s)?.value?.lowercase()?.replace(" ", "")
    val wanted = prefix.lowercase()
    return if (already != null && (already == wanted || (wanted == "fwd:" && already == "fw:"))) s else "$prefix $s".trim()
}

private fun forwardHeader(m: MailMessage): String {
    fun list(items: List<MailAddress>) = escapeHtml(items.joinToString(", "))
    return "<div>---------- Forwarded message ----------<br>From: ${escapeHtml(m.from?.toString().orEmpty())}<br>" +
        "Date: ${escapeHtml(fullDate(m.date))}<br>Subject: ${escapeHtml(m.subject)}<br>To: ${list(m.to)}" +
        (if (m.cc.isNotEmpty()) "<br>Cc: ${list(m.cc)}" else "") + "</div>"
}

@Composable
private fun transparentFieldColors() = TextFieldDefaults.colors(
    focusedContainerColor = Color.Transparent,
    unfocusedContainerColor = Color.Transparent,
    focusedIndicatorColor = Color.Transparent,
    unfocusedIndicatorColor = Color.Transparent,
)

@Composable
private fun PlainField(value: String, onChange: (String) -> Unit, label: String, singleLine: Boolean) {
    TextField(
        value = value,
        onValueChange = onChange,
        placeholder = { Text(label) },
        singleLine = singleLine,
        keyboardOptions = KeyboardOptions(capitalization = KeyboardCapitalization.Sentences),
        colors = transparentFieldColors(),
        modifier = Modifier.fillMaxWidth(),
    )
    HorizontalDivider()
}

/** Comma-separated addresses, suggesting contacts for the one being typed. */
@Composable
private fun RecipientField(
    label: String,
    value: String,
    onChange: (String) -> Unit,
    mail: MailStore,
    trailing: @Composable (() -> Unit)? = null,
) {
    var suggestions by remember { mutableStateOf<List<MailContact>>(emptyList()) }
    val typing = value.substringAfterLast(',').trim()

    LaunchedEffect(typing) {
        if (typing.length < 2) {
            suggestions = emptyList()
            return@LaunchedEffect
        }
        delay(250)
        suggestions = runCatching { mail.api.contacts(typing) }.getOrDefault(emptyList())
            .filterNot { c -> value.contains(c.address, ignoreCase = true) }
            .take(6)
    }

    Box {
        TextField(
            value = value,
            onValueChange = onChange,
            leadingIcon = { Text(label, color = MaterialTheme.colorScheme.onSurfaceVariant) },
            trailingIcon = trailing,
            singleLine = true,
            keyboardOptions = KeyboardOptions(keyboardType = KeyboardType.Email),
            colors = transparentFieldColors(),
            modifier = Modifier.fillMaxWidth(),
        )
        DropdownMenu(
            expanded = suggestions.isNotEmpty(),
            onDismissRequest = { suggestions = emptyList() },
            properties = PopupProperties(focusable = false),
        ) {
            suggestions.forEach { contact ->
                DropdownMenuItem(
                    text = {
                        Column {
                            Text(contact.name.ifBlank { contact.address })
                            if (contact.name.isNotBlank()) Text(contact.address, style = MaterialTheme.typography.bodySmall,
                                color = MaterialTheme.colorScheme.onSurfaceVariant)
                        }
                    },
                    onClick = {
                        val done = value.substringBeforeLast(',', "").trim()
                        onChange((if (done.isEmpty()) "" else "$done, ") + contact.address + ", ")
                        suggestions = emptyList()
                    },
                )
            }
        }
    }
    HorizontalDivider()
}

@Composable
private fun AttachmentChip(label: String, onRemove: () -> Unit) {
    InputChip(
        selected = false,
        onClick = onRemove,
        label = { Text(label, maxLines = 1) },
        leadingIcon = { Icon(Icons.Filled.AttachFile, null, Modifier.size(16.dp)) },
        trailingIcon = { Icon(Icons.Filled.Close, "Remove", Modifier.size(16.dp)) },
    )
}
