using System.IO;
using SevenPi.Dashboard.Models;
using MySql.Data.MySqlClient;

namespace SevenPi.Dashboard.Services;

public sealed class MySqlDashboardSummaryService(DbConnectionFactory connections, DatabaseSettings settings, IProgressReportTrackingService progressReportTracking) : IDashboardSummaryService
{
    public DashboardSummary BuildFor(AuthenticatedUser user)
    {
        var now = DateTime.Now;
        var shipments = LoadShipments(user.EmployeeId);
        var workItems = shipments
            .Select(s => new WorkQueueItem($"{s.Type} - {s.Stage}".Trim(' ', '-'), s.Project, s.Status.Contains("overdue", StringComparison.OrdinalIgnoreCase) ? "High" : "Medium", s.Status.Contains("overdue", StringComparison.OrdinalIgnoreCase)))
            .ToList();
        var emails = LoadProjectEmails(user.EmployeeId);
        var progressReports = progressReportTracking.LoadPendingReminders(user.EmployeeId, now);
        var messages = BuildMessages(shipments, emails, progressReports);
        var loginTime = LoadLoginTime(user.EmployeeId) ?? now.ToString("HH:mm:ss");

        var metrics = new List<DashboardMetric>
        {
            new("Assigned shipments", shipments.Count.ToString(), "Blue"),
            new("Pending tasks", workItems.Count(item => !item.IsBlocked).ToString(), "Green"),
            new("Progress reports", progressReports.Count.ToString(), "Amber"),
            new("Project emails", emails.Sum(ReadCountFromEmailItem).ToString(), "Red")
        };

        return new DashboardSummary(
            user.DisplayName,
            now.ToString("dddd, dd MMM yyyy"),
            loginTime,
            LoadProfilePhotoPath(user.EmployeeId),
            metrics,
            shipments,
            workItems,
            emails,
            messages,
            progressReports);
    }

    public DashboardSummary BuildFor(string userName)
    {
        return BuildFor(new AuthenticatedUser(userName, string.Empty, userName, string.Empty, "G", string.Empty));
    }

    private List<ShipmentEvent> LoadShipments(string employeeId)
    {
        var rows = new List<ShipmentEvent>();
        var managedTeam = LoadManagedTeam(employeeId);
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
    MIN(aw.role) AS role,
    MIN(aw.date) AS date,
    CASE
        WHEN MIN(aw.date) < CURDATE() THEN 'Overdue'
        WHEN MIN(aw.date) = CURDATE() THEN 'Due today'
        ELSE 'Scheduled'
    END AS status_text
FROM allotedworks aw
LEFT JOIN events e ON e.Id = aw.ship_id
LEFT JOIN emp_roles er ON er.emp_id = aw.emp_id
WHERE aw.date >= DATE_SUB(CURDATE(), INTERVAL 7 DAY)
  AND (
      (@managedTeam = '' AND aw.emp_id = @empId)
      OR
      (@managedTeam <> ''
       AND LEFT(TRIM(COALESCE(er.teamposition, '')), 1) = @managedTeam
       AND COALESCE(e.status, 0) = 0)
  )
GROUP BY aw.ship_id, e.project_name, aw.project_name, e.shipment, aw.shipment_desc,
         e.type, e.element, e.stage
ORDER BY date ASC
LIMIT 40;", conn);
        cmd.Parameters.AddWithValue("@empId", employeeId);
        cmd.Parameters.AddWithValue("@managedTeam", managedTeam);

        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            rows.Add(new ShipmentEvent(
                ReadInt(reader, "ship_id"),
                ReadString(reader, "project_name"),
                FirstNonEmpty(ReadString(reader, "type_name"), ReadString(reader, "shipment_desc")),
                ReadString(reader, "element_name"),
                FirstNonEmpty(ReadString(reader, "stage_name"), ReadString(reader, "role")),
                ReadDate(reader, "date"),
                ReadString(reader, "status_text")));
        }

        return rows;
    }

    private string LoadManagedTeam(string employeeId)
    {
        using var conn = connections.CreateCalendarConnection();
        conn.Open();
        using var cmd = new MySqlCommand("SELECT COALESCE(teamposition, '') FROM emp_roles WHERE emp_id = @empId LIMIT 1", conn);
        cmd.Parameters.AddWithValue("@empId", employeeId);
        var teamPosition = (cmd.ExecuteScalar()?.ToString() ?? string.Empty).Trim().ToUpperInvariant();
        if (teamPosition.Length < 2 || teamPosition[1] != '1')
        {
            return string.Empty;
        }

        return teamPosition[0] is 'A' or 'V' or 'S' or 'T' or 'N'
            ? teamPosition[0].ToString()
            : string.Empty;
    }

    private List<ProjectEmailItem> LoadProjectEmails(string employeeId)
    {
        var projectIds = LoadActiveProjectIds(employeeId);
        var projectNames = LoadProjectNames();
        var emails = new List<ProjectEmailItem>();

        if (!Directory.Exists(settings.EmailStorageRoot))
        {
            return emails;
        }

        foreach (var directory in Directory.GetDirectories(settings.EmailStorageRoot))
        {
            var projectId = Path.GetFileName(directory);
            if (!string.Equals(projectId, "Default", StringComparison.OrdinalIgnoreCase) && !projectIds.Contains(projectId))
            {
                continue;
            }

            var count = Directory.GetFiles(directory, "*.eml", SearchOption.TopDirectoryOnly).Length;
            if (count == 0)
            {
                continue;
            }

            projectNames.TryGetValue(projectId, out var projectName);
            projectName = string.IsNullOrWhiteSpace(projectName) ? projectId : projectName;
            if (string.Equals(projectId, "Default", StringComparison.OrdinalIgnoreCase))
            {
                projectName = "Not Categorized";
            }

            emails.Add(new ProjectEmailItem($"{count} open email(s)", directory, projectName, "Open", false));
        }

        return emails.OrderBy(item => item.Project).ToList();
    }

    private string LoadProfilePhotoPath(string employeeId)
    {
        var path = @"\\10.10.1.2\pics\Numbers\" + employeeId + ".jpg";
        return File.Exists(path) ? path : string.Empty;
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
            return ids;
        }

        return ids;
    }

    private Dictionary<string, string> LoadProjectNames()
    {
        var names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        using var conn = connections.CreateAesConnection();
        conn.Open();
        using var cmd = new MySqlCommand("SELECT proj_id, proj_name FROM projdb WHERE proj_status = 'OPEN'", conn);
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            names[reader["proj_id"].ToString() ?? string.Empty] = reader["proj_name"].ToString() ?? string.Empty;
        }

        return names;
    }

    private string? LoadLoginTime(string employeeId)
    {
        using var conn = connections.CreateAesConnection();
        conn.Open();
        using var cmd = new MySqlCommand("SELECT LoginTime FROM login WHERE UserID = @empId AND Date = CURDATE() ORDER BY LoginTime LIMIT 1", conn);
        cmd.Parameters.AddWithValue("@empId", employeeId);
        var value = cmd.ExecuteScalar();
        return value == null || value == DBNull.Value ? null : value.ToString();
    }

    private static List<UserMessage> BuildMessages(IReadOnlyList<ShipmentEvent> shipments, IReadOnlyList<ProjectEmailItem> emails, IReadOnlyList<ProgressReportReminder> progressReports)
    {
        var messages = new List<UserMessage>();
        foreach (var report in progressReports.Take(5))
        {
            messages.Add(new UserMessage(Guid.NewGuid(), "Progress report due", report.ProjectName + " needs a weekly progress report today.", "Report", report.DueText, false));
        }

        foreach (var shipment in shipments.Where(s => s.Status != "Scheduled").Take(5))
        {
            messages.Add(new UserMessage(Guid.NewGuid(), shipment.Status + " shipment", shipment.Project + " - " + shipment.Type, "Shipment", shipment.DueText, false));
        }

        foreach (var email in emails.Take(5))
        {
            messages.Add(new UserMessage(Guid.NewGuid(), "Project email queue", email.Project + " has " + email.Subject.ToLowerInvariant(), "Email", email.ReceivedText, false));
        }

        return messages;
    }

    private static int ReadCountFromEmailItem(ProjectEmailItem item)
    {
        var first = item.Subject.Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
        return int.TryParse(first, out var count) ? count : 0;
    }

    private static string ReadString(MySqlDataReader reader, string name) => reader[name] == DBNull.Value ? string.Empty : reader[name].ToString() ?? string.Empty;
    private static int ReadInt(MySqlDataReader reader, string name) => int.TryParse(ReadString(reader, name), out var value) ? value : 0;
    private static string ReadDate(MySqlDataReader reader, string name) => DateTime.TryParse(ReadString(reader, name), out var value) ? value.ToString("dd MMM yyyy") : string.Empty;
    private static string FirstNonEmpty(params string[] values) => values.FirstOrDefault(value => !string.IsNullOrWhiteSpace(value)) ?? string.Empty;
}
