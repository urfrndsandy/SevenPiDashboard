using System.IO;
using MsgReader.Mime;
using SevenPi.Dashboard.Models;
using MySql.Data.MySqlClient;

namespace SevenPi.Dashboard.Services;

public interface IWorkService
{
    IReadOnlyList<WorkOption> LoadAllottedWork(string employeeId);
    bool ShouldShowStartWork(string employeeId);
    bool CanLogProjectManagement(string employeeId);
    IReadOnlyList<ProjectManagementWorkOption> LoadProjectManagementProjects(string employeeId);
    IReadOnlyList<WorkOption> LoadCalendarWork(string employeeId, DateTime startDate, DateTime endDate);
    IReadOnlyList<CalendarShipment> LoadCalendarShipments(DateTime startDate, DateTime endDate);
    IReadOnlyList<WorkTask> LoadTasks(string department);
    CurrentWorkSession StartWork(AuthenticatedUser user, WorkOption work, WorkTask task);
    CurrentWorkSession StartProjectManagement(AuthenticatedUser user, IReadOnlyList<ProjectManagementWorkOption> projects);
    void SaveWorkSession(CurrentWorkSession session, double totalHours, bool keepLive = true);
    IReadOnlyList<AssignableUser> LoadAssignableUsers(string role, string team);
    IReadOnlyList<AssignableUser> LoadAssignedUsers(int eventId, string role);
    IReadOnlyList<ShipmentAssignmentSummary> LoadAssignmentSummary(int eventId);
    void SaveShipmentAssignments(ShipmentAssignmentRequest request);
}

public sealed class MySqlWorkService(DbConnectionFactory connections) : IWorkService
{
    private const string ProjectManagementDepartment = "Project Manager";
    private const string ProjectManagementActivity = "Project Management";
    private const string LegacyProjectManagementActivity = "Project coordination";

    public IReadOnlyList<WorkOption> LoadAllottedWork(string employeeId)
    {
        return LoadWork(employeeId, DateTime.Today, DateTime.Today.AddMonths(2), openOnly: true);
    }

    public bool ShouldShowStartWork(string employeeId)
    {
        var teamPosition = LoadTeamPosition(employeeId);
        return !IsStartWorkExemptTeamPosition(teamPosition);
    }

    public bool CanLogProjectManagement(string employeeId)
    {
        return IsProjectManagerTeamPosition(LoadTeamPosition(employeeId));
    }

    public IReadOnlyList<ProjectManagementWorkOption> LoadProjectManagementProjects(string employeeId)
    {
        var projectIds = new List<string>();
        using (var teamConnection = connections.CreateSevenProcessConnection())
        {
            teamConnection.Open();
            using var teamCommand = new MySqlCommand(@"
SELECT DISTINCT proj_id
FROM ProjTeam
WHERE emp_id = @empId
  AND COALESCE(proj_id, '') <> ''
ORDER BY proj_id ASC;", teamConnection);
            teamCommand.Parameters.AddWithValue("@empId", employeeId);
            using var teamReader = teamCommand.ExecuteReader();
            while (teamReader.Read())
            {
                projectIds.Add(ReadString(teamReader, "proj_id"));
            }
        }

        if (projectIds.Count == 0)
        {
            return Array.Empty<ProjectManagementWorkOption>();
        }

        var rows = new List<ProjectManagementWorkOption>();
        using var conn = connections.CreateAesConnection();
        conn.Open();
        var projectParameters = projectIds.Select((_, index) => "@projectId" + index).ToArray();
        using var cmd = new MySqlCommand(@"
SELECT DISTINCT
    p.proj_id,
    COALESCE(NULLIF(p.proj_name, ''), p.proj_id) AS proj_name,
    COALESCE(p.client_id, '') AS client_id,
    COALESCE(c.client_name, p.client_id) AS client_name
FROM projdb p
LEFT JOIN clientele c ON c.client_id = p.client_id
WHERE p.proj_id IN (" + string.Join(", ", projectParameters) + @")
  AND UPPER(TRIM(COALESCE(p.proj_status, ''))) = 'OPEN'
  AND COALESCE(p.proj_tonnage, '') <> '2'
ORDER BY c.client_name ASC, p.proj_name ASC;", conn);
        for (var index = 0; index < projectIds.Count; index++)
        {
            cmd.Parameters.AddWithValue(projectParameters[index], projectIds[index]);
        }

        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            rows.Add(new ProjectManagementWorkOption(
                ReadString(reader, "proj_id"),
                ReadString(reader, "proj_name"),
                ReadString(reader, "client_id"),
                ReadString(reader, "client_name")));
        }

        return rows;
    }

    private IReadOnlyList<WorkOption> LoadWork(string employeeId, DateTime startDate, DateTime endDate, bool openOnly = false)
    {
        var rows = new List<WorkOption>();
        using var conn = connections.CreateCalendarConnection();
        conn.Open();
        using var cmd = new MySqlCommand(@"
SELECT
    aw.ship_id,
    COALESCE(NULLIF(e.project_name, ''), aw.project_name) AS project_name,
    COALESCE(NULLIF(e.shipment, ''), aw.shipment_desc) AS shipment_desc,
    COALESCE(e.type, '') AS type_name,
    COALESCE(e.element, '') AS element_name,
    COALESCE(e.stage, '') AS stage_name,
    COALESCE(aw.role, '') AS role_name,
    COALESCE(e.date, aw.date) AS work_date,
    COALESCE(e.client_id, '') AS client_id,
    COALESCE(e.proj_id, '') AS proj_id,
    CASE
        WHEN COALESCE(e.date, aw.date) < CURDATE() THEN 'Overdue'
        WHEN COALESCE(e.date, aw.date) = CURDATE() THEN 'Due today'
        ELSE 'Scheduled'
    END AS status_text
FROM allotedworks aw
LEFT JOIN events e ON e.Id = aw.ship_id
WHERE aw.emp_id = @empId
  AND COALESCE(e.date, aw.date) >= @startDate
  AND COALESCE(e.date, aw.date) <= @endDate
  AND (@openOnly = 0 OR COALESCE(e.status, 0) = 0)
ORDER BY work_date ASC, project_name ASC;", conn);
        cmd.Parameters.AddWithValue("@empId", employeeId);
        cmd.Parameters.AddWithValue("@startDate", startDate.ToString("yyyy-MM-dd"));
        cmd.Parameters.AddWithValue("@endDate", endDate.ToString("yyyy-MM-dd"));
        cmd.Parameters.AddWithValue("@openOnly", openOnly ? 1 : 0);
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            var role = ReadString(reader, "role_name");
            rows.Add(new WorkOption(
                ReadInt(reader, "ship_id"),
                ReadString(reader, "project_name"),
                ReadString(reader, "shipment_desc"),
                ReadString(reader, "type_name"),
                ReadString(reader, "element_name"),
                ReadString(reader, "stage_name"),
                role,
                RoleToDepartment(role),
                ReadDateValue(reader, "work_date"),
                ReadString(reader, "status_text"),
                ReadString(reader, "client_id"),
                ReadString(reader, "proj_id")));
        }

        return rows;
    }

    public IReadOnlyList<WorkOption> LoadCalendarWork(string employeeId, DateTime startDate, DateTime endDate)
    {
        return LoadWork(employeeId, startDate, endDate);
    }


    public IReadOnlyList<CalendarShipment> LoadCalendarShipments(DateTime startDate, DateTime endDate)
    {
        var empTeams = LoadEmployeeTeams();
        var projectTeams = LoadProjectTeams(empTeams);
        var assignmentVisuals = LoadAssignmentVisuals(startDate, endDate);
        var rows = new List<CalendarShipment>();

        using var conn = connections.CreateCalendarConnection();
        conn.Open();
        using var cmd = new MySqlCommand(@"
SELECT Id, date, proj_id, project_name, shipment, type, element, stage, role, hours, status, client_name
FROM calendar.events
WHERE date >= @startDate AND date <= @endDate
ORDER BY date ASC, Id ASC;", conn);
        cmd.Parameters.AddWithValue("@startDate", startDate.ToString("yyyy-MM-dd"));
        cmd.Parameters.AddWithValue("@endDate", endDate.ToString("yyyy-MM-dd"));

        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            var projectId = ReadString(reader, "proj_id");
            var fallbackTeam = projectTeams.TryGetValue(projectId, out var resolvedTeam) ? resolvedTeam : "UNKNOWN";
            var eventId = ReadInt(reader, "Id");
            var visual = assignmentVisuals.TryGetValue(eventId, out var assignedVisual) ? assignedVisual : new AssignmentVisual(fallbackTeam, string.Empty);
            var teamKey = string.IsNullOrWhiteSpace(visual.TeamKey) ? fallbackTeam : visual.TeamKey;
            rows.Add(new CalendarShipment(
                eventId,
                ReadString(reader, "project_name"),
                ReadString(reader, "shipment"),
                ReadString(reader, "type"),
                ReadString(reader, "element"),
                ReadString(reader, "stage"),
                ReadDateValue(reader, "date"),
                ReadString(reader, "status") == "1" ? "Complete" : "Open",
                teamKey,
                TeamName(teamKey),
                visual.Members,
                ReadString(reader, "hours")));
        }

        return rows;
    }

    private Dictionary<int, AssignmentVisual> LoadAssignmentVisuals(DateTime startDate, DateTime endDate)
    {
        var assignments = new Dictionary<int, AssignmentVisual>();
        using var conn = connections.CreateCalendarConnection();
        conn.Open();
        using var cmd = new MySqlCommand(@"
SELECT
    aw.ship_id,
    GROUP_CONCAT(DISTINCT aw.emp_name ORDER BY aw.emp_name SEPARATOR ', ') AS members,
    SUBSTRING_INDEX(GROUP_CONCAT(DISTINCT LEFT(er.teamposition, 1) ORDER BY er.teamposition SEPARATOR ','), ',', 1) AS team
FROM calendar.allotedworks aw
LEFT JOIN calendar.emp_roles er ON er.emp_id = aw.emp_id
WHERE aw.date >= @startDate AND aw.date <= @endDate
GROUP BY aw.ship_id;", conn);
        cmd.Parameters.AddWithValue("@startDate", startDate.ToString("yyyy-MM-dd"));
        cmd.Parameters.AddWithValue("@endDate", endDate.ToString("yyyy-MM-dd"));
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            assignments[ReadInt(reader, "ship_id")] = new AssignmentVisual(NormalizeTeam(ReadString(reader, "team")), ReadString(reader, "members"));
        }

        return assignments;
    }
    private Dictionary<int, string> LoadEmployeeTeams()
    {
        var empTeams = new Dictionary<int, string>();
        using var conn = connections.CreateCalendarConnection();
        conn.Open();
        using var cmd = new MySqlCommand("SELECT emp_id, LEFT(teamposition, 1) AS team FROM calendar.emp_roles WHERE teamposition IS NOT NULL AND teamposition <> ''", conn);
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            if (int.TryParse(reader["emp_id"].ToString(), out var empId))
            {
                empTeams[empId] = NormalizeTeam(reader["team"].ToString());
            }
        }

        return empTeams;
    }

    private Dictionary<string, string> LoadProjectTeams(Dictionary<int, string> empTeams)
    {
        var projectTeams = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        using var conn = connections.CreateSevenProcessConnection();
        conn.Open();
        using var cmd = new MySqlCommand("SELECT proj_id, emp_id FROM ProjTeam ORDER BY proj_id, emp_id", conn);
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            var projectId = reader["proj_id"].ToString() ?? string.Empty;
            if (string.IsNullOrWhiteSpace(projectId) || projectTeams.ContainsKey(projectId))
            {
                continue;
            }

            if (int.TryParse(reader["emp_id"].ToString(), out var empId) && empTeams.TryGetValue(empId, out var team))
            {
                projectTeams[projectId] = team;
            }
        }

        return projectTeams;
    }

    private static string NormalizeTeam(string? team)
    {
        var key = string.IsNullOrWhiteSpace(team) ? "UNKNOWN" : team.Trim().Substring(0, 1).ToUpperInvariant();
        return key is "A" or "V" or "S" or "T" or "N" ? key : "UNKNOWN";
    }

    private static string TeamName(string teamKey) => teamKey switch
    {
        "A" => "Aldrin",
        "V" => "Vijay",
        "S" => "Selva",
        "T" => "Taj",
        "N" => "Nithin",
        _ => "Unassigned"
    };
    public IReadOnlyList<WorkTask> LoadTasks(string department)
    {
        var tasks = new List<WorkTask>();
        using var conn = connections.CreateAesConnection();
        conn.Open();
        using var cmd = new MySqlCommand(@"
SELECT Department, Activity, activity_id
FROM tasklist
WHERE Department = @department
ORDER BY Activity ASC;", conn);
        cmd.Parameters.AddWithValue("@department", department);
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            tasks.Add(new WorkTask(ReadString(reader, "Department"), ReadString(reader, "Activity"), ReadString(reader, "activity_id")));
        }

        return tasks;
    }

    public CurrentWorkSession StartWork(AuthenticatedUser user, WorkOption work, WorkTask task)
    {
        var today = DateTime.Now.ToString("MM-dd-yyyy");
        var week = GetIsoWeekNumber(DateTime.Today).ToString();
        var pk = string.Join("~", user.EmployeeId, work.ClientId, work.ProjectId, week, today, task.ActivityId);

        using var conn = connections.CreateAesConnection();
        conn.Open();

        using (var stopOther = new MySqlCommand("UPDATE timesheet SET live = 'no' WHERE emp_id = @empId AND live = 'yes'", conn))
        {
            stopOther.Parameters.AddWithValue("@empId", user.EmployeeId);
            stopOther.ExecuteNonQuery();
        }

        double existingHours = 0;
        using (var check = new MySqlCommand("SELECT hours_c1 FROM timesheet WHERE pk = @pk LIMIT 1", conn))
        {
            check.Parameters.AddWithValue("@pk", pk);
            var value = check.ExecuteScalar();
            if (value != null && value != DBNull.Value)
            {
                double.TryParse(value.ToString(), out existingHours);
                using var update = new MySqlCommand("UPDATE timesheet SET live = 'yes', dept = @dept, shipment_id = @shipmentId WHERE pk = @pk", conn);
                update.Parameters.AddWithValue("@dept", task.Department);
                update.Parameters.AddWithValue("@shipmentId", work.EventId);
                update.Parameters.AddWithValue("@pk", pk);
                update.ExecuteNonQuery();
                return new CurrentWorkSession(pk, work.Project, task.Activity, existingHours, false)
                {
                    Projects = new[] { new CurrentWorkProject(pk, existingHours) }
                };
            }
        }

        using var insert = new MySqlCommand(@"
INSERT INTO timesheet (emp_id, client_id, proj_id, week_id, date_id, task_id, hours_c1, pk, live, shipment_id, dept)
VALUES (@empId, @clientId, @projId, @weekId, @dateId, @taskId, 0.0, @pk, 'yes', @shipmentId, @dept);", conn);
        insert.Parameters.AddWithValue("@empId", user.EmployeeId);
        insert.Parameters.AddWithValue("@clientId", work.ClientId);
        insert.Parameters.AddWithValue("@projId", work.ProjectId);
        insert.Parameters.AddWithValue("@weekId", week);
        insert.Parameters.AddWithValue("@dateId", today);
        insert.Parameters.AddWithValue("@taskId", task.ActivityId);
        insert.Parameters.AddWithValue("@pk", pk);
        insert.Parameters.AddWithValue("@shipmentId", work.EventId);
        insert.Parameters.AddWithValue("@dept", task.Department);
        insert.ExecuteNonQuery();

        return new CurrentWorkSession(pk, work.Project, task.Activity, 0, true)
        {
            Projects = new[] { new CurrentWorkProject(pk, 0) }
        };
    }

    public CurrentWorkSession StartProjectManagement(AuthenticatedUser user, IReadOnlyList<ProjectManagementWorkOption> projects)
    {
        if (projects.Count == 0)
        {
            throw new InvalidOperationException("Select at least one active project.");
        }

        var task = LoadProjectManagementTask();
        var today = DateTime.Now.ToString("MM-dd-yyyy");
        var week = GetIsoWeekNumber(DateTime.Today).ToString();
        var sessionProjects = new List<CurrentWorkProject>();
        var createdNewRow = false;

        using var conn = connections.CreateAesConnection();
        conn.Open();

        using (var stopOther = new MySqlCommand("UPDATE timesheet SET live = 'no' WHERE emp_id = @empId AND live = 'yes'", conn))
        {
            stopOther.Parameters.AddWithValue("@empId", user.EmployeeId);
            stopOther.ExecuteNonQuery();
        }

        foreach (var project in projects)
        {
            var pk = string.Join("~", user.EmployeeId, project.ClientId, project.ProjectId, week, today, task.ActivityId);
            double existingHours = 0;
            using (var check = new MySqlCommand("SELECT hours_c1 FROM timesheet WHERE pk = @pk LIMIT 1", conn))
            {
                check.Parameters.AddWithValue("@pk", pk);
                var value = check.ExecuteScalar();
                if (value != null && value != DBNull.Value)
                {
                    double.TryParse(value.ToString(), out existingHours);
                    using var update = new MySqlCommand("UPDATE timesheet SET live = 'yes', dept = @dept, shipment_id = @shipmentId WHERE pk = @pk", conn);
                    update.Parameters.AddWithValue("@dept", task.Department);
                    update.Parameters.AddWithValue("@shipmentId", 0);
                    update.Parameters.AddWithValue("@pk", pk);
                    update.ExecuteNonQuery();
                    sessionProjects.Add(new CurrentWorkProject(pk, existingHours));
                    continue;
                }
            }

            using var insert = new MySqlCommand(@"
INSERT INTO timesheet (emp_id, client_id, proj_id, week_id, date_id, task_id, hours_c1, pk, live, shipment_id, dept)
VALUES (@empId, @clientId, @projId, @weekId, @dateId, @taskId, 0.0, @pk, 'yes', @shipmentId, @dept);", conn);
            insert.Parameters.AddWithValue("@empId", user.EmployeeId);
            insert.Parameters.AddWithValue("@clientId", project.ClientId);
            insert.Parameters.AddWithValue("@projId", project.ProjectId);
            insert.Parameters.AddWithValue("@weekId", week);
            insert.Parameters.AddWithValue("@dateId", today);
            insert.Parameters.AddWithValue("@taskId", task.ActivityId);
            insert.Parameters.AddWithValue("@pk", pk);
            insert.Parameters.AddWithValue("@shipmentId", 0);
            insert.Parameters.AddWithValue("@dept", task.Department);
            insert.ExecuteNonQuery();

            createdNewRow = true;
            sessionProjects.Add(new CurrentWorkProject(pk, 0));
        }

        var existingTotal = sessionProjects.Sum(project => project.ExistingHours);
        var projectLabel = projects.Count == 1 ? projects[0].DisplayTitle : projects.Count + " active projects";
        return new CurrentWorkSession(sessionProjects[0].PrimaryKey, projectLabel, task.Activity, existingTotal, createdNewRow)
        {
            Projects = sessionProjects
        };
    }

    public void SaveWorkSession(CurrentWorkSession session, double totalHours, bool keepLive = true)
    {
        var projects = session.Projects.Count == 0
            ? new[] { new CurrentWorkProject(session.PrimaryKey, session.ExistingHours) }
            : session.Projects;
        var existingTotal = projects.Sum(project => project.ExistingHours);
        var additionalHours = Math.Max(0, totalHours - existingTotal);
        var additionalPerProject = projects.Count == 0 ? 0 : additionalHours / projects.Count;

        using var conn = connections.CreateAesConnection();
        conn.Open();
        using var cmd = new MySqlCommand("UPDATE timesheet SET hours_c1 = @hours, live = @live WHERE pk = @pk", conn);
        var hoursParameter = cmd.Parameters.Add("@hours", MySqlDbType.Double);
        var liveParameter = cmd.Parameters.Add("@live", MySqlDbType.VarChar);
        var pkParameter = cmd.Parameters.Add("@pk", MySqlDbType.VarChar);
        liveParameter.Value = keepLive ? "yes" : "no";

        foreach (var project in projects)
        {
            hoursParameter.Value = Math.Round(project.ExistingHours + additionalPerProject, 2);
            pkParameter.Value = project.PrimaryKey;
            cmd.ExecuteNonQuery();
        }
    }

    public IReadOnlyList<AssignableUser> LoadAssignableUsers(string role, string team)
    {
        var users = new List<AssignableUser>();
        using var conn = connections.CreateCalendarConnection();
        conn.Open();
        using var cmd = new MySqlCommand(@"
SELECT emp_id, emp_name
FROM calendar.emp_roles
WHERE emp_role = @role
AND (@team = '' OR LEFT(teamposition, 1) = @team)
ORDER BY emp_name;", conn);
        cmd.Parameters.AddWithValue("@role", role);
        cmd.Parameters.AddWithValue("@team", NormalizeTeamFilter(team));
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            users.Add(new AssignableUser(ReadInt(reader, "emp_id"), ReadString(reader, "emp_name")));
        }

        return users;
    }

    public IReadOnlyList<AssignableUser> LoadAssignedUsers(int eventId, string role)
    {
        var users = new List<AssignableUser>();
        using var conn = connections.CreateCalendarConnection();
        conn.Open();
        using var cmd = new MySqlCommand(@"
SELECT DISTINCT COALESCE(aw.emp_id, er.emp_id, 0) AS emp_id, aw.emp_name
FROM calendar.allotedworks aw
LEFT JOIN calendar.emp_roles er ON er.emp_name = aw.emp_name
WHERE aw.ship_id = @eventId AND aw.role = @role
ORDER BY aw.emp_name;", conn);
        cmd.Parameters.AddWithValue("@eventId", eventId);
        cmd.Parameters.AddWithValue("@role", role);
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            users.Add(new AssignableUser(ReadInt(reader, "emp_id"), ReadString(reader, "emp_name")));
        }

        return users;
    }

    public IReadOnlyList<ShipmentAssignmentSummary> LoadAssignmentSummary(int eventId)
    {
        var roles = new[] { "Modeler", "Editor", "Checker" };
        var grouped = roles.ToDictionary(role => role, _ => new List<AssignableUser>(), StringComparer.OrdinalIgnoreCase);
        using var conn = connections.CreateCalendarConnection();
        conn.Open();
        using var cmd = new MySqlCommand(@"
SELECT aw.role, COALESCE(aw.emp_id, er.emp_id, 0) AS emp_id, aw.emp_name
FROM calendar.allotedworks aw
LEFT JOIN calendar.emp_roles er ON er.emp_name = aw.emp_name
WHERE aw.ship_id = @eventId
ORDER BY aw.role, aw.emp_name;", conn);
        cmd.Parameters.AddWithValue("@eventId", eventId);
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            var role = ReadString(reader, "role");
            if (!grouped.TryGetValue(role, out var users))
            {
                users = new List<AssignableUser>();
                grouped[role] = users;
            }

            users.Add(new AssignableUser(ReadInt(reader, "emp_id"), ReadString(reader, "emp_name")));
        }

        return roles.Select(role => new ShipmentAssignmentSummary(role, grouped[role])).ToList();
    }

    public void SaveShipmentAssignments(ShipmentAssignmentRequest request)
    {
        using var conn = connections.CreateCalendarConnection();
        conn.Open();
        using var tx = conn.BeginTransaction();
        try
        {
            using (var delete = new MySqlCommand("DELETE FROM calendar.allotedworks WHERE ship_id = @eventId AND role = @role", conn, tx))
            {
                delete.Parameters.AddWithValue("@eventId", request.EventId);
                delete.Parameters.AddWithValue("@role", request.Role);
                delete.ExecuteNonQuery();
            }

            foreach (var user in request.Users)
            {
                using var insert = new MySqlCommand(@"
INSERT INTO calendar.allotedworks (ship_id, emp_name, role, project_name, date, emp_id, shipment_desc)
VALUES (@eventId, @empName, @role, @projectName, @date,
        COALESCE(NULLIF(@empId, 0), (SELECT emp_id FROM calendar.emp_roles WHERE emp_name = @empName LIMIT 1)),
        @shipmentDesc);", conn, tx);
                insert.Parameters.AddWithValue("@eventId", request.EventId);
                insert.Parameters.AddWithValue("@empName", user.EmployeeName);
                insert.Parameters.AddWithValue("@role", request.Role);
                insert.Parameters.AddWithValue("@projectName", request.ProjectName);
                insert.Parameters.AddWithValue("@date", request.Date.ToString("yyyy-MM-dd"));
                insert.Parameters.AddWithValue("@empId", user.EmployeeId);
                insert.Parameters.AddWithValue("@shipmentDesc", request.ShipmentDescription);
                insert.ExecuteNonQuery();
            }

            tx.Commit();
        }
        catch
        {
            tx.Rollback();
            throw;
        }
    }

    private static string NormalizeTeamFilter(string? team)
    {
        if (string.IsNullOrWhiteSpace(team) || team.Equals("UNKNOWN", StringComparison.OrdinalIgnoreCase))
        {
            return string.Empty;
        }

        var normalized = NormalizeTeam(team);
        return normalized == "UNKNOWN" ? string.Empty : normalized;
    }

    private static string RoleToDepartment(string role) => role switch
    {
        "Checker" => "Checking",
        "Editor" => "Editing",
        "Modeler" => "Modeling",
        _ => string.IsNullOrWhiteSpace(role) ? "Other" : role
    };

    private static bool IsProjectManagerTeamPosition(string teamPosition)
    {
        var normalized = (teamPosition ?? string.Empty).Trim().ToUpperInvariant();
        return normalized is "T1" or "A1" or "V1" or "S1" or "N1";
    }

    private static bool IsStartWorkExemptTeamPosition(string teamPosition)
    {
        var normalized = (teamPosition ?? string.Empty).Trim().ToUpperInvariant();
        return normalized is "B1" or "B2";
    }

    private string LoadTeamPosition(string employeeId)
    {
        using var conn = connections.CreateCalendarConnection();
        conn.Open();
        using var cmd = new MySqlCommand(@"
SELECT COALESCE(teamposition, '') AS teamposition
FROM calendar.emp_roles
WHERE emp_id = @empId
LIMIT 1;", conn);
        cmd.Parameters.AddWithValue("@empId", employeeId);
        return cmd.ExecuteScalar()?.ToString() ?? string.Empty;
    }

    private WorkTask LoadProjectManagementTask()
    {
        var tasks = LoadTasks(ProjectManagementDepartment);
        var task = tasks.FirstOrDefault(item => item.Activity.Equals(ProjectManagementActivity, StringComparison.OrdinalIgnoreCase))
            ?? tasks.FirstOrDefault(item => item.Activity.Equals(LegacyProjectManagementActivity, StringComparison.OrdinalIgnoreCase))
            ?? tasks.FirstOrDefault();

        if (task != null)
        {
            return new WorkTask(ProjectManagementDepartment, ProjectManagementActivity, task.ActivityId);
        }

        throw new InvalidOperationException("No tasklist activity found for Project Manager.");
    }

    private static int GetIsoWeekNumber(DateTime date)
    {
        var calendar = System.Globalization.CultureInfo.InvariantCulture.Calendar;
        return calendar.GetWeekOfYear(date, System.Globalization.CalendarWeekRule.FirstFourDayWeek, DayOfWeek.Monday);
    }

    private static string ReadString(MySqlDataReader reader, string name) => reader[name] == DBNull.Value ? string.Empty : reader[name].ToString() ?? string.Empty;
    private static int ReadInt(MySqlDataReader reader, string name) => int.TryParse(ReadString(reader, name), out var value) ? value : 0;
    private static DateTime ReadDateValue(MySqlDataReader reader, string name) => DateTime.TryParse(ReadString(reader, name), out var value) ? value : DateTime.Today;

    private sealed record AssignmentVisual(string TeamKey, string Members);
}

public interface IProjectEmailService
{
    IReadOnlyList<ProjectEmailFolder> LoadFolders(string employeeId, bool includeAll);
    IReadOnlyList<ProjectEmailFile> LoadFiles(ProjectEmailFolder folder);
    IReadOnlyList<ProjectMasterItem> LoadTargetProjects();
    IReadOnlyList<ProjectEmailRule> LoadRules();
    void AddRule(ProjectEmailRule rule);
    void UpdateRule(ProjectEmailRule originalRule, ProjectEmailRule updatedRule);
    void DeleteRule(ProjectEmailRule rule);
    void MoveEmail(ProjectEmailFile email, ProjectMasterItem targetProject);
    int ApplyRules(ProjectEmailFolder folder);
}

public sealed class ProjectEmailService(DbConnectionFactory connections, DatabaseSettings settings) : IProjectEmailService
{
    public IReadOnlyList<ProjectEmailFolder> LoadFolders(string employeeId, bool includeAll)
    {
        var projectIds = includeAll ? new HashSet<string>(StringComparer.OrdinalIgnoreCase) : LoadActiveProjectIds(employeeId);
        var projectNames = LoadProjectNames();
        var folders = new List<ProjectEmailFolder>();
        if (!Directory.Exists(settings.EmailStorageRoot))
        {
            return folders;
        }

        foreach (var directory in Directory.GetDirectories(settings.EmailStorageRoot))
        {
            var projectId = Path.GetFileName(directory);
            var isDefault = string.Equals(projectId, "Default", StringComparison.OrdinalIgnoreCase);
            if (!includeAll && !isDefault && !projectIds.Contains(projectId))
            {
                continue;
            }

            var count = Directory.GetFiles(directory, "*.eml", SearchOption.TopDirectoryOnly).Length;
            if (count == 0)
            {
                continue;
            }

            projectNames.TryGetValue(projectId, out var projectName);
            folders.Add(new ProjectEmailFolder(projectId, isDefault ? "Not Categorized" : string.IsNullOrWhiteSpace(projectName) ? projectId : projectName, directory, count));
        }

        return folders.OrderBy(folder => folder.ProjectName).ToList();
    }

    public IReadOnlyList<ProjectEmailFile> LoadFiles(ProjectEmailFolder folder)
    {
        if (!Directory.Exists(folder.FolderPath))
        {
            return Array.Empty<ProjectEmailFile>();
        }

        return Directory.GetFiles(folder.FolderPath, "*.eml", SearchOption.TopDirectoryOnly)
            .Select(path => new FileInfo(path))
            .OrderByDescending(file => file.LastWriteTime)
            .Select(file => new ProjectEmailFile(folder.ProjectName, EmailSubjectReader.GetSubject(file.FullName), file.FullName, file.LastWriteTime))
            .ToList();
    }

    public IReadOnlyList<ProjectMasterItem> LoadTargetProjects()
    {
        var rows = new List<ProjectMasterItem>();
        using var conn = connections.CreateAesConnection();
        conn.Open();
        using var cmd = new MySqlCommand(@"
SELECT p.client_id,
       COALESCE(NULLIF(c.client_name, ''), p.client_id) AS client_name,
       p.proj_id,
       p.proj_name
FROM projdb p
LEFT JOIN clientele c ON c.client_id = p.client_id
WHERE p.proj_status = 'OPEN' AND COALESCE(p.proj_tonnage, '') <> '2'
ORDER BY client_name ASC, p.proj_name ASC;", conn);
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            rows.Add(new ProjectMasterItem(
                ReadString(reader, "client_id"),
                ReadString(reader, "client_name"),
                ReadString(reader, "proj_id"),
                ReadString(reader, "proj_name")));
        }

        return rows;
    }

    public IReadOnlyList<ProjectEmailRule> LoadRules()
    {
        var columns = LoadEmailRuleColumns();
        var projectNames = LoadProjectNames();
        var rules = new List<ProjectEmailRule>();
        using var conn = connections.CreateSevenProcessConnection();
        conn.Open();
        using var cmd = new MySqlCommand($"SELECT * FROM EmailRules ORDER BY {QuoteIdentifier(columns.ConditionColumn)}, {QuoteIdentifier(columns.ValueColumn)}", conn);
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            var condition = reader[columns.ConditionOrdinal].ToString() ?? string.Empty;
            var value = reader[columns.ValueOrdinal].ToString() ?? string.Empty;
            var projectId = reader[columns.ProjectOrdinal].ToString() ?? string.Empty;
            projectNames.TryGetValue(projectId, out var projectName);
            rules.Add(new ProjectEmailRule(condition, value, projectId, string.IsNullOrWhiteSpace(projectName) ? projectId : projectName));
        }

        return rules;
    }

    public void AddRule(ProjectEmailRule rule)
    {
        var columns = LoadEmailRuleColumns();
        using var conn = connections.CreateSevenProcessConnection();
        conn.Open();
        using var cmd = new MySqlCommand($@"
INSERT INTO EmailRules ({QuoteIdentifier(columns.ConditionColumn)}, {QuoteIdentifier(columns.ValueColumn)}, {QuoteIdentifier(columns.ProjectColumn)})
VALUES (@condition, @value, @projectId);", conn);
        AddRuleParameters(cmd, rule);
        cmd.ExecuteNonQuery();
    }

    public void UpdateRule(ProjectEmailRule originalRule, ProjectEmailRule updatedRule)
    {
        var columns = LoadEmailRuleColumns();
        using var conn = connections.CreateSevenProcessConnection();
        conn.Open();
        using var cmd = new MySqlCommand($@"
UPDATE EmailRules
SET {QuoteIdentifier(columns.ConditionColumn)} = @newCondition,
    {QuoteIdentifier(columns.ValueColumn)} = @newValue,
    {QuoteIdentifier(columns.ProjectColumn)} = @newProjectId
WHERE {QuoteIdentifier(columns.ConditionColumn)} = @oldCondition
  AND {QuoteIdentifier(columns.ValueColumn)} = @oldValue
  AND {QuoteIdentifier(columns.ProjectColumn)} = @oldProjectId
LIMIT 1;", conn);
        cmd.Parameters.AddWithValue("@newCondition", updatedRule.ConditionName);
        cmd.Parameters.AddWithValue("@newValue", updatedRule.MatchValue);
        cmd.Parameters.AddWithValue("@newProjectId", updatedRule.ProjectId);
        cmd.Parameters.AddWithValue("@oldCondition", originalRule.ConditionName);
        cmd.Parameters.AddWithValue("@oldValue", originalRule.MatchValue);
        cmd.Parameters.AddWithValue("@oldProjectId", originalRule.ProjectId);
        cmd.ExecuteNonQuery();
    }

    public void DeleteRule(ProjectEmailRule rule)
    {
        var columns = LoadEmailRuleColumns();
        using var conn = connections.CreateSevenProcessConnection();
        conn.Open();
        using var cmd = new MySqlCommand($@"
DELETE FROM EmailRules
WHERE {QuoteIdentifier(columns.ConditionColumn)} = @condition
  AND {QuoteIdentifier(columns.ValueColumn)} = @value
  AND {QuoteIdentifier(columns.ProjectColumn)} = @projectId
LIMIT 1;", conn);
        AddRuleParameters(cmd, rule);
        cmd.ExecuteNonQuery();
    }

    public void MoveEmail(ProjectEmailFile email, ProjectMasterItem targetProject)
    {
        if (!File.Exists(email.FilePath))
        {
            throw new FileNotFoundException("Email file was not found.", email.FilePath);
        }

        MoveEmailFile(email.FilePath, targetProject.ProjectId);
    }

    public int ApplyRules(ProjectEmailFolder folder)
    {
        if (!Directory.Exists(folder.FolderPath))
        {
            return 0;
        }

        var rules = LoadRules();
        if (rules.Count == 0)
        {
            return 0;
        }

        var moved = 0;
        foreach (var file in Directory.GetFiles(folder.FolderPath, "*.eml", SearchOption.TopDirectoryOnly).ToList())
        {
            var targetProjectId = FindRuleTarget(file, rules);
            if (string.IsNullOrWhiteSpace(targetProjectId) || targetProjectId.Equals(folder.ProjectId, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            MoveEmailFile(file, targetProjectId);
            moved++;
        }

        return moved;
    }

    private string? FindRuleTarget(string filePath, IReadOnlyList<ProjectEmailRule> rules)
    {
        var message = ReadRuleMessage(filePath);
        foreach (var rule in rules)
        {
            var value = rule.ConditionName.ToLowerInvariant() switch
            {
                "from" => message.From,
                "subject" => message.Subject,
                "body" => message.Body,
                _ => string.Empty
            };

            if (value.Contains(rule.MatchValue, StringComparison.OrdinalIgnoreCase))
            {
                return rule.ProjectId;
            }
        }

        return null;
    }

    private void MoveEmailFile(string sourcePath, string targetProjectId)
    {
        var targetFolder = Path.Combine(settings.EmailStorageRoot, targetProjectId);
        Directory.CreateDirectory(targetFolder);
        var targetPath = BuildUniquePath(Path.Combine(targetFolder, Path.GetFileName(sourcePath)));
        File.Move(sourcePath, targetPath);
        MoveAttachmentFolder(sourcePath, targetPath);
    }

    private static void MoveAttachmentFolder(string sourceEmailPath, string targetEmailPath)
    {
        var sourceFolder = Path.GetDirectoryName(sourceEmailPath);
        var targetFolder = Path.GetDirectoryName(targetEmailPath);
        if (string.IsNullOrWhiteSpace(sourceFolder) || string.IsNullOrWhiteSpace(targetFolder))
        {
            return;
        }

        var sourceAttachmentPath = Path.Combine(sourceFolder, "attachments", Path.GetFileNameWithoutExtension(sourceEmailPath));
        if (!Directory.Exists(sourceAttachmentPath))
        {
            return;
        }

        var targetAttachmentRoot = Path.Combine(targetFolder, "attachments");
        Directory.CreateDirectory(targetAttachmentRoot);
        var targetAttachmentPath = BuildUniqueDirectoryPath(Path.Combine(targetAttachmentRoot, Path.GetFileNameWithoutExtension(targetEmailPath)));
        Directory.Move(sourceAttachmentPath, targetAttachmentPath);
    }

    private static string BuildUniquePath(string path)
    {
        if (!File.Exists(path))
        {
            return path;
        }

        var directory = Path.GetDirectoryName(path) ?? string.Empty;
        var name = Path.GetFileNameWithoutExtension(path);
        var extension = Path.GetExtension(path);
        for (var index = 2; ; index++)
        {
            var candidate = Path.Combine(directory, $"{name} ({index}){extension}");
            if (!File.Exists(candidate))
            {
                return candidate;
            }
        }
    }

    private static string BuildUniqueDirectoryPath(string path)
    {
        if (!Directory.Exists(path))
        {
            return path;
        }

        var parent = Path.GetDirectoryName(path) ?? string.Empty;
        var name = Path.GetFileName(path);
        for (var index = 2; ; index++)
        {
            var candidate = Path.Combine(parent, $"{name} ({index})");
            if (!Directory.Exists(candidate))
            {
                return candidate;
            }
        }
    }

    private static RuleMessage ReadRuleMessage(string filePath)
    {
        try
        {
            var message = Message.Load(new FileInfo(filePath));
            var headers = message.Headers;
            return new RuleMessage(
                headers?.From?.ToString() ?? string.Empty,
                headers?.Subject ?? EmailSubjectReader.GetSubject(filePath),
                (message.TextBody?.GetBodyAsText() ?? string.Empty) + "\n" + (message.HtmlBody?.GetBodyAsText() ?? string.Empty));
        }
        catch
        {
            return new RuleMessage(string.Empty, EmailSubjectReader.GetSubject(filePath), string.Empty);
        }
    }

    private HashSet<string> LoadActiveProjectIds(string employeeId)
    {
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using var conn = connections.CreateSevenProcessConnection();
            conn.Open();
            using var cmd = new MySqlCommand("SELECT DISTINCT proj_id FROM ProjTeam WHERE emp_id = @empId", conn);
            cmd.Parameters.AddWithValue("@empId", employeeId);
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                ids.Add(reader[0].ToString() ?? string.Empty);
            }
        }
        catch
        {
        }

        return ids;
    }

    private Dictionary<string, string> LoadProjectNames()
    {
        var names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        using var conn = connections.CreateAesConnection();
        conn.Open();
        using var cmd = new MySqlCommand("SELECT proj_id, proj_name FROM projdb", conn);
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            names[reader["proj_id"].ToString() ?? string.Empty] = reader["proj_name"].ToString() ?? string.Empty;
        }

        return names;
    }

    private EmailRuleColumns LoadEmailRuleColumns()
    {
        using var conn = connections.CreateSevenProcessConnection();
        conn.Open();
        using var cmd = new MySqlCommand("SHOW COLUMNS FROM EmailRules", conn);
        using var reader = cmd.ExecuteReader();
        var columns = new List<string>();
        while (reader.Read())
        {
            columns.Add(reader["Field"].ToString() ?? string.Empty);
        }

        if (columns.Count < 3)
        {
            throw new InvalidOperationException("EmailRules must have at least three columns.");
        }

        return new EmailRuleColumns(columns[0], columns[1], columns[2], 0, 1, 2);
    }

    private static void AddRuleParameters(MySqlCommand cmd, ProjectEmailRule rule)
    {
        cmd.Parameters.AddWithValue("@condition", rule.ConditionName);
        cmd.Parameters.AddWithValue("@value", rule.MatchValue);
        cmd.Parameters.AddWithValue("@projectId", rule.ProjectId);
    }

    private static string QuoteIdentifier(string value) => "`" + value.Replace("`", "``") + "`";
    private static string ReadString(MySqlDataReader reader, string name) => reader[name] == DBNull.Value ? string.Empty : reader[name].ToString() ?? string.Empty;

    private sealed record EmailRuleColumns(string ConditionColumn, string ValueColumn, string ProjectColumn, int ConditionOrdinal, int ValueOrdinal, int ProjectOrdinal);
    private sealed record RuleMessage(string From, string Subject, string Body);
}
