package com.sevenpi.app.ui.work

import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.ExperimentalLayoutApi
import androidx.compose.foundation.layout.FlowRow
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.automirrored.filled.KeyboardArrowLeft
import androidx.compose.material.icons.automirrored.filled.KeyboardArrowRight
import androidx.compose.material.icons.filled.Add
import androidx.compose.material.icons.filled.CheckCircle
import androidx.compose.material.icons.filled.Refresh
import androidx.compose.material.icons.filled.Warning
import androidx.compose.material3.Card
import androidx.compose.material3.CardDefaults
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.ExtendedFloatingActionButton
import androidx.compose.material3.Icon
import androidx.compose.material3.IconButton
import androidx.compose.material3.LinearProgressIndicator
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.PrimaryTabRow
import androidx.compose.material3.Scaffold
import androidx.compose.material3.Tab
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.material3.TopAppBar
import androidx.compose.material3.pulltorefresh.PullToRefreshBox
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import com.sevenpi.app.data.Departments
import com.sevenpi.app.data.MyTask
import com.sevenpi.app.data.WorkShipment
import com.sevenpi.app.data.WorkStore
import java.time.LocalDate
import java.time.format.DateTimeFormatter

private val DayFormat = DateTimeFormatter.ofPattern("EEE, d MMM")
private val ShortDay = DateTimeFormatter.ofPattern("d MMM")

fun dayLabel(date: LocalDate?): String {
    if (date == null) return "No date"
    val today = LocalDate.now()
    return when (date) {
        today -> "Today"
        today.plusDays(1) -> "Tomorrow"
        today.minusDays(1) -> "Yesterday"
        else -> DayFormat.format(date)
    }
}

fun hoursText(value: Double?): String = when {
    value == null -> ""
    value % 1.0 == 0.0 -> "${value.toLong()} h"
    else -> "$value h"
}

@OptIn(ExperimentalMaterial3Api::class)
@Composable
fun WorkScreen(work: WorkStore, onOpenShipment: (Int) -> Unit, onCreateShipment: () -> Unit) {
    val mine by work.mine.collectAsStateWithLifecycle()
    var tab by rememberSaveable { mutableIntStateOf(0) }
    LaunchedEffect(Unit) { work.refreshMine() }
    val lead = mine.canAssignWork
    val showBoard = lead && tab == 1
    LaunchedEffect(showBoard) { if (showBoard) work.refreshBoard() }

    Scaffold(
        topBar = {
            Column {
                TopAppBar(
                    title = { Text("Work", fontWeight = FontWeight.SemiBold) },
                    actions = {
                        IconButton(onClick = { if (showBoard) work.refreshBoard() else work.refreshMine() }) {
                            Icon(Icons.Filled.Refresh, "Refresh")
                        }
                    },
                )
                if (lead) PrimaryTabRow(selectedTabIndex = tab) {
                    Tab(selected = tab == 0, onClick = { tab = 0 }, text = { Text("My tasks") })
                    Tab(selected = tab == 1, onClick = { tab = 1 }, text = { Text("Allot work") })
                }
            }
        },
        floatingActionButton = {
            if (showBoard) ExtendedFloatingActionButton(
                onClick = onCreateShipment,
                icon = { Icon(Icons.Filled.Add, null) },
                text = { Text("New shipment") },
            )
        },
    ) { padding ->
        Box(Modifier.fillMaxSize().padding(padding)) {
            if (showBoard) Board(work, onOpenShipment) else MyTasks(work)
        }
    }
}

// ---------------------------------------------------------------- my tasks

@OptIn(ExperimentalMaterial3Api::class)
@Composable
private fun MyTasks(work: WorkStore) {
    val state by work.mine.collectAsStateWithLifecycle()
    val today = LocalDate.now()
    val groups = remember(state.tasks) {
        val open = state.tasks.filterNot { it.completed }
        listOf(
            "Overdue" to open.filter { (it.day ?: today) < today },
            "Today" to open.filter { it.day == today },
            "Coming up" to open.filter { (it.day ?: today) > today },
            "Completed" to state.tasks.filter { it.completed }.sortedByDescending { it.date },
        ).filter { it.second.isNotEmpty() }
    }

    PullToRefreshBox(
        isRefreshing = state.loading && state.loaded,
        onRefresh = { work.refreshMine() },
        modifier = Modifier.fillMaxSize(),
    ) {
        when {
            !state.loaded -> Box(Modifier.fillMaxSize(), contentAlignment = Alignment.Center) { CircularProgressIndicator() }
            state.tasks.isEmpty() && state.error != null -> CenterText(state.error!!, "Try again") { work.refreshMine() }
            state.tasks.isEmpty() -> CenterText("No work has been allotted to you for the coming days.", null, null)
            else -> LazyColumn(Modifier.fillMaxSize(), contentPadding = PaddingValues(bottom = 24.dp)) {
                groups.forEach { (title, tasks) ->
                    item(key = "h:$title") { GroupHeader(title, tasks.size, warn = title == "Overdue") }
                    items(tasks, key = { "t:${it.key}" }) { TaskCard(it) }
                }
            }
        }
    }
}

@OptIn(ExperimentalLayoutApi::class)
@Composable
private fun TaskCard(task: MyTask) {
    Card(
        Modifier.fillMaxWidth().padding(horizontal = 16.dp, vertical = 6.dp),
        colors = CardDefaults.cardColors(containerColor = MaterialTheme.colorScheme.surfaceContainer),
    ) {
        Column(Modifier.padding(16.dp), verticalArrangement = Arrangement.spacedBy(4.dp)) {
            Row(verticalAlignment = Alignment.CenterVertically) {
                Text(
                    listOf(task.projectId, task.projectName).filter { it.isNotBlank() }.distinct().joinToString(" · "),
                    style = MaterialTheme.typography.labelLarge,
                    color = MaterialTheme.colorScheme.primary,
                    maxLines = 1,
                    overflow = TextOverflow.Ellipsis,
                    modifier = Modifier.weight(1f),
                )
                if (task.completed) Icon(Icons.Filled.CheckCircle, "Completed", tint = Color(0xFF16A34A))
                Text(dayLabel(task.day), style = MaterialTheme.typography.labelMedium, color = MaterialTheme.colorScheme.onSurfaceVariant)
            }
            Text(task.description.ifBlank { "(no description)" }, style = MaterialTheme.typography.titleMedium)
            FlowRow(horizontalArrangement = Arrangement.spacedBy(6.dp)) {
                Tag(task.role.ifBlank { "Assigned" }, strong = true)
                hoursText(task.roleHours).takeIf { it.isNotBlank() }?.let { Tag(it) }
                listOf(task.type, task.element, task.stage).filter { it.isNotBlank() }.forEach { Tag(it) }
            }
            if (task.clientName.isNotBlank()) Text(task.clientName, style = MaterialTheme.typography.bodySmall,
                color = MaterialTheme.colorScheme.onSurfaceVariant)
            if (task.team.size > 1) Text(
                "Team: " + Departments.mapNotNull { d ->
                    task.team.filter { it.role.equals(d, true) }.map { it.name }.takeIf { it.isNotEmpty() }?.let { "$d ${it.joinToString(", ")}" }
                }.joinToString(" · "),
                style = MaterialTheme.typography.bodySmall,
                color = MaterialTheme.colorScheme.onSurfaceVariant,
            )
        }
    }
}

// ---------------------------------------------------------------- lead board

@Composable
private fun Board(work: WorkStore, onOpenShipment: (Int) -> Unit) {
    val state by work.board.collectAsStateWithLifecycle()
    val byDay = remember(state.shipments) { state.shipments.groupBy { it.day }.toSortedMap(compareBy { it ?: LocalDate.MIN }) }

    Column(Modifier.fillMaxSize()) {
        Row(Modifier.fillMaxWidth().padding(horizontal = 4.dp), verticalAlignment = Alignment.CenterVertically) {
            IconButton(onClick = { work.moveBoard(-2) }) { Icon(Icons.AutoMirrored.Filled.KeyboardArrowLeft, "Earlier") }
            Text(
                "${ShortDay.format(state.from)} – ${ShortDay.format(state.to)}",
                style = MaterialTheme.typography.titleSmall,
                textAlign = TextAlign.Center,
                modifier = Modifier.weight(1f),
            )
            TextButton(onClick = { work.boardToday() }) { Text("This week") }
            IconButton(onClick = { work.moveBoard(2) }) { Icon(Icons.AutoMirrored.Filled.KeyboardArrowRight, "Later") }
        }
        if (state.loading) LinearProgressIndicator(Modifier.fillMaxWidth())
        when {
            state.shipments.isEmpty() && state.error != null -> CenterText(state.error!!, "Try again") { work.refreshBoard() }
            state.shipments.isEmpty() && !state.loading -> CenterText("No shipments in these two weeks.", null, null)
            else -> LazyColumn(Modifier.fillMaxSize(), contentPadding = PaddingValues(bottom = 96.dp)) {
                byDay.forEach { (day, shipments) ->
                    item(key = "d:$day") { GroupHeader(dayLabel(day), shipments.size, warn = false) }
                    items(shipments, key = { "s:${it.id}" }) { ShipmentCard(it) { onOpenShipment(it.id) } }
                }
            }
        }
    }
}

@OptIn(ExperimentalLayoutApi::class)
@Composable
fun ShipmentCard(shipment: WorkShipment, onClick: (() -> Unit)?) {
    val hours = shipment.departmentHours
    Card(
        Modifier.fillMaxWidth().padding(horizontal = 16.dp, vertical = 6.dp)
            .let { if (onClick != null) it.clickable(onClick = onClick) else it },
        colors = CardDefaults.cardColors(containerColor = MaterialTheme.colorScheme.surfaceContainer),
    ) {
        Column(Modifier.padding(16.dp), verticalArrangement = Arrangement.spacedBy(4.dp)) {
            Row(verticalAlignment = Alignment.CenterVertically) {
                Text(
                    listOf(shipment.projectId, shipment.projectName).filter { it.isNotBlank() }.distinct().joinToString(" · "),
                    style = MaterialTheme.typography.labelLarge,
                    color = MaterialTheme.colorScheme.primary,
                    maxLines = 1,
                    overflow = TextOverflow.Ellipsis,
                    modifier = Modifier.weight(1f),
                )
                if (shipment.completed) Tag("Completed")
            }
            Text(shipment.description.ifBlank { "(no description)" }, style = MaterialTheme.typography.titleMedium)
            FlowRow(horizontalArrangement = Arrangement.spacedBy(6.dp)) {
                listOf(shipment.type, shipment.element, shipment.stage).filter { it.isNotBlank() }.forEach { Tag(it) }
            }
            Departments.forEachIndexed { index, department ->
                val names = shipment.assigned(department)
                val h = hoursText(hours[index])
                val needed = (hours[index] ?: 0.0) > 0.0
                Row(verticalAlignment = Alignment.CenterVertically) {
                    Text(
                        department + if (h.isNotBlank()) " ($h)" else "",
                        style = MaterialTheme.typography.bodySmall,
                        fontWeight = FontWeight.SemiBold,
                        modifier = Modifier.width(120.dp),
                    )
                    if (names.isEmpty() && needed && !shipment.completed) {
                        Icon(Icons.Filled.Warning, null, tint = MaterialTheme.colorScheme.error, modifier = Modifier.padding(end = 4.dp))
                        Text("Not allotted", style = MaterialTheme.typography.bodySmall, color = MaterialTheme.colorScheme.error)
                    } else {
                        Text(names.joinToString(", ").ifBlank { "—" }, style = MaterialTheme.typography.bodySmall,
                            maxLines = 2, overflow = TextOverflow.Ellipsis)
                    }
                }
            }
        }
    }
}

// ---------------------------------------------------------------- shared bits

@Composable
fun Tag(text: String, strong: Boolean = false) {
    Text(
        text,
        style = MaterialTheme.typography.labelMedium,
        color = if (strong) MaterialTheme.colorScheme.onPrimaryContainer else MaterialTheme.colorScheme.onSurfaceVariant,
        modifier = Modifier
            .padding(vertical = 2.dp)
            .background(
                if (strong) MaterialTheme.colorScheme.primaryContainer else MaterialTheme.colorScheme.surfaceVariant,
                RoundedCornerShape(6.dp),
            )
            .padding(horizontal = 8.dp, vertical = 2.dp),
    )
}

@Composable
private fun GroupHeader(title: String, count: Int, warn: Boolean) {
    Text(
        "$title · $count",
        style = MaterialTheme.typography.titleSmall,
        color = if (warn) MaterialTheme.colorScheme.error else MaterialTheme.colorScheme.onSurfaceVariant,
        modifier = Modifier.padding(start = 16.dp, end = 16.dp, top = 16.dp, bottom = 4.dp),
    )
}

@Composable
fun CenterText(text: String, action: String?, onAction: (() -> Unit)?) {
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

