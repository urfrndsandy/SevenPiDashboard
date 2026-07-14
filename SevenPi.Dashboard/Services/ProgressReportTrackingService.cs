using SevenPi.Dashboard.Models;
using MySql.Data.MySqlClient;

namespace SevenPi.Dashboard.Services;

public interface IProgressReportTrackingService
{
    IReadOnlyList<ProgressReportReminder> LoadPendingReminders(string employeeId, DateTime date);
    void MarkSent(string employeeId, string projectId, DateTime reportDate, string sentBy);
}

public sealed class MySqlProgressReportTrackingService(DbConnectionFactory connections) : IProgressReportTrackingService
{
    private const string TrackingTableName = "aes_datastore.progressreport_sent";
    private const int CarryOverWeeks = 8;

    public IReadOnlyList<ProgressReportReminder> LoadPendingReminders(string employeeId, DateTime date)
    {
        var reminders = new List<ProgressReportReminder>();
        var reportDates = GetOpenProgressReportDueDates(date).ToList();
        if (reportDates.Count == 0)
        {
            return reminders;
        }

        try
        {
            EnsureTrackingTable();
            var requiredProjectIds = LoadRequiredProjectIds();
            if (requiredProjectIds.Count == 0)
            {
                return reminders;
            }

            var assignedProjectIds = LoadAssignedProgressReportProjects(employeeId, requiredProjectIds);
            if (assignedProjectIds.Count == 0)
            {
                return reminders;
            }

            var projectNames = LoadProjectNames();
            foreach (var reportDate in reportDates.OrderBy(reportDate => reportDate))
            {
                var sentProjectIds = LoadSentProjectIds(employeeId, reportDate);
                foreach (var projectId in assignedProjectIds.Where(projectId => !sentProjectIds.Contains(projectId)).OrderBy(projectId => projectId))
                {
                    projectNames.TryGetValue(projectId, out var projectName);
                    var dueText = reportDate.Date == date.Date ? "Today" : "Due " + reportDate.ToString("dd MMM yyyy");
                    reminders.Add(new ProgressReportReminder(projectId, string.IsNullOrWhiteSpace(projectName) ? projectId : projectName, dueText, reportDate));
                }
            }
        }
        catch
        {
            return reminders;
        }

        return reminders;
    }

    public void MarkSent(string employeeId, string projectId, DateTime reportDate, string sentBy)
    {
        if (string.IsNullOrWhiteSpace(employeeId) || string.IsNullOrWhiteSpace(projectId))
        {
            throw new InvalidOperationException("A user and project are required to mark a progress report as sent.");
        }

        EnsureTrackingTable();
        using var conn = connections.CreateAesConnection();
        conn.Open();
        using var cmd = new MySqlCommand(@"
INSERT INTO aes_datastore.progressreport_sent (employee_id, project_id, report_date, sent_at, sent_by)
VALUES (@employeeId, @projectId, @reportDate, NOW(), @sentBy)
ON DUPLICATE KEY UPDATE sent_at = VALUES(sent_at), sent_by = VALUES(sent_by);", conn);
        cmd.Parameters.AddWithValue("@employeeId", employeeId.Trim());
        cmd.Parameters.AddWithValue("@projectId", projectId.Trim());
        cmd.Parameters.AddWithValue("@reportDate", reportDate.Date.ToString("yyyy-MM-dd"));
        cmd.Parameters.AddWithValue("@sentBy", string.IsNullOrWhiteSpace(sentBy) ? employeeId.Trim() : sentBy.Trim());
        cmd.ExecuteNonQuery();
    }


    private static DateTime? GetProgressReportDueDate(DateTime date)
    {
        return date.DayOfWeek switch
        {
            DayOfWeek.Friday => date.Date,
            DayOfWeek.Monday => date.Date.AddDays(-3),
            _ => null
        };
    }
    private static IEnumerable<DateTime> GetOpenProgressReportDueDates(DateTime date)
    {
        var latestFriday = MostRecentFriday(date.Date);
        for (var i = CarryOverWeeks - 1; i >= 0; i--)
        {
            yield return latestFriday.AddDays(-7 * i);
        }
    }

    private static DateTime MostRecentFriday(DateTime date)
    {
        var daysSinceFriday = ((int)date.DayOfWeek - (int)DayOfWeek.Friday + 7) % 7;
        return date.AddDays(-daysSinceFriday);
    }
    private void EnsureTrackingTable()
    {
        using var conn = connections.CreateAesConnection();
        conn.Open();
        using var cmd = new MySqlCommand(@"
CREATE TABLE IF NOT EXISTS aes_datastore.progressreport_sent (
    id INT NOT NULL AUTO_INCREMENT,
    employee_id VARCHAR(30) NOT NULL,
    project_id VARCHAR(80) NOT NULL,
    report_date DATE NOT NULL,
    sent_at DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP,
    sent_by VARCHAR(150) NOT NULL,
    PRIMARY KEY (id),
    UNIQUE KEY uq_progressreport_sent_user_project_date (employee_id, project_id, report_date),
    INDEX ix_progressreport_sent_date (report_date),
    INDEX ix_progressreport_sent_project (project_id)
);", conn);
        cmd.ExecuteNonQuery();
    }

    private HashSet<string> LoadRequiredProjectIds()
    {
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using var conn = connections.CreateAesConnection();
        conn.Open();
        using var cmd = new MySqlCommand("SELECT DISTINCT proj_id FROM aes_datastore.progressreport WHERE weeklyReport = 'yes'", conn);
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            ids.Add(reader[0].ToString() ?? string.Empty);
        }

        return ids;
    }

    private HashSet<string> LoadAssignedProgressReportProjects(string employeeId, HashSet<string> requiredProjectIds)
    {
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using var conn = connections.CreateSevenProcessConnection();
        conn.Open();
        using var cmd = new MySqlCommand(@"
SELECT DISTINCT proj_id
FROM ProjTeam
WHERE emp_id = @empId
  AND (emp_role = 'Proj.Coordinator' OR emp_role = 'Checker');", conn);
        cmd.Parameters.AddWithValue("@empId", employeeId);
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            var projectId = reader[0].ToString() ?? string.Empty;
            if (requiredProjectIds.Contains(projectId))
            {
                ids.Add(projectId);
            }
        }

        return ids;
    }

    private HashSet<string> LoadSentProjectIds(string employeeId, DateTime reportDate)
    {
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using var conn = connections.CreateAesConnection();
        conn.Open();
        using var cmd = new MySqlCommand(@"
SELECT project_id
FROM aes_datastore.progressreport_sent
WHERE employee_id = @employeeId
  AND report_date = @reportDate;", conn);
        cmd.Parameters.AddWithValue("@employeeId", employeeId);
        cmd.Parameters.AddWithValue("@reportDate", reportDate.ToString("yyyy-MM-dd"));
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            ids.Add(reader[0].ToString() ?? string.Empty);
        }

        return ids;
    }

    private Dictionary<string, string> LoadProjectNames()
    {
        var names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        using var conn = connections.CreateAesConnection();
        conn.Open();
        using var cmd = new MySqlCommand("SELECT proj_id, proj_name FROM aes_datastore.projdb", conn);
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            names[reader["proj_id"].ToString() ?? string.Empty] = reader["proj_name"].ToString() ?? string.Empty;
        }

        return names;
    }
}







