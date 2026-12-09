package com.sevenpi.app.data

import kotlinx.serialization.Serializable
import java.time.LocalDate

// Shapes of the web dashboard's work API (/dash/api/mobile/work, api/tasks, api/Dashboard).

/** The three departments a shipment's work is split into; hours are stored in this order ("m|e|c"). */
val Departments = listOf("Modeler", "Editor", "Checker")

@Serializable
data class WorkAssignee(val role: String = "", val name: String = "")

@Serializable
data class MyTask(
    val shipmentId: Int,
    val date: String = "",
    val projectId: String = "",
    val projectName: String = "",
    val clientName: String = "",
    val description: String = "",
    val type: String = "",
    val element: String = "",
    val stage: String = "",
    val role: String = "",
    val roleHours: Double? = null,
    val hours: String = "",
    val status: Int = 0,
    val team: List<WorkAssignee> = emptyList(),
) {
    val day: LocalDate? get() = runCatching { LocalDate.parse(date) }.getOrNull()
    val completed: Boolean get() = status == 1
    val key: String get() = "$shipmentId:$role"
}

@Serializable
data class MyWork(
    val employeeId: String = "",
    val teamPosition: String = "",
    val canAssignWork: Boolean = false,
    val tasks: List<MyTask> = emptyList(),
)

@Serializable
data class WorkShipment(
    val id: Int,
    val date: String = "",
    val projectId: String = "",
    val projectName: String = "",
    val clientName: String = "",
    val description: String = "",
    val type: String = "",
    val element: String = "",
    val stage: String = "",
    val hours: String = "",
    val status: Int = 0,
    val createdBy: String = "",
    val assignees: List<WorkAssignee> = emptyList(),
) {
    val day: LocalDate? get() = runCatching { LocalDate.parse(date) }.getOrNull()
    val completed: Boolean get() = status == 1

    /** Hours per department, from "m|e|c" (a single number is shown as the total). */
    val departmentHours: List<Double?> get() {
        val parts = hours.split('|')
        return if (parts.size == 3) parts.map { it.trim().toDoubleOrNull() } else listOf(null, null, null)
    }

    fun assigned(role: String) = assignees.filter { it.role.equals(role, ignoreCase = true) }.map { it.name }
}

@Serializable
data class WorkPerson(
    val employeeId: String = "",
    val name: String = "",
    val department: String = "",
    val teamPosition: String = "",
)

@Serializable
data class OpenProject(
    @kotlinx.serialization.SerialName("client_id") val clientId: String = "",
    @kotlinx.serialization.SerialName("client_name") val clientName: String = "",
    @kotlinx.serialization.SerialName("proj_id") val projectId: String = "",
    @kotlinx.serialization.SerialName("proj_name") val projectName: String = "",
)

@Serializable
data class DepartmentAssignment(val role: String, val users: List<String>)

@Serializable
data class AssignAllRequest(
    val eventId: Int,
    val projectName: String,
    val assignments: List<DepartmentAssignment>,
    val date: String,
    val shipmentDescription: String,
)

@Serializable
data class CreateShipmentRequest(
    val date: String,
    @kotlinx.serialization.SerialName("proj_id") val projectId: String,
    @kotlinx.serialization.SerialName("client_id") val clientId: String,
    val type: String,
    val element: String,
    val stage: String,
    val role: String,
    val hours: String,
    val description: String,
    val createdBy: String = "Phone",
)

/** Choices offered by the web dashboard's Create Shipment form. */
object ShipmentChoices {
    val types = listOf("MAIN STEEL", "MISC STEEL")
    val elements = listOf("GENERAL", "ABM", "ANCHOR", "COLUMN", "BEAM")
    val stages = listOf("ABM", "IFA", "BFA", "OFA", "IFC")
}
