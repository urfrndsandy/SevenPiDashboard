using System.IO;
using SevenPi.Dashboard.Models;
using MySql.Data.MySqlClient;

namespace SevenPi.Dashboard.Services;

public interface IProjectManagementService
{
    IReadOnlyList<ProjectClientOption> LoadClients(bool withoutRunningJobs = false);
    IReadOnlyList<ClientProjectHistoryItem> LoadClientProjects(string clientId);
    IReadOnlyList<ProjectManagementItem> LoadProjects(bool includeClosed);
    string SuggestNextClientId();
    string SuggestNextProjectId(string clientId);
    string PreviewProjectFolder(string clientName, string projectName);
    void AddClient(AddClientRequest request);
    void AddProject(AddProjectRequest request);
    void CloseProject(string projectId);
    void ActivateProject(string projectId);
}

public sealed class MySqlProjectManagementService(DbConnectionFactory connections) : IProjectManagementService
{
    private const string ProjectFolderTemplatePath = @"\\10.10.1.5\OldProjects\EMPTY FOLDER PATTEN";

    public IReadOnlyList<ProjectClientOption> LoadClients(bool withoutRunningJobs = false)
    {
        var rows = new List<ProjectClientOption>();
        using var conn = connections.CreateAesConnection();
        conn.Open();
        var sql = withoutRunningJobs
            ? @"
SELECT c.client_id, c.client_name
FROM aes_datastore.clientele c
LEFT JOIN aes_datastore.projdb p ON c.client_id = p.client_id AND p.proj_status <> 'CLOSED'
WHERE c.client_name <> 'LASER SCANNING'
  AND p.client_id IS NULL
ORDER BY c.client_name ASC;"
            : @"
SELECT DISTINCT c.client_id, c.client_name
FROM aes_datastore.clientele c
INNER JOIN aes_datastore.projdb p ON c.client_id = p.client_id
WHERE c.client_name <> 'LASER SCANNING'
  AND p.proj_status = 'OPEN'
ORDER BY c.client_name ASC;";
        using var cmd = new MySqlCommand(sql, conn);
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            rows.Add(new ProjectClientOption(ReadString(reader, "client_id"), ReadString(reader, "client_name")));
        }

        return rows;
    }

    public IReadOnlyList<ClientProjectHistoryItem> LoadClientProjects(string clientId)
    {
        var rows = new List<ClientProjectHistoryItem>();
        if (string.IsNullOrWhiteSpace(clientId))
        {
            return rows;
        }

        using var conn = connections.CreateAesConnection();
        conn.Open();
        using var cmd = new MySqlCommand(@"
SELECT proj_id, proj_name, COALESCE(proj_status, '') AS proj_status
FROM aes_datastore.projdb
WHERE client_id = @clientId
ORDER BY proj_status DESC, proj_id ASC;", conn);
        cmd.Parameters.AddWithValue("@clientId", clientId);
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            rows.Add(new ClientProjectHistoryItem(ReadString(reader, "proj_id"), ReadString(reader, "proj_name"), ReadString(reader, "proj_status")));
        }

        return rows;
    }

    public IReadOnlyList<ProjectManagementItem> LoadProjects(bool includeClosed)
    {
        var allottedProjects = LoadFutureAllottedProjectNames();
        var rows = new List<ProjectManagementItem>();
        using var conn = connections.CreateAesConnection();
        conn.Open();
        using var cmd = new MySqlCommand(@"
SELECT p.proj_id,
       p.proj_name,
       p.client_id,
       COALESCE(c.client_name, p.client_id) AS client_name,
       COALESCE(p.proj_status, '') AS proj_status
FROM aes_datastore.projdb p
LEFT JOIN aes_datastore.clientele c ON c.client_id = p.client_id
WHERE p.proj_tonnage <> '2'
  AND (@includeClosed = 1 OR p.proj_status = 'OPEN')
ORDER BY p.proj_status DESC, c.client_name ASC, p.proj_name ASC;", conn);
        cmd.Parameters.AddWithValue("@includeClosed", includeClosed ? 1 : 0);
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            var projectName = ReadString(reader, "proj_name");
            rows.Add(new ProjectManagementItem(
                ReadString(reader, "proj_id"),
                projectName,
                ReadString(reader, "client_id"),
                ReadString(reader, "client_name"),
                ReadString(reader, "proj_status"),
                allottedProjects.Contains(projectName)));
        }

        return rows;
    }

    public string SuggestNextClientId()
    {
        using var conn = connections.CreateAesConnection();
        conn.Open();
        using var cmd = new MySqlCommand(@"
SELECT MAX(CAST(SUBSTRING(client_id, 8) AS UNSIGNED))
FROM aes_datastore.clientele
WHERE client_id REGEXP '^AES_CL_[0-9]+$';", conn);
        var value = cmd.ExecuteScalar()?.ToString() ?? string.Empty;
        return int.TryParse(value, out var number) ? "AES_CL_" + (number + 1).ToString("0000") : "AES_CL_0001";
    }

    public string SuggestNextProjectId(string clientId)
    {
        var projects = LoadClientProjects(clientId);
        var prefix = projects
            .Select(item => ParseProjectId(item.ProjectId))
            .Where(item => !string.IsNullOrWhiteSpace(item.Prefix))
            .GroupBy(item => item.Prefix, StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(group => group.Count())
            .ThenBy(group => group.Key)
            .FirstOrDefault()?.Key;

        if (string.IsNullOrWhiteSpace(prefix))
        {
            return string.Empty;
        }

        var width = projects
            .Select(item => ParseProjectId(item.ProjectId))
            .Where(item => string.Equals(item.Prefix, prefix, StringComparison.OrdinalIgnoreCase))
            .Select(item => item.Width)
            .DefaultIfEmpty(3)
            .Max();
        var maxNumber = projects
            .Select(item => ParseProjectId(item.ProjectId))
            .Where(item => string.Equals(item.Prefix, prefix, StringComparison.OrdinalIgnoreCase))
            .Select(item => item.Number)
            .DefaultIfEmpty(0)
            .Max();

        return prefix + "-" + (maxNumber + 1).ToString(new string('0', Math.Max(width, 1)));
    }

    public string PreviewProjectFolder(string clientName, string projectName)
    {
        if (string.IsNullOrWhiteSpace(clientName) || string.IsNullOrWhiteSpace(projectName))
        {
            return string.Empty;
        }

        var clientPath = LoadClientFolderPath(clientName);
        if (string.IsNullOrWhiteSpace(clientPath))
        {
            return string.Empty;
        }

        return Path.Combine(clientPath, SuggestNextFolderNumber(clientPath) + "_" + SanitizeFolderName(projectName.Trim()));
    }

    public void AddClient(AddClientRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.ClientId) || string.IsNullOrWhiteSpace(request.ClientName))
        {
            throw new InvalidOperationException("Client ID and client name are required.");
        }

        using var conn = connections.CreateAesConnection();
        conn.Open();
        using var exists = new MySqlCommand("SELECT COUNT(*) FROM aes_datastore.clientele WHERE client_id = @clientId OR LOWER(client_name) = LOWER(@clientName)", conn);
        exists.Parameters.AddWithValue("@clientId", request.ClientId.Trim());
        exists.Parameters.AddWithValue("@clientName", request.ClientName.Trim());
        if (Convert.ToInt32(exists.ExecuteScalar()) > 0)
        {
            throw new InvalidOperationException("A client with this ID or name already exists.");
        }

        using var cmd = new MySqlCommand("INSERT INTO aes_datastore.clientele (client_id, client_name) VALUES (@clientId, @clientName)", conn);
        cmd.Parameters.AddWithValue("@clientId", request.ClientId.Trim());
        cmd.Parameters.AddWithValue("@clientName", request.ClientName.Trim());
        cmd.ExecuteNonQuery();
    }

    public void AddProject(AddProjectRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.ProjectId) || string.IsNullOrWhiteSpace(request.ProjectName) || string.IsNullOrWhiteSpace(request.ClientId))
        {
            throw new InvalidOperationException("Project ID, project name, and client are required.");
        }

        using var conn = connections.CreateAesConnection();
        conn.Open();
        using var exists = new MySqlCommand("SELECT COUNT(*) FROM aes_datastore.projdb WHERE proj_id = @projectId", conn);
        exists.Parameters.AddWithValue("@projectId", request.ProjectId.Trim());
        if (Convert.ToInt32(exists.ExecuteScalar()) > 0)
        {
            throw new InvalidOperationException("A project with this ID already exists.");
        }

        using var cmd = new MySqlCommand(@"
INSERT INTO aes_datastore.projdb
    (proj_id, proj_name, client_id, proj_manager, proj_tonnage, proj_stage, proj_status, proj_hours, proj_start_date)
VALUES
    (@projectId, @projectName, @clientId, @manager, 1, 'Approval', 'OPEN', @hours, @startDate);", conn);
        cmd.Parameters.AddWithValue("@projectId", request.ProjectId.Trim());
        cmd.Parameters.AddWithValue("@projectName", request.ProjectName.Trim());
        cmd.Parameters.AddWithValue("@clientId", request.ClientId.Trim());
        cmd.Parameters.AddWithValue("@manager", string.IsNullOrWhiteSpace(request.Manager) ? "Asif" : request.Manager.Trim());
        cmd.Parameters.AddWithValue("@hours", request.EstimatedHours);
        cmd.Parameters.AddWithValue("@startDate", DateTime.Today.ToString("yyyy-MM-dd"));
        cmd.ExecuteNonQuery();

        if (request.CreateProjectFolder)
        {
            CreateProjectFolder(request.ClientName, request.ProjectName);
        }
    }

    public void CloseProject(string projectId)
    {
        if (string.IsNullOrWhiteSpace(projectId))
        {
            throw new InvalidOperationException("Select a project to close.");
        }

        var project = LoadProjects(true).FirstOrDefault(item => string.Equals(item.ProjectId, projectId, StringComparison.OrdinalIgnoreCase));
        if (project?.HasFutureWork == true)
        {
            throw new InvalidOperationException("This project still has future allotted work, so it cannot be closed yet.");
        }

        UpdateProjectStatus(projectId, "CLOSED");
    }

    public void ActivateProject(string projectId)
    {
        if (string.IsNullOrWhiteSpace(projectId))
        {
            throw new InvalidOperationException("Select a project to activate.");
        }

        UpdateProjectStatus(projectId, "OPEN");
    }

    private HashSet<string> LoadFutureAllottedProjectNames()
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using var conn = connections.CreateCalendarConnection();
        conn.Open();
        using var cmd = new MySqlCommand("SELECT DISTINCT project_name FROM calendar.allotedworks WHERE date > CURDATE()", conn);
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            names.Add(reader[0].ToString() ?? string.Empty);
        }

        return names;
    }

    private void UpdateProjectStatus(string projectId, string status)
    {
        using var conn = connections.CreateAesConnection();
        conn.Open();
        using var cmd = new MySqlCommand("UPDATE aes_datastore.projdb SET proj_status = @status WHERE proj_id = @projectId", conn);
        cmd.Parameters.AddWithValue("@status", status);
        cmd.Parameters.AddWithValue("@projectId", projectId.Trim());
        var affected = cmd.ExecuteNonQuery();
        if (affected == 0)
        {
            throw new InvalidOperationException("Project was not found.");
        }
    }

    private void CreateProjectFolder(string clientName, string projectName)
    {
        var projectFolder = PreviewProjectFolder(clientName, projectName);
        if (string.IsNullOrWhiteSpace(projectFolder))
        {
            throw new InvalidOperationException("Project folder path could not be resolved for this client.");
        }

        Directory.CreateDirectory(projectFolder);
        if (!Directory.Exists(ProjectFolderTemplatePath))
        {
            return;
        }

        foreach (var dirPath in Directory.GetDirectories(ProjectFolderTemplatePath, "*", SearchOption.AllDirectories))
        {
            Directory.CreateDirectory(dirPath.Replace(ProjectFolderTemplatePath, projectFolder));
        }

        foreach (var sourcePath in Directory.GetFiles(ProjectFolderTemplatePath, "*.*", SearchOption.AllDirectories))
        {
            File.Copy(sourcePath, sourcePath.Replace(ProjectFolderTemplatePath, projectFolder), overwrite: true);
        }
    }

    private string LoadClientFolderPath(string clientName)
    {
        using var conn = connections.CreateAesConnection();
        conn.Open();
        using var cmd = new MySqlCommand("SELECT PROJECT_FOLDER FROM aes_datastore.clientpath WHERE CLIENT = @clientName LIMIT 1", conn);
        cmd.Parameters.AddWithValue("@clientName", clientName.Trim());
        return cmd.ExecuteScalar()?.ToString() ?? string.Empty;
    }

    private static string SuggestNextFolderNumber(string clientPath)
    {
        if (!Directory.Exists(clientPath))
        {
            return "000";
        }

        var maxNumber = Directory.GetDirectories(clientPath, "*", SearchOption.TopDirectoryOnly)
            .Select(Path.GetFileName)
            .Where(name => !string.IsNullOrWhiteSpace(name) && name!.StartsWith("0", StringComparison.Ordinal) && name.Contains('_'))
            .Select(name => int.TryParse(name!.Split('_').FirstOrDefault(), out var number) ? number : -1)
            .Where(number => number >= 0)
            .DefaultIfEmpty(-1)
            .Max();

        return (maxNumber + 1).ToString("000");
    }

    private static string SanitizeFolderName(string value)
    {
        foreach (var invalid in Path.GetInvalidFileNameChars())
        {
            value = value.Replace(invalid, '_');
        }

        return value.Trim();
    }

    private static ProjectIdParts ParseProjectId(string projectId)
    {
        var trimmed = projectId.Trim();
        var dashIndex = trimmed.LastIndexOf('-');
        if (dashIndex <= 0 || dashIndex == trimmed.Length - 1)
        {
            return new ProjectIdParts(string.Empty, 0, 3);
        }

        var prefix = trimmed[..dashIndex];
        var suffix = trimmed[(dashIndex + 1)..];
        return int.TryParse(suffix, out var number)
            ? new ProjectIdParts(prefix, number, suffix.Length)
            : new ProjectIdParts(string.Empty, 0, 3);
    }

    private static string ReadString(MySqlDataReader reader, string name) => reader[name] == DBNull.Value ? string.Empty : reader[name].ToString() ?? string.Empty;

    private sealed record ProjectIdParts(string Prefix, int Number, int Width);
}

