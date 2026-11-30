using MySql.Data.MySqlClient;
using SevenPi.ChatService.Models;

namespace SevenPi.ChatService.Services;

public sealed class EmployeeDirectoryService(ChatConfiguration configuration, ChatPresenceRegistry presence)
{
    public async Task<EmployeeRecord?> AuthenticateAsync(string userName, string password, CancellationToken cancellationToken)
    {
        var key = userName.Trim();
        if (key.Length == 0 || password.Length == 0)
        {
            return null;
        }

        await using var connection = new MySqlConnection(configuration.LoadEmployeeConnectionString());
        await connection.OpenAsync(cancellationToken);
        // Email, employee id and employee name are all accepted, but only active (emp_status = 'Y')
        // employees can sign in. Several rows can share a name, so every candidate is checked.
        await using var command = new MySqlCommand(@"
SELECT emp_id, COALESCE(emp_name, '') AS emp_name, COALESCE(emp_email, '') AS emp_email,
       COALESCE(emp_password, '') AS emp_password
FROM empdb
WHERE UPPER(TRIM(COALESCE(emp_status, ''))) = 'Y'
  AND (LOWER(emp_email) = LOWER(@key)
       OR CAST(emp_id AS CHAR) = @key
       OR emp_name = @key)
ORDER BY LOWER(emp_email) = LOWER(@key) DESC,
         CAST(emp_id AS CHAR) = @key DESC
LIMIT 20;", connection);
        command.Parameters.AddWithValue("@key", key);

        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            var storedPassword = reader["emp_password"].ToString() ?? string.Empty;
            if (storedPassword.Length > 0 && string.Equals(password.Trim(), storedPassword.Trim(), StringComparison.Ordinal))
            {
                return new EmployeeRecord(
                    reader["emp_id"].ToString() ?? string.Empty,
                    reader["emp_name"].ToString() ?? string.Empty,
                    reader["emp_email"].ToString() ?? string.Empty);
            }
        }

        return null;
    }

    public async Task<IReadOnlyList<EmployeeRecord>> SearchAsync(string query, string currentEmployeeId, CancellationToken cancellationToken)
    {
        await using var connection = new MySqlConnection(configuration.LoadEmployeeConnectionString());
        await connection.OpenAsync(cancellationToken);
        await using var command = new MySqlCommand(@"
SELECT emp_id, COALESCE(emp_name, '') AS emp_name, COALESCE(emp_email, '') AS emp_email
FROM empdb
WHERE emp_id <> @currentEmployeeId
  AND emp_status = 'Y'
  AND (@query = '' OR emp_name LIKE @pattern OR emp_email LIKE @pattern OR CAST(emp_id AS CHAR) LIKE @pattern)
ORDER BY emp_name
LIMIT 200;", connection);
        command.Parameters.AddWithValue("@currentEmployeeId", currentEmployeeId);
        command.Parameters.AddWithValue("@query", query.Trim());
        command.Parameters.AddWithValue("@pattern", "%" + query.Trim() + "%");

        var employees = new List<EmployeeRecord>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            employees.Add(new EmployeeRecord(
                reader["emp_id"].ToString() ?? string.Empty,
                reader["emp_name"].ToString() ?? string.Empty,
                reader["emp_email"].ToString() ?? string.Empty));
        }

        return employees;
    }

    public async Task<IReadOnlyList<EmployeeRecord>> LoadByIdsAsync(IEnumerable<string> employeeIds, CancellationToken cancellationToken)
    {
        var ids = employeeIds.Where(id => !string.IsNullOrWhiteSpace(id)).Distinct(StringComparer.Ordinal).ToArray();
        if (ids.Length == 0)
        {
            return Array.Empty<EmployeeRecord>();
        }

        await using var connection = new MySqlConnection(configuration.LoadEmployeeConnectionString());
        await connection.OpenAsync(cancellationToken);
        var parameterNames = ids.Select((_, index) => "@id" + index).ToArray();
        await using var command = new MySqlCommand($@"
SELECT emp_id, COALESCE(emp_name, '') AS emp_name, COALESCE(emp_email, '') AS emp_email
FROM empdb
WHERE emp_status = 'Y'
  AND CAST(emp_id AS CHAR) IN ({string.Join(",", parameterNames)});", connection);
        for (var index = 0; index < ids.Length; index++)
        {
            command.Parameters.AddWithValue(parameterNames[index], ids[index]);
        }

        var employees = new List<EmployeeRecord>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            employees.Add(new EmployeeRecord(
                reader["emp_id"].ToString() ?? string.Empty,
                reader["emp_name"].ToString() ?? string.Empty,
                reader["emp_email"].ToString() ?? string.Empty));
        }

        return employees;
    }

    public ChatUserDto ToDto(EmployeeRecord employee) => new(
        employee.EmployeeId,
        employee.DisplayName,
        employee.EmailAddress,
        presence.IsOnline(employee.EmployeeId));
}
