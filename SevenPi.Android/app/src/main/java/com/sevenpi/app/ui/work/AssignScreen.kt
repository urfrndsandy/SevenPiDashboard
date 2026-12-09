package com.sevenpi.app.ui.work

import androidx.activity.compose.BackHandler
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.ExperimentalLayoutApi
import androidx.compose.foundation.layout.FlowRow
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.automirrored.filled.ArrowBack
import androidx.compose.material.icons.filled.Close
import androidx.compose.material.icons.filled.PersonAdd
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.Button
import androidx.compose.material3.Checkbox
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.HorizontalDivider
import androidx.compose.material3.Icon
import androidx.compose.material3.IconButton
import androidx.compose.material3.InputChip
import androidx.compose.material3.LinearProgressIndicator
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.Scaffold
import androidx.compose.material3.SnackbarHost
import androidx.compose.material3.SnackbarHostState
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.material3.TopAppBar
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateListOf
import androidx.compose.runtime.mutableStateMapOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import com.sevenpi.app.data.Departments
import com.sevenpi.app.data.WorkPerson
import com.sevenpi.app.data.WorkStore
import kotlinx.coroutines.launch

/** Choose who works on each department of one shipment, then save all three at once. */
@OptIn(ExperimentalMaterial3Api::class, ExperimentalLayoutApi::class)
@Composable
fun AssignScreen(work: WorkStore, shipmentId: Int, onBack: () -> Unit) {
    val shipment = remember(shipmentId) { work.shipment(shipmentId) }
    val scope = rememberCoroutineScope()
    val snackbar = remember { SnackbarHostState() }
    val chosen = remember {
        mutableStateMapOf<String, List<String>>().apply { Departments.forEach { put(it, shipment?.assigned(it).orEmpty()) } }
    }
    val people = remember { mutableStateListOf<WorkPerson>() }
    var picking by remember { mutableStateOf<String?>(null) }
    var busy by remember { mutableStateOf(false) }
    var askLeave by remember { mutableStateOf(false) }
    val dirty = shipment != null && Departments.any { chosen[it].orEmpty().toSet() != shipment.assigned(it).toSet() }

    LaunchedEffect(Unit) {
        try {
            people.addAll(work.people())
        } catch (e: Exception) {
            snackbar.showSnackbar(e.message ?: "Couldn't load the people list.")
        }
    }

    fun save() {
        if (shipment == null || busy) return
        busy = true
        scope.launch {
            try {
                work.assign(shipment, Departments.associateWith { chosen[it].orEmpty() })
                onBack()
            } catch (e: Exception) {
                snackbar.showSnackbar(e.message ?: "Couldn't save. Try again.")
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
                title = { Text("Allot work") },
                navigationIcon = {
                    IconButton(onClick = { if (dirty) askLeave = true else onBack() }) { Icon(Icons.AutoMirrored.Filled.ArrowBack, "Back") }
                },
                actions = { TextButton(onClick = ::save, enabled = dirty && !busy) { Text("Save") } },
            )
        },
    ) { padding ->
        if (shipment == null) {
            CenterText("This shipment isn't on the board any more.", "Back", onBack)
            return@Scaffold
        }
        Column(Modifier.fillMaxSize().padding(padding).verticalScroll(rememberScrollState())) {
            if (busy) LinearProgressIndicator(Modifier.fillMaxWidth())
            ShipmentCard(shipment, onClick = null)
            Text(dayLabel(shipment.day), style = MaterialTheme.typography.labelMedium,
                color = MaterialTheme.colorScheme.onSurfaceVariant, modifier = Modifier.padding(horizontal = 16.dp))
            val hours = shipment.departmentHours
            Departments.forEachIndexed { index, department ->
                HorizontalDivider(Modifier.padding(top = 12.dp))
                Row(Modifier.fillMaxWidth().padding(start = 16.dp, end = 8.dp, top = 8.dp), verticalAlignment = Alignment.CenterVertically) {
                    Text(
                        department + hoursText(hours[index]).let { if (it.isBlank()) "" else " · $it" },
                        style = MaterialTheme.typography.titleSmall,
                        modifier = Modifier.weight(1f),
                    )
                    OutlinedButton(onClick = { picking = department }, enabled = !busy) {
                        Icon(Icons.Filled.PersonAdd, null, Modifier.size(18.dp))
                        Text("  Choose")
                    }
                }
                FlowRow(Modifier.padding(horizontal = 16.dp), horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                    val names = chosen[department].orEmpty()
                    if (names.isEmpty()) Text("Nobody yet", style = MaterialTheme.typography.bodySmall,
                        color = MaterialTheme.colorScheme.onSurfaceVariant, modifier = Modifier.padding(vertical = 8.dp))
                    names.forEach { name ->
                        InputChip(
                            selected = false,
                            onClick = { chosen[department] = names - name },
                            label = { Text(name) },
                            trailingIcon = { Icon(Icons.Filled.Close, "Remove $name", Modifier.size(16.dp)) },
                        )
                    }
                }
            }
            Button(
                onClick = ::save,
                enabled = dirty && !busy,
                modifier = Modifier.fillMaxWidth().padding(16.dp),
            ) { Text(if (busy) "Saving…" else "Save") }
        }
    }

    picking?.let { department ->
        PeoplePicker(
            department = department,
            people = people,
            selected = chosen[department].orEmpty(),
            onDone = { chosen[department] = it; picking = null },
            onDismiss = { picking = null },
        )
    }

    if (askLeave) AlertDialog(
        onDismissRequest = { askLeave = false },
        title = { Text("Save the allotment?") },
        text = { Text("You've changed who works on this shipment.") },
        confirmButton = { TextButton(onClick = { askLeave = false; save() }) { Text("Save") } },
        dismissButton = {
            Row {
                TextButton(onClick = { askLeave = false; onBack() }) { Text("Discard") }
                TextButton(onClick = { askLeave = false }) { Text("Keep editing") }
            }
        },
    )
}

/** Multi-select list of people, with those from [department] first. */
@Composable
private fun PeoplePicker(
    department: String,
    people: List<WorkPerson>,
    selected: List<String>,
    onDone: (List<String>) -> Unit,
    onDismiss: () -> Unit,
) {
    var query by remember { mutableStateOf("") }
    val picked = remember { mutableStateListOf<String>().apply { addAll(selected) } }
    val shown = remember(query, people) {
        val q = query.trim()
        people
            .filter { q.isEmpty() || it.name.contains(q, true) || it.teamPosition.contains(q, true) || it.department.contains(q, true) }
            .sortedWith(compareBy({ !it.department.contains(department, true) }, { it.name.lowercase() }))
    }
    AlertDialog(
        onDismissRequest = onDismiss,
        title = { Text("$department team") },
        text = {
            Column {
                OutlinedTextField(
                    value = query,
                    onValueChange = { query = it },
                    placeholder = { Text("Search name or team") },
                    singleLine = true,
                    modifier = Modifier.fillMaxWidth(),
                )
                if (people.isEmpty()) LinearProgressIndicator(Modifier.fillMaxWidth().padding(top = 8.dp))
                LazyColumn(Modifier.fillMaxWidth().heightIn(max = 380.dp)) {
                    items(shown, key = { it.name }) { person ->
                        val on = picked.any { it.equals(person.name, true) }
                        Row(
                            Modifier.fillMaxWidth().clickable {
                                if (on) picked.removeAll { it.equals(person.name, true) } else picked.add(person.name)
                            }.padding(vertical = 4.dp),
                            verticalAlignment = Alignment.CenterVertically,
                        ) {
                            Checkbox(checked = on, onCheckedChange = null)
                            Column(Modifier.padding(start = 8.dp)) {
                                Text(person.name, maxLines = 1, overflow = TextOverflow.Ellipsis)
                                Text(
                                    listOf(person.teamPosition, person.department).filter { it.isNotBlank() }.joinToString(" · "),
                                    style = MaterialTheme.typography.bodySmall,
                                    color = MaterialTheme.colorScheme.onSurfaceVariant,
                                )
                            }
                        }
                    }
                }
            }
        },
        confirmButton = { TextButton(onClick = { onDone(picked.toList()) }) { Text("Done (${picked.size})") } },
        dismissButton = { TextButton(onClick = onDismiss) { Text("Cancel") } },
    )
}
