package com.sevenpi.app.data

import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Job
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.flow.update
import kotlinx.coroutines.launch
import java.time.DayOfWeek
import java.time.LocalDate
import java.time.temporal.TemporalAdjusters

data class MyWorkState(
    val loaded: Boolean = false,
    val loading: Boolean = false,
    val error: String? = null,
    val canAssignWork: Boolean = false,
    val tasks: List<MyTask> = emptyList(),
)

data class BoardState(
    /** First day shown (a Monday); the board shows two weeks from here. */
    val from: LocalDate = LocalDate.now().with(TemporalAdjusters.previousOrSame(DayOfWeek.MONDAY)),
    val loading: Boolean = false,
    val error: String? = null,
    val shipments: List<WorkShipment> = emptyList(),
) {
    val to: LocalDate get() = from.plusDays(13)
}

/** The Work tab's state; it lives as long as the app so the tab keeps its place. */
class WorkStore(val api: WorkApi, private val scope: CoroutineScope) {
    private val _mine = MutableStateFlow(MyWorkState())
    val mine: StateFlow<MyWorkState> = _mine.asStateFlow()

    private val _board = MutableStateFlow(BoardState())
    val board: StateFlow<BoardState> = _board.asStateFlow()

    private var people: List<WorkPerson>? = null
    private var projects: List<OpenProject>? = null
    private var boardJob: Job? = null

    fun refreshMine() {
        _mine.update { it.copy(loading = true, error = null) }
        scope.launch {
            try {
                val work = api.me()
                _mine.value = MyWorkState(loaded = true, canAssignWork = work.canAssignWork, tasks = work.tasks)
            } catch (e: Exception) {
                _mine.update { it.copy(loading = false, loaded = true, error = e.message ?: "Couldn't load your work.") }
            }
        }
    }

    fun refreshBoard() = loadBoard(_board.value.from)

    fun moveBoard(weeks: Long) = loadBoard(_board.value.from.plusWeeks(weeks))

    fun boardToday() = loadBoard(LocalDate.now().with(TemporalAdjusters.previousOrSame(DayOfWeek.MONDAY)))

    private fun loadBoard(from: LocalDate) {
        boardJob?.cancel()
        _board.update { it.copy(from = from, loading = true, error = null, shipments = if (it.from == from) it.shipments else emptyList()) }
        boardJob = scope.launch {
            try {
                val list = api.shipments(from, from.plusDays(13))
                _board.update { if (it.from == from) it.copy(loading = false, shipments = list) else it }
            } catch (e: kotlinx.coroutines.CancellationException) {
                throw e
            } catch (e: Exception) {
                _board.update { it.copy(loading = false, error = e.message ?: "Couldn't load shipments.") }
            }
        }
    }

    fun shipment(id: Int): WorkShipment? = _board.value.shipments.firstOrNull { it.id == id }

    suspend fun people(): List<WorkPerson> = people ?: api.people().also { people = it }

    suspend fun projects(): List<OpenProject> = projects ?: api.openProjects().also { projects = it }

    suspend fun assign(shipment: WorkShipment, byDepartment: Map<String, List<String>>) {
        api.assign(shipment, byDepartment)
        val assignees = Departments.flatMap { d -> byDepartment[d].orEmpty().map { WorkAssignee(d, it) } }
        _board.update { s -> s.copy(shipments = s.shipments.map { if (it.id == shipment.id) it.copy(assignees = assignees) else it }) }
        refreshMine()
    }

    suspend fun create(request: CreateShipmentRequest) {
        api.createShipment(request)
        refreshBoard()
    }

    fun clear() {
        boardJob?.cancel()
        people = null
        projects = null
        _mine.value = MyWorkState()
        _board.value = BoardState()
    }
}
