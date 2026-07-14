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

        try
        {
            using var aes = connections.CreateAesConnection();
            aes.Open();
            using var empCmd = new MySqlCommand(@"
SELECT emp_id, emp_name, COALESCE(emp_email, '') AS emp_email, COALESCE(emp_category, '') AS emp_category
FROM empdb
WHERE LOWER(emp_email) = LOWER(@key)
   OR CAST(emp_id AS CHAR) = @key
   OR emp_name = @key
LIMIT 1;", aes);
            empCmd.Parameters.AddWithValue("@key", key);

            using var reader = empCmd.ExecuteReader();
            if (!reader.Read())
            {
                return LoginResult.Fail("Email address was not found in empdb.");
            }

            var employeeId = reader["emp_id"].ToString() ?? string.Empty;
            var employeeName = reader["emp_name"].ToString() ?? key;
            var email = reader["emp_email"].ToString() ?? key;
            var category = reader["emp_category"].ToString() ?? string.Empty;
            reader.Close();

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
