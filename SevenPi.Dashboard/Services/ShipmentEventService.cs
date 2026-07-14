using SevenPi.Dashboard.Models;
using MySql.Data.MySqlClient;

namespace SevenPi.Dashboard.Services;

public interface IShipmentEventService
{
    IReadOnlyList<ProjectMasterItem> LoadOpenProjects();
    IReadOnlyList<ChecklistOption> LoadChecklistOptions();
    int CreateShipment(CreateShipmentRequest request);
    ShipmentEventDetail? LoadShipment(int eventId);
    void UpdateShipment(UpdateShipmentRequest request);
}

public sealed class MySqlShipmentEventService(DbConnectionFactory connections) : IShipmentEventService
{
    public IReadOnlyList<ProjectMasterItem> LoadOpenProjects()
    {
        var rows = new List<ProjectMasterItem>();
        using var conn = connections.CreateAesConnection();
        conn.Open();
        using var cmd = new MySqlCommand(@"
SELECT c.client_id, c.client_name, p.proj_id, p.proj_name
FROM aes_datastore.projdb p
INNER JOIN aes_datastore.clientele c ON c.client_id = p.client_id
WHERE p.proj_status = 'OPEN'
ORDER BY c.client_name, p.proj_name;", conn);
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

    public IReadOnlyList<ChecklistOption> LoadChecklistOptions()
    {
        var rows = new List<ChecklistOption>();
        using var conn = connections.CreateAesConnection();
        conn.Open();
        using var cmd = new MySqlCommand(@"
SELECT DISTINCT type, element,
       CASE
           WHEN abm = 1 THEN 'ABM'
           WHEN ofa = 1 THEN 'OFA'
           WHEN ifc = 1 THEN 'IFC'
           ELSE ''
       END AS stage
FROM aes_datastore.checklist_master
WHERE type IS NOT NULL AND type <> '' AND element IS NOT NULL AND element <> ''
ORDER BY type, element, stage;", conn);
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            var stage = ReadString(reader, "stage");
            if (!string.IsNullOrWhiteSpace(stage))
            {
                rows.Add(new ChecklistOption(ReadString(reader, "type"), ReadString(reader, "element"), stage));
            }
        }

        return rows.Distinct().ToList();
    }

    public int CreateShipment(CreateShipmentRequest request)
    {
        using var conn = connections.CreateCalendarConnection();
        conn.Open();
        using var transaction = conn.BeginTransaction();
        try
        {
            using var cmd = new MySqlCommand(@"
INSERT INTO calendar.events
(date, project_name, createdBy, shipment, client_name, proj_id, client_id, hours, type, element, stage, role, status)
VALUES
(@date, @project_name, @createdBy, @shipment, @client_name, @proj_id, @client_id, @hours, @type, @element, @stage, @role, 0);", conn, transaction);
            cmd.Parameters.AddWithValue("@date", request.Date.ToString("yyyy-MM-dd"));
            cmd.Parameters.AddWithValue("@project_name", request.ProjectName);
            cmd.Parameters.AddWithValue("@createdBy", request.CreatedBy);
            cmd.Parameters.AddWithValue("@shipment", request.Description);
            cmd.Parameters.AddWithValue("@client_name", request.ClientName);
            cmd.Parameters.AddWithValue("@proj_id", request.ProjectId);
            cmd.Parameters.AddWithValue("@client_id", request.ClientId);
            cmd.Parameters.AddWithValue("@hours", request.Hours);
            cmd.Parameters.AddWithValue("@type", request.Type);
            cmd.Parameters.AddWithValue("@element", request.Element);
            cmd.Parameters.AddWithValue("@stage", request.Stage);
            cmd.Parameters.AddWithValue("@role", request.Role);
            cmd.ExecuteNonQuery();

            var eventId = Convert.ToInt32(cmd.LastInsertedId);
            foreach (var attachment in request.Attachments)
            {
                SaveEventAttachment(conn, transaction, eventId, attachment, request.CreatedBy);
            }

            transaction.Commit();
            return eventId;
        }
        catch
        {
            transaction.Rollback();
            throw;
        }
    }


    public ShipmentEventDetail? LoadShipment(int eventId)
    {
        using var conn = connections.CreateCalendarConnection();
        conn.Open();
        using var cmd = new MySqlCommand(@"
SELECT Id, date, project_name, shipment, client_name, proj_id, client_id, hours, type, element, stage, role
FROM calendar.events
WHERE Id = @eventId
LIMIT 1;", conn);
        cmd.Parameters.AddWithValue("@eventId", eventId);
        using var reader = cmd.ExecuteReader();
        if (!reader.Read())
        {
            return null;
        }

        var (editing, modeling, checking) = ParseHours(ReadString(reader, "hours"));
        return new ShipmentEventDetail(
            ReadInt(reader, "Id"),
            ReadDate(reader, "date"),
            ReadString(reader, "client_id"),
            ReadString(reader, "client_name"),
            ReadString(reader, "proj_id"),
            ReadString(reader, "project_name"),
            ReadString(reader, "shipment"),
            ReadString(reader, "type"),
            ReadString(reader, "element"),
            ReadString(reader, "stage"),
            ReadString(reader, "role"),
            modeling,
            editing,
            checking);
    }

    public void UpdateShipment(UpdateShipmentRequest request)
    {
        using var conn = connections.CreateCalendarConnection();
        conn.Open();
        using var cmd = new MySqlCommand(@"
UPDATE calendar.events
SET date = @date,
    project_name = @project_name,
    shipment = @shipment,
    client_name = @client_name,
    proj_id = @proj_id,
    client_id = @client_id,
    hours = @hours,
    type = @type,
    element = @element,
    stage = @stage,
    role = @role
WHERE Id = @eventId;", conn);
        cmd.Parameters.AddWithValue("@eventId", request.EventId);
        cmd.Parameters.AddWithValue("@date", request.Date.ToString("yyyy-MM-dd"));
        cmd.Parameters.AddWithValue("@project_name", request.ProjectName);
        cmd.Parameters.AddWithValue("@shipment", request.Description);
        cmd.Parameters.AddWithValue("@client_name", request.ClientName);
        cmd.Parameters.AddWithValue("@proj_id", request.ProjectId);
        cmd.Parameters.AddWithValue("@client_id", request.ClientId);
        cmd.Parameters.AddWithValue("@hours", request.Hours);
        cmd.Parameters.AddWithValue("@type", request.Type);
        cmd.Parameters.AddWithValue("@element", request.Element);
        cmd.Parameters.AddWithValue("@stage", request.Stage);
        cmd.Parameters.AddWithValue("@role", request.Role);
        cmd.ExecuteNonQuery();
    }
    private static void SaveEventAttachment(MySqlConnection conn, MySqlTransaction transaction, int eventId, ShipmentAttachmentRequest attachment, string createdBy)
    {
        using var cmd = new MySqlCommand(@"
INSERT INTO calendar.event_attachments
(event_id, attachment_type, file_name, file_path, email_file_name, created_by)
VALUES
(@event_id, @attachment_type, @file_name, @file_path, @email_file_name, @created_by);", conn, transaction);
        cmd.Parameters.AddWithValue("@event_id", eventId);
        cmd.Parameters.AddWithValue("@attachment_type", attachment.AttachmentType);
        cmd.Parameters.AddWithValue("@file_name", attachment.FileName);
        cmd.Parameters.AddWithValue("@file_path", attachment.FilePath);
        cmd.Parameters.AddWithValue("@email_file_name", string.IsNullOrWhiteSpace(attachment.EmailFileName) ? DBNull.Value : attachment.EmailFileName);
        cmd.Parameters.AddWithValue("@created_by", createdBy);
        cmd.ExecuteNonQuery();
    }

    private static string ReadString(MySqlDataReader reader, string name) => reader[name] == DBNull.Value ? string.Empty : reader[name].ToString() ?? string.Empty;
    private static int ReadInt(MySqlDataReader reader, string name) => int.TryParse(ReadString(reader, name), out var value) ? value : 0;
    private static DateTime ReadDate(MySqlDataReader reader, string name) => DateTime.TryParse(ReadString(reader, name), out var value) ? value : DateTime.Today;

    private static (double Editing, double Modeling, double Checking) ParseHours(string value)
    {
        var parts = value.Split('|');
        return (
            parts.Length > 0 && double.TryParse(parts[0], out var editing) ? editing : 0,
            parts.Length > 1 && double.TryParse(parts[1], out var modeling) ? modeling : 0,
            parts.Length > 2 && double.TryParse(parts[2], out var checking) ? checking : 0);
    }
}
