package com.sevenpi.app.data

import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Job
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.flow.update
import kotlinx.coroutines.launch

/** What the mail list is showing. */
sealed interface MailBox {
    val title: String

    data class Folder(val id: String, override val title: String, val role: String) : MailBox
    data class Project(val projectId: String, val name: String, val state: String) : MailBox {
        override val title get() = if (state == "closed") "$projectId · Closed" else projectId
    }

    companion object {
        val Inbox = Folder("INBOX", "Inbox", "inbox")
    }
}

/** One row of the mail list, for mailbox and project messages alike. */
data class MailListItem(
    val ref: MailRef,
    val from: String,
    val to: String,
    val subject: String,
    val preview: String,
    val date: String?,
    val seen: Boolean,
    val flagged: Boolean,
    val answered: Boolean,
    val hasAttachments: Boolean,
) {
    val key: String get() = when (ref) {
        is MailRef.Mailbox -> "m:${ref.folder}:${ref.uid}"
        is MailRef.Project -> "p:${ref.projectId}:${ref.state}:${ref.file}"
    }
}

data class MailListState(
    val items: List<MailListItem> = emptyList(),
    val total: Int = 0,
    val page: Int = 0,
    val loading: Boolean = false,
    val error: String? = null,
) {
    val canLoadMore: Boolean get() = !loading && error == null && items.size < total
}

/** Whether My Emails can be used yet. */
sealed interface MailAccess {
    data object Checking : MailAccess
    data object Ready : MailAccess
    /** The stored mailbox password didn't work: ask for it. */
    data class NeedsPassword(val address: String) : MailAccess
    /** The mailbox still has the default password and the server wants it changed first. */
    data class MustChangePassword(val address: String, val canChange: Boolean, val reason: String?) : MailAccess
    data class Failed(val message: String) : MailAccess
}

/**
 * The state behind the Email tab: folders, project folders, and the current list. It lives as long
 * as the app, so going into a message and back keeps the list and scroll position.
 */
class MailStore(
    val api: MailApi,
    private val sessions: SessionManager,
    private val scope: CoroutineScope,
) {
    private val _access = MutableStateFlow<MailAccess>(MailAccess.Checking)
    val access: StateFlow<MailAccess> = _access.asStateFlow()

    private val _folders = MutableStateFlow<List<MailFolder>>(emptyList())
    val folders: StateFlow<List<MailFolder>> = _folders.asStateFlow()

    private val _projects = MutableStateFlow(ProjectMailFolders())
    val projects: StateFlow<ProjectMailFolders> = _projects.asStateFlow()

    private val _box = MutableStateFlow<MailBox>(MailBox.Inbox)
    val box: StateFlow<MailBox> = _box.asStateFlow()

    private val _list = MutableStateFlow(MailListState())
    val list: StateFlow<MailListState> = _list.asStateFlow()

    private val _search = MutableStateFlow("")
    val search: StateFlow<String> = _search.asStateFlow()

    private val _unreadOnly = MutableStateFlow(false)
    val unreadOnly: StateFlow<Boolean> = _unreadOnly.asStateFlow()

    private var signature: String? = null
    private var listJob: Job? = null
    private var started = false

    /** The signed-in user's mailbox address (known once the account was checked). */
    var myAddress: String = ""
        private set

    /** Checks the mailbox and loads folders and the first page, once per sign-in (or again after an error). */
    fun start() {
        if (started && _access.value !is MailAccess.Failed) return
        started = true
        checkAccount()
    }

    fun checkAccount() {
        _access.value = MailAccess.Checking
        scope.launch {
            try {
                val account = api.account()
                myAddress = account.emailAddress
                _access.value = when {
                    !account.connected -> MailAccess.NeedsPassword(account.emailAddress)
                    account.mustChangePassword -> MailAccess.MustChangePassword(
                        account.emailAddress, account.canChangePassword, account.changePasswordUnavailableReason)
                    else -> MailAccess.Ready
                }
                if (_access.value == MailAccess.Ready) refreshAll()
            } catch (e: Exception) {
                _access.value = MailAccess.Failed(e.message ?: "Couldn't open My Emails.")
            }
        }
    }

    suspend fun connect(password: String) {
        api.connect(password)
        checkAccount()
    }

    suspend fun changePassword(current: String, new: String) {
        api.changePassword(current, new)
        checkAccount()
    }

    /** Folders, project folders and the first page of the current list. */
    fun refreshAll() {
        refreshFolders()
        reload()
    }

    fun refreshFolders() {
        scope.launch {
            runCatching { api.folders() }.onSuccess { _folders.value = it }.onFailure(::onFailure)
            runCatching { api.projectFolders() }.onSuccess { _projects.value = it }
        }
    }

    fun select(box: MailBox) {
        if (box == _box.value) return
        _box.value = box
        _search.value = ""
        _unreadOnly.value = false
        reload()
    }

    fun setSearch(text: String) {
        _search.value = text
    }

    /** Runs the search typed so far. */
    fun runSearch() = reload()

    fun setUnreadOnly(value: Boolean) {
        if (_unreadOnly.value == value) return
        _unreadOnly.value = value
        reload()
    }

    /** First page of the current list (keeps the old rows on screen until the new ones arrive). */
    fun reload() = load(page = 1)

    fun loadMore() {
        val state = _list.value
        if (state.canLoadMore) load(page = state.page + 1)
    }

    private fun load(page: Int) {
        listJob?.cancel()
        val box = _box.value
        val search = _search.value
        val unreadOnly = _unreadOnly.value
        _list.update { it.copy(loading = true, error = null) }
        listJob = scope.launch {
            try {
                val (rows, total) = when (box) {
                    is MailBox.Folder -> api.messages(box.id, page, search, unreadOnly).let { p ->
                        p.messages.map { it.toItem(box.id) } to p.total
                    }
                    is MailBox.Project -> api.projectMessages(box.projectId, box.state, page, search).let { p ->
                        p.messages.map { it.toItem(box) } to p.total
                    }
                }
                _list.update { old ->
                    val merged = if (page == 1) rows else (old.items + rows).distinctBy { it.key }
                    MailListState(items = merged, total = total, page = page)
                }
            } catch (e: kotlinx.coroutines.CancellationException) {
                throw e
            } catch (e: Exception) {
                onFailure(e)
                _list.update { it.copy(loading = false, error = e.message ?: "Couldn't load messages.") }
            }
        }
    }

    /** The message was opened (the server marks it read when it's fetched). */
    fun markOpened(ref: MailRef) {
        if (ref !is MailRef.Mailbox) return
        val wasUnread = _list.value.items.any { it.ref == ref && !it.seen }
        replaceItem(ref) { it.copy(seen = true) }
        if (wasUnread) adjustUnread(ref.folder, -1)
    }

    suspend fun setSeen(ref: MailRef.Mailbox, seen: Boolean) {
        api.setFlags(ref.folder, listOf(ref.uid), seen = seen)
        val changed = _list.value.items.any { it.ref == ref && it.seen != seen }
        replaceItem(ref) { it.copy(seen = seen) }
        if (changed) adjustUnread(ref.folder, if (seen) -1 else 1)
    }

    suspend fun setFlagged(ref: MailRef.Mailbox, flagged: Boolean) {
        api.setFlags(ref.folder, listOf(ref.uid), flagged = flagged)
        replaceItem(ref) { it.copy(flagged = flagged) }
    }

    suspend fun delete(ref: MailRef.Mailbox) {
        api.delete(ref.folder, listOf(ref.uid))
        removeItem(ref)
        refreshFolders()
    }

    suspend fun move(ref: MailRef.Mailbox, target: String) {
        api.move(ref.folder, listOf(ref.uid), target)
        removeItem(ref)
        refreshFolders()
    }

    suspend fun moveProject(ref: MailRef.Project, to: String) {
        api.moveProjectMessage(ref.projectId, ref.file, ref.state, to)
        removeItem(ref)
        refreshFolders()
    }

    /** The user's signature from My Emails settings (fetched once; empty when there's none). */
    suspend fun signatureHtml(): String =
        signature ?: runCatching { api.settings().signatureHtml }.getOrDefault("").also { signature = it }

    fun clear() {
        listJob?.cancel()
        started = false
        signature = null
        myAddress = ""
        _access.value = MailAccess.Checking
        _folders.value = emptyList()
        _projects.value = ProjectMailFolders()
        _box.value = MailBox.Inbox
        _list.value = MailListState()
        _search.value = ""
        _unreadOnly.value = false
    }

    fun folderId(role: String): String? = _folders.value.firstOrNull { it.role == role }?.id

    private fun replaceItem(ref: MailRef, change: (MailListItem) -> MailListItem) =
        _list.update { s -> s.copy(items = s.items.map { if (it.ref == ref) change(it) else it }) }

    private fun removeItem(ref: MailRef) =
        _list.update { s -> s.copy(items = s.items.filterNot { it.ref == ref }, total = (s.total - 1).coerceAtLeast(0)) }

    private fun adjustUnread(folder: String, delta: Int) =
        _folders.update { list -> list.map { if (it.id == folder) it.copy(unread = (it.unread + delta).coerceAtLeast(0)) else it } }

    /** A mailbox password problem shows up on any call; send the user back to the password step. */
    private fun onFailure(e: Throwable) {
        if (e is ApiException && e.status == 409) checkAccount()
    }

    private fun MailSummary.toItem(listFolder: String) = MailListItem(
        ref = MailRef.Mailbox(folder.ifBlank { listFolder }, uid),
        from = from?.label.orEmpty(),
        to = to.joinToString(", ") { it.label },
        subject = subject,
        preview = preview,
        date = date,
        seen = seen,
        flagged = flagged,
        answered = answered,
        hasAttachments = hasAttachments,
    )

    private fun ProjectMailSummary.toItem(box: MailBox.Project) = MailListItem(
        ref = MailRef.Project(box.projectId, box.state, file),
        from = from?.label.orEmpty(),
        to = to.joinToString(", ") { it.label },
        subject = subject,
        preview = "",
        date = date,
        seen = true,
        flagged = false,
        answered = false,
        hasAttachments = hasAttachments,
    )
}
