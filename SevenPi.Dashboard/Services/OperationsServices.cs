using System.IO;
using MsgReader.Mime;
using SevenPi.Dashboard.Models;
using MySql.Data.MySqlClient;

namespace SevenPi.Dashboard.Services;

public interface IWorkService
{
    IReadOnlyList<WorkOption> LoadAllottedWork(string employeeId);
    IReadOnlyList<WorkOption> LoadCalendarWork(string employeeId, DateTime startDate, DateTime endDate);
    IReadOnlyList<CalendarShipment> LoadCalendarShipments(DateTime startDate, DateTime endDate);
    IReadOnlyList<WorkTask> LoadTasks(string department);
    CurrentWorkSession StartWork(AuthenticatedUser user, WorkOption work, WorkTask task);
    void SaveWorkSession(CurrentWorkSession session, double totalHours, bool keepLive = true);
}

public sealed class MySqlWorkService(DbConnectionFactory connections) : IWorkService
{
    public IReadOnlyList<WorkOption> LoadAllottedWork(string employeeId)
    {
        return LoadWork(employeeId, DateTime.Today, DateTime.Today.AddMonths(2), openOnly: true);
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
            var teamKey = projectTeams.TryGetValue(projectId, out var resolvedTeam) ? resolvedTeam : "UNKNOWN";
            rows.Add(new CalendarShipment(
                ReadInt(reader, "Id"),
                ReadString(reader, "project_name"),
                ReadString(reader, "shipment"),
                ReadString(reader, "type"),
                ReadString(reader, "element"),
                ReadString(reader, "stage"),
                ReadDateValue(reader, "date"),
                ReadString(reader, "status") == "1" ? "Complete" : "Open",
                teamKey,
                TeamName(teamKey),
                string.Empty,
                ReadString(reader, "hours")));
        }

        return rows;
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
        return key is "A" or "V" or "S" or "T" ? key : "UNKNOWN";
    }

    private static string TeamName(string teamKey) => teamKey switch
    {
        "A" => "Aldrin",
        "V" => "Vijay",
        "S" => "Selva",
        "T" => "Taj",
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
                return new CurrentWorkSession(pk, work.Project, task.Activity, existingHours, false);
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

        return new CurrentWorkSession(pk, work.Project, task.Activity, 0, true);
    }

    public void SaveWorkSession(CurrentWorkSession session, double totalHours, bool keepLive = true)
    {
        using var conn = connections.CreateAesConnection();
        conn.Open();
        using var cmd = new MySqlCommand("UPDATE timesheet SET hours_c1 = @hours, live = @live WHERE pk = @pk", conn);
        cmd.Parameters.AddWithValue("@hours", Math.Round(totalHours, 2));
        cmd.Parameters.AddWithValue("@live", keepLive ? "yes" : "no");
        cmd.Parameters.AddWithValue("@pk", session.PrimaryKey);
        cmd.ExecuteNonQuery();
    }
    private static string RoleToDepartment(string role) => role switch
    {
        "Checker" => "Checking",
        "Editor" => "Editing",
        "Modeler" => "Modeling",
        _ => string.IsNullOrWhiteSpace(role) ? "Other" : role
    };

    private static int GetIsoWeekNumber(DateTime date)
    {
        var calendar = System.Globalization.CultureInfo.InvariantCulture.Calendar;
        return calendar.GetWeekOfYear(date, System.Globalization.CalendarWeekRule.FirstFourDayWeek, DayOfWeek.Monday);
    }

    private static string ReadString(MySqlDataReader reader, string name) => reader[name] == DBNull.Value ? string.Empty : reader[name].ToString() ?? string.Empty;
    private static int ReadInt(MySqlDataReader reader, string name) => int.TryParse(ReadString(reader, name), out var value) ? value : 0;
    private static DateTime ReadDateValue(MySqlDataReader reader, string name) => DateTime.TryParse(ReadString(reader, name), out var value) ? value : DateTime.Today;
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