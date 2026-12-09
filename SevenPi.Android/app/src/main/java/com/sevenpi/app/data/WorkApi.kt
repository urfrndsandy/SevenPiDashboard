package com.sevenpi.app.data

import kotlinx.serialization.builtins.ListSerializer
import java.time.LocalDate

/** Work allotment through the web dashboard API. The server decides who may assign and create. */
class WorkApi(private val dash: DashClient) {

    /** My allotted shipments (from [daysBack] days ago) and whether I may assign work. */
    suspend fun me(daysBack: Int = 30): MyWork =
        dash.get(dash.url("mobile/work", "me") { addQueryParameter("daysBack", daysBack.toString()) }) {
            AppJson.decodeFromString(MyWork.serializer(), it)
        }

    suspend fun shipments(from: LocalDate, to: LocalDate): List<WorkShipment> =
        dash.get(dash.url("mobile/work", "shipments") {
            addQueryParameter("from", from.toString())
            addQueryParameter("to", to.toString())
        }) { AppJson.decodeFromString(ListSerializer(WorkShipment.serializer()), it) }

    suspend fun people(): List<WorkPerson> =
        dash.get(dash.url("mobile/work", "people")) { AppJson.decodeFromString(ListSerializer(WorkPerson.serializer()), it) }

    suspend fun openProjects(): List<OpenProject> =
        dash.get(dash.url("Dashboard", "project-master-open")) { AppJson.decodeFromString(ListSerializer(OpenProject.serializer()), it) }

    /** Replaces who is assigned to each of the three departments of [shipment]. */
    suspend fun assign(shipment: WorkShipment, byDepartment: Map<String, List<String>>) {
        val request = AssignAllRequest(
            eventId = shipment.id,
            projectName = shipment.projectName,
            assignments = Departments.map { DepartmentAssignment(it, byDepartment[it].orEmpty()) },
            date = shipment.date,
            shipmentDescription = shipment.description,
        )
        dash.call(dash.url("tasks", "assign-all"), { post(jsonBody(request)) }) { }
    }

    suspend fun createShipment(request: CreateShipmentRequest) {
        dash.call(dash.url("Dashboard", "create-shipment"), { post(jsonBody(request)) }) { }
    }
}
