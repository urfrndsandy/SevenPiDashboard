namespace SevenPi.Dashboard.Models;

public sealed record DashboardMetric(string Label, string Value, string Tone);

public sealed record ShipmentEvent(
    int EventId,
    string Project,
    string Type,
    string Element,
    string Stage,
    string DueText,
    string Status);

public sealed record WorkQueueItem(string Title, string Project, string Priority, bool IsBlocked);

public sealed record ProjectEmailItem(string Subject, string Sender, string Project, string ReceivedText, bool IsLinked);

public sealed record UserMessage(Guid Id, string Title, string Body, string Category, string CreatedText, bool IsRead);

public sealed record ProgressReportReminder(string ProjectId, string ProjectName, string DueText, DateTime ReportDate)
{
    public string ReportDateText => ReportDate.ToString("yyyy-MM-dd");
}

public sealed record DashboardSummary(
    string UserName,
    string WorkDateText,
    string LoginTimeText,
    string ProfilePhotoPath,
    IReadOnlyList<DashboardMetric> Metrics,
    IReadOnlyList<ShipmentEvent> Shipments,
    IReadOnlyList<WorkQueueItem> WorkItems,
    IReadOnlyList<ProjectEmailItem> Emails,
    IReadOnlyList<UserMessage> Messages,
    IReadOnlyList<ProgressReportReminder> ProgressReports);
