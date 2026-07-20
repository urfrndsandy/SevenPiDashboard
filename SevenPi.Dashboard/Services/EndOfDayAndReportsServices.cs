using SevenPi.Dashboard.Models;
using MySql.Data.MySqlClient;

namespace SevenPi.Dashboard.Services;

public interface IEndOfDayService
{
    IReadOnlyList<EndOfDayTaskItem> LoadTasks(string employeeId);
    void CompleteShipment(int eventId);
    DateTime PostponeShipment(int eventId);
}

public sealed class MySqlEndOfDayService(DbConnectionFactory connections) : IEndOfDayService
{
    public IReadOnlyList<EndOfDayTaskItem> LoadTasks(string employeeId)
    {
        var rows = new List<EndOfDayTaskItem>();
        using var conn = connections.CreateCalendarConnection();
        conn.Open();
        using var cmd = new MySqlCommand(@"
SELECT e.Id,
       COALESCE(NULLIF(e.project_name, ''), MAX(NULLIF(aw.project_name, '')), '') AS project_name,
       COALESCE(NULLIF(e.shipment, ''), MAX(NULLIF(aw.shipment_desc, '')), '') AS shipment_desc,
       e.date,
       CASE WHEN e.status = 1 THEN 'Complete' ELSE 'Open' END AS status_text
FROM calendar.events e
LEFT JOIN calendar.allotedworks aw ON aw.ship_id = e.Id
WHERE e.date <= CURDATE()
  AND COALESCE(e.status, 0) <> 1
GROUP BY e.Id, e.project_name, e.shipment, e.date, e.status
ORDER BY e.date ASC, project_name ASC;", conn);
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            rows.Add(new EndOfDayTaskItem(
                ReadInt(reader, "Id"),
                ReadString(reader, "project_name"),
                ReadString(reader, "shipment_desc"),
                ReadDate(reader, "date"),
                ReadString(reader, "status_text")));
        }

        return rows;
    }

    public void CompleteShipment(int eventId)
    {
        using var conn = connections.CreateCalendarConnection();
        conn.Open();
        using var cmd = new MySqlCommand("UPDATE calendar.events SET status = 1 WHERE Id = @eventId", conn);
        cmd.Parameters.AddWithValue("@eventId", eventId);
        cmd.ExecuteNonQuery();
    }

    public DateTime PostponeShipment(int eventId)
    {
        var postponeDate = NextWorkingDay(DateTime.Today.AddDays(1));
        using var conn = connections.CreateCalendarConnection();
        conn.Open();
        using var cmd = new MySqlCommand("UPDATE calendar.events SET date = @date WHERE Id = @eventId", conn);
        cmd.Parameters.AddWithValue("@date", postponeDate.ToString("yyyy-MM-dd"));
        cmd.Parameters.AddWithValue("@eventId", eventId);
        cmd.ExecuteNonQuery();
        return postponeDate;
    }

    private static DateTime NextWorkingDay(DateTime date)
    {
        while (date.DayOfWeek == DayOfWeek.Sunday || IsLeaveSaturday(date))
        {
            date = date.AddDays(1);
        }

        return date;
    }

    private static bool IsLeaveSaturday(DateTime date)
    {
        if (date.DayOfWeek != DayOfWeek.Saturday)
        {
            return false;
        }

        var days = DateTime.DaysInMonth(date.Year, date.Month);
        return date.Day - 7 < 1 || date.Day + 7 > days;
    }

    private static string ReadString(MySqlDataReader reader, string name) => reader[name] == DBNull.Value ? string.Empty : reader[name].ToString() ?? string.Empty;
    private static int ReadInt(MySqlDataReader reader, string name) => int.TryParse(ReadString(reader, name), out var value) ? value : 0;
    private static DateTime ReadDate(MySqlDataReader reader, string name) => DateTime.TryParse(ReadString(reader, name), out var value) ? value : DateTime.Today;
}

public interface IReportsService
{
    IReadOnlyList<DailyHoursReportItem> LoadDailyHours(DateTime date);
    IReadOnlyList<ProjectHoursReportItem> LoadProjectHours(DateTime startDate, DateTime endDate);
    IReadOnlyList<TeamActivityReportItem> LoadTeamActivity();
}

public sealed class MySqlReportsService(DbConnectionFactory connections) : IReportsService
{
    public IReadOnlyList<DailyHoursReportItem> LoadDailyHours(DateTime date)
    {
        var rows = new List<DailyHoursReportItem>();
        using var conn = connections.CreateAesConnection();
        conn.Open();
        using var cmd = new MySqlCommand(@"
SELECT t.emp_id,
       COALESCE(e.emp_name, t.emp_id) AS emp_name,
       SUM(t.hours_c1) AS hours,
       MAX(CASE WHEN t.live = 'yes' THEN 'Live' ELSE '' END) AS live_status
FROM aes_datastore.timesheet t
LEFT JOIN aes_datastore.empdb e ON e.emp_id = t.emp_id
WHERE t.date_id = @dateId
GROUP BY t.emp_id, e.emp_name
ORDER BY emp_name ASC;", conn);
        cmd.Parameters.AddWithValue("@dateId", date.ToString("MM-dd-yyyy"));
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            rows.Add(new DailyHoursReportItem(ReadString(reader, "emp_id"), ReadString(reader, "emp_name"), ReadDouble(reader, "hours"), ReadString(reader, "live_status")));
        }

        return rows;
    }

    public IReadOnlyList<ProjectHoursReportItem> LoadProjectHours(DateTime startDate, DateTime endDate)
    {
        var rows = new List<ProjectHoursReportItem>();
        using var conn = connections.CreateAesConnection();
        conn.Open();
        using var cmd = new MySqlCommand(@"
SELECT t.proj_id,
       COALESCE(p.proj_name, t.proj_id) AS proj_name,
       SUM(t.hours_c1) AS hours
FROM aes_datastore.timesheet t
LEFT JOIN aes_datastore.projdb p ON p.proj_id = t.proj_id
WHERE STR_TO_DATE(t.date_id, '%m-%d-%Y') BETWEEN @startDate AND @endDate
GROUP BY t.proj_id, p.proj_name
ORDER BY hours DESC;", conn);
        cmd.Parameters.AddWithValue("@startDate", startDate.ToString("yyyy-MM-dd"));
        cmd.Parameters.AddWithValue("@endDate", endDate.ToString("yyyy-MM-dd"));
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            rows.Add(new ProjectHoursReportItem(ReadString(reader, "proj_id"), ReadString(reader, "proj_name"), ReadDouble(reader, "hours")));
        }

        return rows;
    }

    public IReadOnlyList<TeamActivityReportItem> LoadTeamActivity()
    {
        var loggedIn = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using (var aes = connections.CreateAesConnection())
        {
            aes.Open();
            using var loginCmd = new MySqlCommand("SELECT DISTINCT UserID FROM login WHERE Date = CURDATE()", aes);
            using var loginReader = loginCmd.ExecuteReader();
            while (loginReader.Read())
            {
                loggedIn.Add(loginReader[0].ToString() ?? string.Empty);
            }
        }

        var rows = new List<TeamActivityReportItem>();
        using var conn = connections.CreateCalendarConnection();
        conn.Open();
        using var cmd = new MySqlCommand(@"
SELECT emp_id, emp_name, COALESCE(emp_role, '') AS emp_role, COALESCE(teamposition, '') AS teamposition, COALESCE(machineIP, '') AS machineIP
FROM calendar.emp_roles
ORDER BY teamposition, emp_name;", conn);
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            var empId = ReadString(reader, "emp_id");
            rows.Add(new TeamActivityReportItem(empId, ReadString(reader, "emp_name"), ReadString(reader, "emp_role"), ReadString(reader, "teamposition"), ReadString(reader, "machineIP"), loggedIn.Contains(empId) ? "Logged in" : "Not logged in"));
        }

        return rows;
    }

    private static string ReadString(MySqlDataReader reader, string name) => reader[name] == DBNull.Value ? string.Empty : reader[name].ToString() ?? string.Empty;
    private static double ReadDouble(MySqlDataReader reader, string name) => double.TryParse(ReadString(reader, name), out var value) ? Math.Round(value, 2) : 0;
}
