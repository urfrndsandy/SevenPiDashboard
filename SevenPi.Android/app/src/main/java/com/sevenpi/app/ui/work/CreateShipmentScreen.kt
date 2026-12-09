package com.sevenpi.app.ui.work

import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.foundation.verticalScroll
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.automirrored.filled.ArrowBack
import androidx.compose.material.icons.filled.ArrowDropDown
import androidx.compose.material.icons.filled.CalendarMonth
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.Button
import androidx.compose.material3.DatePicker
import androidx.compose.material3.DatePickerDialog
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
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.material3.TopAppBar
import androidx.compose.material3.rememberDatePickerState
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.setValue
import androidx.compose.ui.Modifier
import androidx.compose.ui.text.input.KeyboardType
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import com.sevenpi.app.data.CreateShipmentRequest
import com.sevenpi.app.data.OpenProject
import com.sevenpi.app.data.ShipmentChoices
import com.sevenpi.app.data.WorkStore
import kotlinx.coroutines.launch
import java.time.Instant
import java.time.LocalDate
import java.time.ZoneOffset

/** The web dashboard's Create Shipment form: project, type/element/stage, description and hours per department. */
@OptIn(ExperimentalMaterial3Api::class)
@Composable
fun CreateShipmentScreen(work: WorkStore, onBack: () -> Unit) {
    val scope = rememberCoroutineScope()
    val snackbar = remember { SnackbarHostState() }
    var projects by remember { mutableStateOf<List<OpenProject>>(emptyList()) }
    var project by remember { mutableStateOf<OpenProject?>(null) }
    var date by remember { mutableStateOf(LocalDate.now()) }
    var type by remember { mutableStateOf(ShipmentChoices.types.first()) }
    var element by remember { mutableStateOf(ShipmentChoices.elements.first()) }
    var stage by remember { mutableStateOf("IFC") }
    var role by remember { mutableStateOf("") }
    var description by remember { mutableStateOf("") }
    var modelHours by remember { mutableStateOf("") }
    var editHours by remember { mutableStateOf("") }
    var checkHours by remember { mutableStateOf("") }
    var pickingProject by remember { mutableStateOf(false) }
    var pickingDate by remember { mutableStateOf(false) }
    var busy by remember { mutableStateOf(false) }

    LaunchedEffect(Unit) {
        try {
            projects = work.projects()
        } catch (e: Exception) {
            snackbar.showSnackbar(e.message ?: "Couldn't load the project list.")
        }
    }

    fun hours(text: String) = text.trim().replace(',', '.').toDoubleOrNull() ?: 0.0
    fun hoursPart(text: String) = hours(text).let { if (it % 1.0 == 0.0) it.toLong().toString() else it.toString() }

    fun save() {
        val p = project
        val problem = when {
            p == null -> "Choose a project."
            description.isBlank() -> "Enter a description."
            hours(modelHours) + hours(editHours) + hours(checkHours) <= 0.0 -> "Enter hours for at least one department."
            else -> null
        }
        if (problem != null) {
            scope.launch { snackbar.showSnackbar(problem) }
            return
        }
        busy = true
        scope.launch {
            try {
                work.create(CreateShipmentRequest(
                    date = date.toString(),
                    projectId = p!!.projectId,
                    clientId = p.clientId,
                    type = type,
                    element = element,
                    stage = stage,
                    role = role,
                    hours = "${hoursPart(modelHours)}|${hoursPart(editHours)}|${hoursPart(checkHours)}",
                    description = description.trim(),
                ))
                onBack()
            } catch (e: Exception) {
                snackbar.showSnackbar(e.message ?: "Couldn't create the shipment.")
            } finally {
                busy = false
            }
        }
    }

    Scaffold(
        snackbarHost = { SnackbarHost(snackbar) },
        topBar = {
            TopAppBar(
                title = { Text("New shipment") },
                navigationIcon = { IconButton(onClick = onBack) { Icon(Icons.AutoMirrored.Filled.ArrowBack, "Back") } },
                actions = { TextButton(onClick = ::save, enabled = !busy) { Text("Create") } },
            )
        },
    ) { padding ->
        Column(
            Modifier.fillMaxSize().padding(padding).verticalScroll(rememberScrollState()).padding(16.dp),
            verticalArrangement = Arrangement.spacedBy(12.dp),
        ) {
            if (busy) LinearProgressIndicator(Modifier.fillMaxWidth())
            PickerField("Date", dayLabel(date) + " (" + date + ")", Icons.Filled.CalendarMonth) { pickingDate = true }
            PickerField(
                "Project",
                project?.let { "${it.projectId} · ${it.projectName}\n${it.clientName}" } ?: if (projects.isEmpty()) "Loading…" else "Choose a project",
                Icons.Filled.ArrowDropDown,
            ) { if (projects.isNotEmpty()) pickingProject = true }
            Choice("Type", type, ShipmentChoices.types) { type = it }
            Choice("Element", element, ShipmentChoices.elements) { element = it }
            Choice("Stage", stage, ShipmentChoices.stages) { stage = it }
            Choice("Role", role.ifBlank { "All roles" }, listOf("All roles", "Modeler", "Editor", "Checker")) {
                role = if (it == "All roles") "" else it
            }
            OutlinedTextField(
                value = description,
                onValueChange = { description = it },
                label = { Text("Description") },
                minLines = 2,
                modifier = Modifier.fillMaxWidth(),
            )
            Text("Hours", style = MaterialTheme.typography.titleSmall)
            Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                HoursField("Modeling", modelHours, Modifier.weight(1f)) { modelHours = it }
                HoursField("Editing", editHours, Modifier.weight(1f)) { editHours = it }
                HoursField("Checking", checkHours, Modifier.weight(1f)) { checkHours = it }
            }
            Button(onClick = ::save, enabled = !busy, modifier = Modifier.fillMaxWidth()) {
                Text(if (busy) "Creating…" else "Create shipment")
            }
        }
    }

    if (pickingDate) {
        val state = rememberDatePickerState(initialSelectedDateMillis = date.atStartOfDay(ZoneOffset.UTC).toInstant().toEpochMilli())
        DatePickerDialog(
            onDismissRequest = { pickingDate = false },
            confirmButton = {
                TextButton(onClick = {
                    state.selectedDateMillis?.let { date = Instant.ofEpochMilli(it).atZone(ZoneOffset.UTC).toLocalDate() }
                    pickingDate = false
                }) { Text("OK") }
            },
            dismissButton = { TextButton(onClick = { pickingDate = false }) { Text("Cancel") } },
        ) { DatePicker(state = state) }
    }

    if (pickingProject) ProjectPicker(projects, onPick = { project = it; pickingProject = false }, onDismiss = { pickingProject = false })
}

@Composable
private fun PickerField(label: String, value: String, icon: androidx.compose.ui.graphics.vector.ImageVector, onClick: () -> Unit) {
    Box {
        OutlinedTextField(
            value = value,
            onValueChange = {},
            readOnly = true,
            label = { Text(label) },
            trailingIcon = { Icon(icon, null) },
            modifier = Modifier.fillMaxWidth(),
        )
        // The read-only field swallows taps; this transparent layer opens the picker instead.
        Box(Modifier.matchParentSize().clickable(onClick = onClick))
    }
}

@Composable
private fun Choice(label: String, value: String, options: List<String>, onPick: (String) -> Unit) {
    var open by remember { mutableStateOf(false) }
    Box {
        PickerField(label, value, Icons.Filled.ArrowDropDown) { open = true }
        DropdownMenu(expanded = open, onDismissRequest = { open = false }) {
            options.forEach { option ->
                DropdownMenuItem(text = { Text(option) }, onClick = { onPick(option); open = false })
            }
        }
    }
}

@Composable
private fun HoursField(label: String, value: String, modifier: Modifier, onChange: (String) -> Unit) {
    OutlinedTextField(
        value = value,
        onValueChange = { if (it.length <= 6 && it.all { c -> c.isDigit() || c == '.' || c == ',' }) onChange(it) },
        label = { Text(label) },
        singleLine = true,
        keyboardOptions = KeyboardOptions(keyboardType = KeyboardType.Decimal),
        modifier = modifier,
    )
}

@Composable
private fun ProjectPicker(projects: List<OpenProject>, onPick: (OpenProject) -> Unit, onDismiss: () -> Unit) {
    var query by remember { mutableStateOf("") }
    val shown = remember(query, projects) {
        val q = query.trim()
        if (q.isEmpty()) projects
        else projects.filter { it.projectId.contains(q, true) || it.projectName.contains(q, true) || it.clientName.contains(q, true) }
    }
    AlertDialog(
        onDismissRequest = onDismiss,
        title = { Text("Project") },
        text = {
            Column {
                OutlinedTextField(
                    value = query,
                    onValueChange = { query = it },
                    placeholder = { Text("Search project or client") },
                    singleLine = true,
                    modifier = Modifier.fillMaxWidth(),
                )
                LazyColumn(Modifier.fillMaxWidth().heightIn(max = 400.dp)) {
                    items(shown, key = { it.clientId + "/" + it.projectId }) { p ->
                        Column(Modifier.fillMaxWidth().clickable { onPick(p) }.padding(vertical = 8.dp)) {
                            Text("${p.projectId} · ${p.projectName}", maxLines = 1, overflow = TextOverflow.Ellipsis)
                            Text(p.clientName, style = MaterialTheme.typography.bodySmall, color = MaterialTheme.colorScheme.onSurfaceVariant)
                        }
                    }
                }
            }
        },
        confirmButton = { TextButton(onClick = onDismiss) { Text("Cancel") } },
    )
}
