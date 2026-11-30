using System.Net;
using System.Net.Sockets;
using SevenPi.Dashboard.Models;
using MySql.Data.MySqlClient;

namespace SevenPi.Dashboard.Services;

public interface IAuthenticationService
{
    LoginResult Authenticate(string emailAddress, string password);
}

public sealed class DatabaseAuthenticationService(DbConnectionFactory connections) : IAuthenticationService
{
    public LoginResult Authenticate(string emailAddress, string password)
    {
        var key = emailAddress.Trim();
        if (string.IsNullOrWhiteSpace(key))
        {
            return LoginResult.Fail("Enter your email address.");
        }

        if (string.IsNullOrWhiteSpace(password))
        {
            return LoginResult.Fail("Enter your password.");
        }

        var lockout = LoginAttempts.GetRemainingLockout(key);
        if (lockout > TimeSpan.Zero)
        {
            return LoginResult.Fail($"Too many failed sign-in attempts. Try again in {FormatWait(lockout)}.");
        }

        try
        {
            using var aes = connections.CreateAesConnection();
            aes.Open();
            // Email, employee id and employee name are all accepted. Several rows can share a
            // name, so every candidate is checked and active accounts are preferred.
            using var empCmd = new MySqlCommand(@"
SELECT emp_id, emp_name, COALESCE(emp_email, '') AS emp_email, COALESCE(emp_category, '') AS emp_category,
       COALESCE(emp_password, '') AS emp_password,
       UPPER(TRIM(COALESCE(emp_status, ''))) = 'Y' AS is_active
FROM empdb
WHERE LOWER(emp_email) = LOWER(@key)
   OR CAST(emp_id AS CHAR) = @key
   OR emp_name = @key
ORDER BY is_active DESC,
         LOWER(emp_email) = LOWER(@key) DESC,
         CAST(emp_id AS CHAR) = @key DESC
LIMIT 20;", aes);
            empCmd.Parameters.AddWithValue("@key", key);

            var candidates = new List<EmployeeCandidate>();
            using (var reader = empCmd.ExecuteReader())
            {
                while (reader.Read())
                {
                    candidates.Add(new EmployeeCandidate(
                        reader["emp_id"].ToString() ?? string.Empty,
                        reader["emp_name"].ToString() ?? key,
                        reader["emp_email"].ToString() ?? key,
                        reader["emp_category"].ToString() ?? string.Empty,
                        reader["emp_password"].ToString() ?? string.Empty,
                        Convert.ToInt64(reader["is_active"]) == 1));
                }
            }

            if (candidates.Count == 0)
            {
                LoginAttempts.RecordFailure(key);
                return LoginResult.Fail("Email address was not found in empdb.");
            }

            var matched = candidates.FirstOrDefault(candidate => PasswordsMatch(password, candidate.StoredPassword));
            if (matched == null)
            {
                LoginAttempts.RecordFailure(key);
                return LoginResult.Fail("Invalid email address or password.");
            }

            if (!matched.IsActive)
            {
                LoginAttempts.RecordFailure(key);
                return LoginResult.Fail("This employee account is disabled. Contact your administrator.");
            }

            LoginAttempts.Reset(key);
            var employeeId = matched.EmployeeId;
            var employeeName = matched.EmployeeName;
            var email = matched.Email;
            var category = matched.Category;

            var role = string.Empty;
            var shift = "G";
            using var calendar = connections.CreateCalendarConnection();
            calendar.Open();
            using var roleCmd = new MySqlCommand(@"
SELECT COALESCE(emp_role, '') AS emp_role, COALESCE(Shift, 'G') AS Shift
FROM emp_roles
WHERE emp_id = @empId
LIMIT 1;", calendar);
            roleCmd.Parameters.AddWithValue("@empId", employeeId);

            using var roleReader = roleCmd.ExecuteReader();
            if (roleReader.Read())
            {
                role = roleReader["emp_role"].ToString() ?? string.Empty;
                shift = roleReader["Shift"].ToString() ?? "G";
            }

            roleReader.Close();
            UpdateMachineIp(calendar, employeeId);

            return LoginResult.Success(new AuthenticatedUser(employeeId, email, employeeName, role, shift, category));
        }
        catch (Exception ex)
        {
            return LoginResult.Fail("Could not validate login against the database: " + ex.Message);
        }
    }

    // Shared across instances so the limit holds no matter how the service is created.
    private static readonly LoginAttemptLimiter LoginAttempts = new(maxFailures: 5, window: TimeSpan.FromMinutes(15), lockout: TimeSpan.FromMinutes(15));

    private sealed record EmployeeCandidate(string EmployeeId, string EmployeeName, string Email, string Category, string StoredPassword, bool IsActive);

    private static string FormatWait(TimeSpan wait)
    {
        var minutes = (int)Math.Ceiling(wait.TotalMinutes);
        return minutes <= 1 ? "1 minute" : minutes + " minutes";
    }

    private static bool PasswordsMatch(string suppliedPassword, string storedPassword)
    {
        return !string.IsNullOrEmpty(storedPassword)
            && string.Equals(suppliedPassword.Trim(), storedPassword.Trim(), StringComparison.Ordinal);
    }

    private static void UpdateMachineIp(MySqlConnection calendar, string employeeId)
    {
        try
        {
            var ipAddress = GetLocalIpAddress();
            if (string.IsNullOrWhiteSpace(ipAddress))
            {
                return;
            }

            using var cmd = new MySqlCommand("UPDATE calendar.emp_roles SET machineIP = @ipAddress WHERE emp_id = @empId", calendar);
            cmd.Parameters.AddWithValue("@ipAddress", ipAddress);
            cmd.Parameters.AddWithValue("@empId", employeeId);
            cmd.ExecuteNonQuery();
        }
        catch
        {
            // IP tracking should not block a valid employee login.
        }
    }

    private static string GetLocalIpAddress()
    {
        try
        {
            var host = Dns.GetHostEntry(Dns.GetHostName());
            return host.AddressList
                .FirstOrDefault(ip => ip.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(ip))
                ?.ToString() ?? string.Empty;
        }
        catch
        {
            return string.Empty;
        }
    }
}
