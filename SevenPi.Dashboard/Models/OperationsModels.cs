namespace SevenPi.Dashboard.Models;

public sealed record WorkOption(
    int EventId,
    string Project,
    string Shipment,
    string Type,
    string Element,
    string Stage,
    string Role,
    string Department,
    DateTime DueDate,
    string Status,
    string ClientId,
    string ProjectId)
{
    public string DueText => DueDate.ToString("dd MMM yyyy");
    public string DisplayTitle => string.IsNullOrWhiteSpace(Shipment) ? Project : Project + " - " + Shipment;
    public string Metadata => string.Join("  |  ", new[] { Type, Element, Stage, Role }.Where(value => !string.IsNullOrWhiteSpace(value)));
}

public sealed record ProjectManagementWorkOption(string ProjectId, string ProjectName, string ClientId, string ClientName)
{
    public string DisplayTitle => string.IsNullOrWhiteSpace(ProjectName) ? ProjectId : ProjectName;
    public string Metadata => string.Join("  |  ", new[] { ClientName, ProjectId }.Where(value => !string.IsNullOrWhiteSpace(value)));
    public string Status => "OPEN";
    public string DueText => "Active";
}

public sealed record WorkTask(string Department, string Activity, string ActivityId)
{
    public string Display => Activity;
}

public sealed record CurrentWorkProject(string PrimaryKey, double ExistingHours);

public sealed record CurrentWorkSession(string PrimaryKey, string Project, string Activity, double ExistingHours, bool CreatedNewRow)
{
    public IReadOnlyList<CurrentWorkProject> Projects { get; init; } = Array.Empty<CurrentWorkProject>();
}

public sealed record ProjectEmailFolder(string ProjectId, string ProjectName, string FolderPath, int EmailCount)
{
    public string DisplayName => ProjectName + " (" + EmailCount + ")";
}

public sealed record ProjectEmailFile(string ProjectName, string Subject, string FilePath, DateTime ReceivedAt)
{
    public string ReceivedText => ReceivedAt.ToString("dd MMM yyyy HH:mm");
}


public sealed record ProjectEmailRule(string ConditionName, string MatchValue, string ProjectId, string ProjectName)
{
    public string DisplayTarget => string.IsNullOrWhiteSpace(ProjectName) ? ProjectId : ProjectName;
}

public sealed record AssignableUser(int EmployeeId, string EmployeeName)
{
    public string NormalizedName => NormalizeName(EmployeeName);
    public static string NormalizeName(string value) => string.IsNullOrWhiteSpace(value) ? string.Empty : value.ToLowerInvariant().Replace(" ", string.Empty).Trim();
}

public sealed record ShipmentAssignmentSummary(string Role, IReadOnlyList<AssignableUser> Users);

public sealed record ShipmentAssignmentRequest(
    int EventId,
    string Role,
    string ProjectName,
    DateTime Date,
    string ShipmentDescription,
    IReadOnlyList<AssignableUser> Users);
public sealed record CalendarShipment(
    int EventId,
    string Project,
    string Shipment,
    string Type,
    string Element,
    string Stage,
    DateTime DueDate,
    string Status,
    string TeamKey,
    string TeamName,
    string TeamMembers,
    string Hours)
{
    public string DueText => DueDate.ToString("dd MMM yyyy");
    public string DisplayTitle => string.IsNullOrWhiteSpace(Project) ? Shipment : Project;
    public string Metadata => string.Join("  |  ", new[] { Shipment, Type, Element, Stage, TeamName }.Where(value => !string.IsNullOrWhiteSpace(value)));
}

public sealed record ProjectMasterItem(string ClientId, string ClientName, string ProjectId, string ProjectName);

public sealed record ChecklistOption(string Type, string Element, string Stage);

public sealed record ShipmentAttachmentRequest(string AttachmentType, string FileName, string FilePath, string? EmailFileName);
public sealed record ShipmentEventDetail(
    int EventId,
    DateTime Date,
    string ClientId,
    string ClientName,
    string ProjectId,
    string ProjectName,
    string Description,
    string Type,
    string Element,
    string Stage,
    string Role,
    double ModelingHours,
    double EditingHours,
    double CheckingHours);

public sealed record UpdateShipmentRequest(
    int EventId,
    DateTime Date,
    string ClientId,
    string ClientName,
    string ProjectId,
    string ProjectName,
    string Description,
    string Type,
    string Element,
    string Stage,
    string Role,
    double ModelingHours,
    double EditingHours,
    double CheckingHours)
{
    public string Hours => $"{EditingHours}|{ModelingHours}|{CheckingHours}";
}

public sealed record CreateShipmentRequest(
    DateTime Date,
    string ClientId,
    string ClientName,
    string ProjectId,
    string ProjectName,
    string Description,
    string Type,
    string Element,
    string Stage,
    string Role,
    double ModelingHours,
    double EditingHours,
    double CheckingHours,
    string CreatedBy,
    IReadOnlyList<ShipmentAttachmentRequest> Attachments)
{
    public string Hours => $"{EditingHours}|{ModelingHours}|{CheckingHours}";
}

public sealed record EndOfDayTaskItem(int EventId, string Project, string Shipment, DateTime DueDate, string Status)
{
    public string DueText => DueDate.ToString("dd MMM yyyy");
    public string DisplayTitle => string.IsNullOrWhiteSpace(Shipment) ? Project : Project + " - " + Shipment;
}

public sealed record DailyHoursReportItem(string EmployeeId, string EmployeeName, double Hours, string LiveStatus);

public sealed record ProjectHoursReportItem(string ProjectId, string ProjectName, double Hours);

public sealed record TeamActivityReportItem(string EmployeeId, string EmployeeName, string Role, string TeamPosition, string MachineIp, string LoginStatus);
public sealed record ProjectClientOption(string ClientId, string ClientName)
{
    public string DisplayName => string.IsNullOrWhiteSpace(ClientId) ? ClientName : ClientName + " (" + ClientId + ")";
}

public sealed record ProjectManagementItem(string ProjectId, string ProjectName, string ClientId, string ClientName, string Status, bool HasFutureWork)
{
    public string AllocationStatus => HasFutureWork ? "Allotted" : "Not allotted";
    public string StatusText => string.IsNullOrWhiteSpace(Status) ? "UNKNOWN" : Status;
}

public sealed record AddProjectRequest(string ProjectId, string ProjectName, string ClientId, string ClientName, string Manager, double EstimatedHours, bool CreateProjectFolder);
public sealed record ClientProjectHistoryItem(string ProjectId, string ProjectName, string Status)
{
    public string DisplayName => string.IsNullOrWhiteSpace(ProjectName) ? ProjectId : ProjectId + " - " + ProjectName;
}

public sealed record AddClientRequest(string ClientId, string ClientName);

