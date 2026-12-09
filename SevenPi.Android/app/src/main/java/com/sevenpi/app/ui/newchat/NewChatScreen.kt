package com.sevenpi.app.ui.newchat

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
import androidx.compose.foundation.lazy.LazyRow
import androidx.compose.foundation.lazy.items
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.automirrored.filled.ArrowBack
import androidx.compose.material.icons.filled.Close
import androidx.compose.material.icons.filled.Groups
import androidx.compose.material3.Button
import androidx.compose.material3.Checkbox
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.FilterChip
import androidx.compose.material3.Icon
import androidx.compose.material3.IconButton
import androidx.compose.material3.InputChip
import androidx.compose.material3.LinearProgressIndicator
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.Scaffold
import androidx.compose.material3.Text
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
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import com.sevenpi.app.data.ChatRepository
import com.sevenpi.app.data.DirectoryUser
import com.sevenpi.app.ui.common.Avatar
import kotlinx.coroutines.delay
import kotlinx.coroutines.launch

@OptIn(ExperimentalMaterial3Api::class)
@Composable
fun NewChatScreen(chat: ChatRepository, onBack: () -> Unit, onStarted: (String) -> Unit) {
    var query by remember { mutableStateOf("") }
    var results by remember { mutableStateOf<List<DirectoryUser>>(emptyList()) }
    var loading by remember { mutableStateOf(false) }
    var error by remember { mutableStateOf<String?>(null) }
    var groupMode by remember { mutableStateOf(false) }
    var groupName by remember { mutableStateOf("") }
    var busy by remember { mutableStateOf(false) }
    val selected = remember { mutableStateListOf<DirectoryUser>() }
    val scope = rememberCoroutineScope()

    // Search as the user types (the server matches name and email), after a short pause.
    LaunchedEffect(query) {
        delay(if (query.isEmpty()) 0 else 300)
        loading = true
        error = null
        try {
            results = chat.searchPeople(query.trim())
        } catch (e: Exception) {
            error = e.message ?: "Couldn't search people."
        } finally {
            loading = false
        }
    }

    fun start(action: suspend () -> String) {
        if (busy) return
        busy = true
        error = null
        scope.launch {
            try {
                onStarted(action())
            } catch (e: Exception) {
                error = e.message ?: "Couldn't start the chat."
            } finally {
                busy = false
            }
        }
    }

    Scaffold(
        topBar = {
            TopAppBar(
                title = { Text(if (groupMode) "New group" else "New chat") },
                navigationIcon = { IconButton(onClick = onBack) { Icon(Icons.AutoMirrored.Filled.ArrowBack, "Back") } },
            )
        },
        bottomBar = {
            if (groupMode) {
                Column(Modifier.fillMaxWidth().padding(16.dp), verticalArrangement = Arrangement.spacedBy(8.dp)) {
                    OutlinedTextField(
                        value = groupName,
                        onValueChange = { if (it.length <= 120) groupName = it },
                        label = { Text("Group name") },
                        singleLine = true,
                        modifier = Modifier.fillMaxWidth(),
                    )
                    Button(
                        onClick = { start { chat.startGroupChat(groupName.trim(), selected.map { it.employeeId }) } },
                        enabled = !busy && selected.size >= 2 && groupName.isNotBlank(),
                        modifier = Modifier.fillMaxWidth(),
                    ) { Text(if (selected.size < 2) "Choose at least 2 people" else "Create group (${selected.size})") }
                }
            }
        },
    ) { padding ->
        Column(Modifier.fillMaxSize().padding(padding)) {
            OutlinedTextField(
                value = query,
                onValueChange = { query = it },
                placeholder = { Text("Search by name or email") },
                singleLine = true,
                modifier = Modifier.fillMaxWidth().padding(horizontal = 16.dp, vertical = 8.dp),
            )
            Row(Modifier.padding(horizontal = 16.dp), horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                FilterChip(
                    selected = groupMode,
                    onClick = { groupMode = !groupMode; if (!groupMode) selected.clear() },
                    label = { Text("Group chat") },
                    leadingIcon = { Icon(Icons.Filled.Groups, null) },
                )
            }
            if (groupMode && selected.isNotEmpty()) {
                LazyRow(
                    Modifier.fillMaxWidth().padding(vertical = 8.dp),
                    horizontalArrangement = Arrangement.spacedBy(8.dp),
                    contentPadding = androidx.compose.foundation.layout.PaddingValues(horizontal = 16.dp),
                ) {
                    items(selected, key = { it.employeeId }) { person ->
                        InputChip(
                            selected = true,
                            onClick = { selected.remove(person) },
                            label = { Text(person.displayName.substringBefore(' ')) },
                            trailingIcon = { Icon(Icons.Filled.Close, "Remove", Modifier.padding(0.dp)) },
                        )
                    }
                }
            }
            if (loading || busy) LinearProgressIndicator(Modifier.fillMaxWidth())
            error?.let { Text(it, color = MaterialTheme.colorScheme.error, modifier = Modifier.padding(16.dp)) }
            LazyColumn(Modifier.fillMaxSize()) {
                items(results, key = { it.employeeId }) { person ->
                    val isSelected = selected.any { it.employeeId == person.employeeId }
                    Row(
                        Modifier.fillMaxWidth().clickable(enabled = !busy) {
                            if (groupMode) {
                                if (isSelected) selected.removeAll { it.employeeId == person.employeeId }
                                else if (selected.size < 49) selected.add(person)
                            } else {
                                start { chat.startDirectChat(person.employeeId) }
                            }
                        }.padding(horizontal = 16.dp, vertical = 10.dp),
                        verticalAlignment = Alignment.CenterVertically,
                    ) {
                        Avatar(person.displayName, presence = person.presence)
                        Spacer(Modifier.width(16.dp))
                        Column(Modifier.weight(1f)) {
                            Text(person.displayName, style = MaterialTheme.typography.titleMedium, maxLines = 1, overflow = TextOverflow.Ellipsis)
                            Text(person.emailAddress, style = MaterialTheme.typography.bodySmall, color = MaterialTheme.colorScheme.onSurfaceVariant, maxLines = 1)
                        }
                        if (groupMode) Box { Checkbox(checked = isSelected, onCheckedChange = null) }
                    }
                }
            }
        }
    }
}
