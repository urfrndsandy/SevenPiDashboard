package com.sevenpi.app.ui.mail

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
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.lazy.rememberLazyListState
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.text.KeyboardActions
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.foundation.verticalScroll
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.automirrored.filled.Send
import androidx.compose.material.icons.filled.Archive
import androidx.compose.material.icons.filled.AttachFile
import androidx.compose.material.icons.filled.Close
import androidx.compose.material.icons.filled.Delete
import androidx.compose.material.icons.filled.Description
import androidx.compose.material.icons.filled.Edit
import androidx.compose.material.icons.filled.Flag
import androidx.compose.material.icons.filled.Folder
import androidx.compose.material.icons.filled.FolderOff
import androidx.compose.material.icons.filled.Inbox
import androidx.compose.material.icons.filled.MarkEmailRead
import androidx.compose.material.icons.filled.MarkEmailUnread
import androidx.compose.material.icons.filled.Menu
import androidx.compose.material.icons.filled.MoreVert
import androidx.compose.material.icons.filled.Refresh
import androidx.compose.material.icons.filled.Report
import androidx.compose.material.icons.filled.Search
import androidx.compose.material.icons.filled.Work
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.Badge
import androidx.compose.material3.Button
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.DropdownMenu
import androidx.compose.material3.DropdownMenuItem
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.ExtendedFloatingActionButton
import androidx.compose.material3.HorizontalDivider
import androidx.compose.material3.Icon
import androidx.compose.material3.IconButton
import androidx.compose.material3.LinearProgressIndicator
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.ModalDrawerSheet
import androidx.compose.material3.ModalNavigationDrawer
import androidx.compose.material3.NavigationDrawerItem
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.Scaffold
import androidx.compose.material3.SnackbarHost
import androidx.compose.material3.SnackbarHostState
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.material3.TopAppBar
import androidx.compose.material3.pulltorefresh.PullToRefreshBox
import androidx.compose.material3.rememberDrawerState
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.derivedStateOf
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.vector.ImageVector
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.input.ImeAction
import androidx.compose.ui.text.input.KeyboardType
import androidx.compose.ui.text.input.PasswordVisualTransformation
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import com.sevenpi.app.data.MailAccess
import com.sevenpi.app.data.MailBox
import com.sevenpi.app.data.MailFolder
import com.sevenpi.app.data.MailListItem
import com.sevenpi.app.data.MailRef
import com.sevenpi.app.data.MailStore
import com.sevenpi.app.ui.common.Avatar
import com.sevenpi.app.ui.common.shortTime
import kotlinx.coroutines.launch

@Composable
fun MailboxScreen(mail: MailStore, onOpen: (MailListItem) -> Unit, onCompose: () -> Unit) {
    val access by mail.access.collectAsStateWithLifecycle()
    LaunchedEffect(Unit) { mail.start() }

    when (val a = access) {
        MailAccess.Ready -> MailList(mail, onOpen, onCompose)
        MailAccess.Checking -> Box(Modifier.fillMaxSize(), contentAlignment = Alignment.Center) { CircularProgressIndicator() }
        is MailAccess.Failed -> CenterMessage(a.message, "Try again") { mail.checkAccount() }
        is MailAccess.NeedsPassword -> MailboxPasswordForm(mail, a.address)
        is MailAccess.MustChangePassword -> MailboxChangePasswordForm(mail, a)
    }
}

@OptIn(ExperimentalMaterial3Api::class)
@Composable
private fun MailList(mail: MailStore, onOpen: (MailListItem) -> Unit, onCompose: () -> Unit) {
    val box by mail.box.collectAsStateWithLifecycle()
    val list by mail.list.collectAsStateWithLifecycle()
    val folders by mail.folders.collectAsStateWithLifecycle()
    val projects by mail.projects.collectAsStateWithLifecycle()
    val search by mail.search.collectAsStateWithLifecycle()
    val unreadOnly by mail.unreadOnly.collectAsStateWithLifecycle()
    val drawer = rememberDrawerState(androidx.compose.material3.DrawerValue.Closed)
    val scope = rememberCoroutineScope()
    val snackbar = remember { SnackbarHostState() }
    var searching by rememberSaveable { mutableStateOf(false) }
    var menu by remember { mutableStateOf(false) }
    var refreshing by remember { mutableStateOf(false) }
    var actionsFor by remember { mutableStateOf<MailListItem?>(null) }
    var confirmDelete by remember { mutableStateOf<MailListItem?>(null) }
    val listState = rememberLazyListState()

    fun act(done: String? = null, block: suspend () -> Unit) {
        scope.launch {
            try {
                block()
                done?.let { snackbar.showSnackbar(it) }
            } catch (e: Exception) {
                snackbar.showSnackbar(e.message ?: "That didn't work. Try again.")
            }
        }
    }

    // Load the next page when the user nears the end of the list.
    val nearEnd by remember {
        derivedStateOf {
            val last = listState.layoutInfo.visibleItemsInfo.lastOrNull()?.index ?: 0
            last >= listState.layoutInfo.totalItemsCount - 5
        }
    }
    LaunchedEffect(nearEnd, list.items.size) { if (nearEnd) mail.loadMore() }
    LaunchedEffect(list.loading) { if (!list.loading) refreshing = false }
    LaunchedEffect(box) { listState.scrollToItem(0) }

    val currentFolder = (box as? MailBox.Folder)?.let { b -> folders.firstOrNull { it.id == b.id } }
    val showRecipients = currentFolder?.role == "sent" || currentFolder?.role == "drafts"

    ModalNavigationDrawer(
        drawerState = drawer,
        drawerContent = {
            ModalDrawerSheet {
                FolderDrawer(
                    folders = folders,
                    projects = projects.projects,
                    selected = box,
                    onSelect = {
                        mail.select(it)
                        scope.launch { drawer.close() }
                    },
                )
            }
        },
    ) {
        Scaffold(
            snackbarHost = { SnackbarHost(snackbar) },
            topBar = {
                TopAppBar(
                    navigationIcon = {
                        IconButton(onClick = { scope.launch { drawer.open() } }) { Icon(Icons.Filled.Menu, "Folders") }
                    },
                    title = {
                        if (searching) {
                            OutlinedTextField(
                                value = search,
                                onValueChange = mail::setSearch,
                                placeholder = { Text("Search ${box.title}") },
                                singleLine = true,
                                keyboardOptions = KeyboardOptions(imeAction = ImeAction.Search),
                                keyboardActions = KeyboardActions(onSearch = { mail.runSearch() }),
                                modifier = Modifier.fillMaxWidth().padding(end = 8.dp),
                            )
                        } else {
                            Column {
                                Text(box.title, fontWeight = FontWeight.SemiBold, maxLines = 1, overflow = TextOverflow.Ellipsis)
                                val sub = when {
                                    unreadOnly -> "Unread only"
                                    box is MailBox.Project -> (box as MailBox.Project).name
                                    currentFolder != null && currentFolder.unread > 0 -> "${currentFolder.unread} unread"
                                    else -> mail.myAddress
                                }
                                if (sub.isNotBlank()) Text(
                                    sub,
                                    style = MaterialTheme.typography.labelMedium,
                                    color = MaterialTheme.colorScheme.onSurfaceVariant,
                                    maxLines = 1,
                                    overflow = TextOverflow.Ellipsis,
                                )
                            }
                        }
                    },
                    actions = {
                        IconButton(onClick = {
                            searching = !searching
                            if (!searching && search.isNotBlank()) {
                                mail.setSearch("")
                                mail.runSearch()
                            }
                        }) { Icon(if (searching) Icons.Filled.Close else Icons.Filled.Search, if (searching) "Close search" else "Search") }
                        Box {
                            IconButton(onClick = { menu = true }) { Icon(Icons.Filled.MoreVert, "More") }
                            DropdownMenu(expanded = menu, onDismissRequest = { menu = false }) {
                                if (box is MailBox.Folder) DropdownMenuItem(
                                    text = { Text(if (unreadOnly) "Show all" else "Unread only") },
                                    leadingIcon = { Icon(Icons.Filled.MarkEmailUnread, null) },
                                    onClick = { menu = false; mail.setUnreadOnly(!unreadOnly) },
                                )
                                DropdownMenuItem(
                                    text = { Text("Refresh") },
                                    leadingIcon = { Icon(Icons.Filled.Refresh, null) },
                                    onClick = { menu = false; mail.refreshAll() },
                                )
                            }
                        }
                    },
                )
            },
            floatingActionButton = {
                if (box is MailBox.Folder) ExtendedFloatingActionButton(
                    onClick = onCompose,
                    icon = { Icon(Icons.Filled.Edit, null) },
                    text = { Text("Compose") },
                )
            },
        ) { padding ->
            PullToRefreshBox(
                isRefreshing = refreshing,
                onRefresh = { refreshing = true; mail.refreshAll() },
                modifier = Modifier.fillMaxSize().padding(padding),
            ) {
                Column(Modifier.fillMaxSize()) {
                    if (list.loading && !refreshing) LinearProgressIndicator(Modifier.fillMaxWidth())
                    when {
                        list.items.isEmpty() && list.error != null -> CenterMessage(list.error!!, "Try again") { mail.reload() }
                        list.items.isEmpty() && !list.loading -> CenterMessage(
                            when {
                                search.isNotBlank() -> "No messages match \"$search\"."
                                unreadOnly -> "No unread messages."
                                else -> "No messages here."
                            }, null, null,
                        )
                        else -> LazyColumn(Modifier.fillMaxSize(), state = listState) {
                            items(list.items, key = { it.key }) { item ->
                                MailRow(
                                    item = item,
                                    showRecipients = showRecipients,
                                    onClick = { onOpen(item) },
                                    onLongClick = { if (item.ref is MailRef.Mailbox) actionsFor = item },
                                )
                                HorizontalDivider(Modifier.padding(start = 76.dp), thickness = 0.5.dp)
                            }
                            if (list.error != null) item {
                                TextButton(onClick = { mail.loadMore() }, Modifier.fillMaxWidth().padding(8.dp)) {
                                    Text("Couldn't load more. Tap to retry.")
                                }
                            }
                        }
                    }
                }
            }
        }
    }

    actionsFor?.let { item ->
        val ref = item.ref as MailRef.Mailbox
        AlertDialog(
            onDismissRequest = { actionsFor = null },
            title = { Text(item.subject.ifBlank { "(no subject)" }, maxLines = 2, overflow = TextOverflow.Ellipsis) },
            text = {
                Column {
                    ActionRow(if (item.seen) Icons.Filled.MarkEmailUnread else Icons.Filled.MarkEmailRead,
                        if (item.seen) "Mark as unread" else "Mark as read") {
                        actionsFor = null
                        act { mail.setSeen(ref, !item.seen) }
                    }
                    ActionRow(Icons.Filled.Flag, if (item.flagged) "Remove flag" else "Flag") {
                        actionsFor = null
                        act { mail.setFlagged(ref, !item.flagged) }
                    }
                    ActionRow(Icons.Filled.Delete, "Delete") {
                        actionsFor = null
                        // From Deleted Items it's permanent, so ask first; elsewhere it only moves there.
                        if (currentFolder?.role == "trash") confirmDelete = item
                        else act("Moved to Deleted Items") { mail.delete(ref) }
                    }
                }
            },
            confirmButton = { TextButton(onClick = { actionsFor = null }) { Text("Close") } },
        )
    }

    confirmDelete?.let { item ->
        val ref = item.ref as MailRef.Mailbox
        AlertDialog(
            onDismissRequest = { confirmDelete = null },
            title = { Text("Delete for good?") },
            text = { Text("This message is already in Deleted Items. Deleting it here removes it permanently.") },
            confirmButton = {
                TextButton(onClick = { confirmDelete = null; act("Deleted") { mail.delete(ref) } }) { Text("Delete") }
            },
            dismissButton = { TextButton(onClick = { confirmDelete = null }) { Text("Cancel") } },
        )
    }
}

@Composable
private fun ActionRow(icon: ImageVector, label: String, onClick: () -> Unit) {
    TextButton(onClick = onClick, modifier = Modifier.fillMaxWidth()) {
        Icon(icon, null)
        Spacer(Modifier.width(16.dp))
        Text(label, Modifier.weight(1f))
    }
}

@OptIn(ExperimentalFoundationApi::class)
@Composable
private fun MailRow(item: MailListItem, showRecipients: Boolean, onClick: () -> Unit, onLongClick: () -> Unit) {
    val unread = !item.seen
    val who = (if (showRecipients) item.to.ifBlank { item.from }.let { "To: $it" } else item.from).ifBlank { "(unknown sender)" }
    Row(
        Modifier.fillMaxWidth().combinedClickable(onClick = onClick, onLongClick = onLongClick)
            .padding(horizontal = 16.dp, vertical = 10.dp),
        verticalAlignment = Alignment.Top,
    ) {
        Box {
            Avatar(if (showRecipients) item.to else item.from)
            if (unread) Box(
                Modifier.size(10.dp).align(Alignment.TopStart).background(MaterialTheme.colorScheme.primary, CircleShape)
            )
        }
        Spacer(Modifier.width(16.dp))
        Column(Modifier.weight(1f)) {
            Row(verticalAlignment = Alignment.CenterVertically) {
                Text(
                    who,
                    style = MaterialTheme.typography.titleSmall,
                    fontWeight = if (unread) FontWeight.Bold else FontWeight.Normal,
                    maxLines = 1,
                    overflow = TextOverflow.Ellipsis,
                    modifier = Modifier.weight(1f),
                )
                if (item.hasAttachments) Icon(Icons.Filled.AttachFile, "Has attachments", Modifier.size(16.dp),
                    tint = MaterialTheme.colorScheme.onSurfaceVariant)
                if (item.flagged) Icon(Icons.Filled.Flag, "Flagged", Modifier.size(16.dp), tint = MaterialTheme.colorScheme.error)
                Spacer(Modifier.width(4.dp))
                Text(
                    shortTime(item.date),
                    style = MaterialTheme.typography.labelSmall,
                    color = if (unread) MaterialTheme.colorScheme.primary else MaterialTheme.colorScheme.onSurfaceVariant,
                )
            }
            Text(
                item.subject.ifBlank { "(no subject)" },
                style = MaterialTheme.typography.bodyMedium,
                fontWeight = if (unread) FontWeight.SemiBold else FontWeight.Normal,
                maxLines = 1,
                overflow = TextOverflow.Ellipsis,
            )
            if (item.preview.isNotBlank()) Text(
                item.preview,
                style = MaterialTheme.typography.bodySmall,
                color = MaterialTheme.colorScheme.onSurfaceVariant,
                maxLines = 2,
                overflow = TextOverflow.Ellipsis,
            )
        }
    }
}

@Composable
private fun FolderDrawer(
    folders: List<MailFolder>,
    projects: List<com.sevenpi.app.data.ProjectMailFolder>,
    selected: MailBox,
    onSelect: (MailBox) -> Unit,
) {
    Column(Modifier.fillMaxSize().verticalScroll(rememberScrollState()).padding(horizontal = 12.dp, vertical = 16.dp)) {
        Text("My Emails", style = MaterialTheme.typography.titleLarge, modifier = Modifier.padding(start = 16.dp, bottom = 12.dp))
        folders.filter { it.canSelect }.forEach { folder ->
            NavigationDrawerItem(
                icon = { Icon(folderIcon(folder.role), null) },
                label = { Text(folder.name, maxLines = 1, overflow = TextOverflow.Ellipsis) },
                badge = { if (folder.unread > 0) Badge { Text(folder.unread.toString()) } },
                selected = (selected as? MailBox.Folder)?.id == folder.id,
                onClick = { onSelect(MailBox.Folder(folder.id, folder.name, folder.role)) },
            )
        }
        if (projects.isNotEmpty()) {
            HorizontalDivider(Modifier.padding(vertical = 12.dp))
            Text("Project Emails", style = MaterialTheme.typography.titleSmall,
                color = MaterialTheme.colorScheme.onSurfaceVariant, modifier = Modifier.padding(start = 16.dp, bottom = 8.dp))
            projects.forEach { project ->
                val isProject = selected as? MailBox.Project
                NavigationDrawerItem(
                    icon = { Icon(Icons.Filled.Work, null) },
                    label = {
                        Column {
                            Text(project.projectId, maxLines = 1, overflow = TextOverflow.Ellipsis)
                            if (project.projectName.isNotBlank() && project.projectName != project.projectId) Text(
                                project.projectName, style = MaterialTheme.typography.labelSmall, maxLines = 1, overflow = TextOverflow.Ellipsis)
                        }
                    },
                    badge = { if (project.open > 0) Text(project.open.toString(), style = MaterialTheme.typography.labelMedium) },
                    selected = isProject?.projectId == project.projectId && isProject.state == "open",
                    onClick = { onSelect(MailBox.Project(project.projectId, project.projectName, "open")) },
                )
                if (project.closed > 0) NavigationDrawerItem(
                    icon = { Icon(Icons.Filled.FolderOff, null) },
                    label = { Text("Closed", style = MaterialTheme.typography.bodySmall) },
                    badge = { Text(project.closed.toString(), style = MaterialTheme.typography.labelMedium) },
                    selected = isProject?.projectId == project.projectId && isProject.state == "closed",
                    onClick = { onSelect(MailBox.Project(project.projectId, project.projectName, "closed")) },
                    modifier = Modifier.padding(start = 24.dp),
                )
            }
        }
    }
}

private fun folderIcon(role: String): ImageVector = when (role) {
    "inbox" -> Icons.Filled.Inbox
    "sent" -> Icons.AutoMirrored.Filled.Send
    "drafts" -> Icons.Filled.Description
    "trash" -> Icons.Filled.Delete
    "junk" -> Icons.Filled.Report
    "archive" -> Icons.Filled.Archive
    else -> Icons.Filled.Folder
}

@Composable
internal fun CenterMessage(text: String, action: String?, onAction: (() -> Unit)?) {
    Column(
        Modifier.fillMaxSize().padding(32.dp),
        verticalArrangement = Arrangement.Center,
        horizontalAlignment = Alignment.CenterHorizontally,
    ) {
        Text(text, textAlign = TextAlign.Center, color = MaterialTheme.colorScheme.onSurfaceVariant)
        if (action != null && onAction != null) {
            Spacer(Modifier.padding(8.dp))
            OutlinedButton(onClick = onAction) { Text(action) }
        }
    }
}

/** The stored mailbox password stopped working (or there isn't one): ask for it once. */
@Composable
private fun MailboxPasswordForm(mail: MailStore, address: String) {
    var password by remember { mutableStateOf("") }
    var busy by remember { mutableStateOf(false) }
    var error by remember { mutableStateOf<String?>(null) }
    val scope = rememberCoroutineScope()
    FormColumn {
        Text("Connect your mailbox", style = MaterialTheme.typography.titleLarge)
        Text("Enter the password for $address. It's the one you use for My Emails on the web.",
            color = MaterialTheme.colorScheme.onSurfaceVariant)
        PasswordField(password, { password = it }, "Mailbox password", ImeAction.Done)
        error?.let { Text(it, color = MaterialTheme.colorScheme.error) }
        Button(
            onClick = {
                busy = true
                error = null
                scope.launch {
                    try { mail.connect(password) } catch (e: Exception) { error = e.message } finally { busy = false }
                }
            },
            enabled = !busy && password.isNotEmpty(),
            modifier = Modifier.fillMaxWidth(),
        ) { Text(if (busy) "Connecting…" else "Connect") }
    }
}

/** The mailbox still has the default password, and the server requires a change before use. */
@Composable
private fun MailboxChangePasswordForm(mail: MailStore, state: MailAccess.MustChangePassword) {
    var current by remember { mutableStateOf("") }
    var new by remember { mutableStateOf("") }
    var confirm by remember { mutableStateOf("") }
    var busy by remember { mutableStateOf(false) }
    var error by remember { mutableStateOf<String?>(null) }
    val scope = rememberCoroutineScope()
    FormColumn {
        Text("Set a mailbox password", style = MaterialTheme.typography.titleLarge)
        if (!state.canChange) {
            Text(state.reason ?: "The mailbox password can't be changed right now. Contact IT.", color = MaterialTheme.colorScheme.error)
            OutlinedButton(onClick = { mail.checkAccount() }) { Text("Check again") }
            return@FormColumn
        }
        Text("${state.address} still has the starting password. Choose your own (at least 8 characters, with letters and numbers).",
            color = MaterialTheme.colorScheme.onSurfaceVariant)
        PasswordField(current, { current = it }, "Current mailbox password", ImeAction.Next)
        PasswordField(new, { new = it }, "New password", ImeAction.Next)
        PasswordField(confirm, { confirm = it }, "Type the new password again", ImeAction.Done)
        error?.let { Text(it, color = MaterialTheme.colorScheme.error) }
        Button(
            onClick = {
                if (new != confirm) {
                    error = "The new passwords don't match."
                    return@Button
                }
                busy = true
                error = null
                scope.launch {
                    try { mail.changePassword(current, new) } catch (e: Exception) { error = e.message } finally { busy = false }
                }
            },
            enabled = !busy && current.isNotEmpty() && new.length >= 8 && confirm.isNotEmpty(),
            modifier = Modifier.fillMaxWidth(),
        ) { Text(if (busy) "Saving…" else "Change password") }
    }
}

@Composable
private fun FormColumn(content: @Composable androidx.compose.foundation.layout.ColumnScope.() -> Unit) {
    Column(
        Modifier.fillMaxSize().verticalScroll(rememberScrollState()).padding(24.dp),
        verticalArrangement = Arrangement.spacedBy(16.dp, Alignment.CenterVertically),
        content = content,
    )
}

@Composable
private fun PasswordField(value: String, onChange: (String) -> Unit, label: String, ime: ImeAction) {
    OutlinedTextField(
        value = value,
        onValueChange = onChange,
        label = { Text(label) },
        singleLine = true,
        visualTransformation = PasswordVisualTransformation(),
        keyboardOptions = KeyboardOptions(keyboardType = KeyboardType.Password, imeAction = ime),
        modifier = Modifier.fillMaxWidth(),
    )
}
