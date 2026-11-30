using SevenPi.Dashboard.Models;

namespace SevenPi.Dashboard.Services;

public interface IDashboardSummaryService
{
    DashboardSummary BuildFor(string userName);
    DashboardSummary BuildFor(AuthenticatedUser user);
}

public sealed class DemoDashboardSummaryService : IDashboardSummaryService
{
    public DashboardSummary BuildFor(AuthenticatedUser user) => BuildFor(user.DisplayName);

    public DashboardSummary BuildFor(string userName)
    {
        var now = DateTime.Now;
        var name = string.IsNullOrWhiteSpace(userName) ? "Team Member" : userName.Trim();

        var shipments = new List<ShipmentEvent>
        {
            new(10482, "Aster Towers", "Shop Drawing", "Level 12", "Checking", now.AddHours(2).ToString("dd MMM HH:mm"), "Due today"),
            new(10491, "Northline Mall", "Revision", "Facade", "Client comments", now.AddHours(6).ToString("dd MMM HH:mm"), "Waiting"),
            new(10503, "Creek Residence", "As-built", "Podium", "Drafting", now.AddDays(1).ToString("dd MMM HH:mm"), "Scheduled")
        };

        var workItems = new List<WorkQueueItem>
        {
            new("Validate shipment attachment list", "Aster Towers", "High", false),
            new("Reply to consultant clarification", "Northline Mall", "Medium", false),
            new("Confirm stage mapping", "Creek Residence", "Medium", true)
        };

        var emails = new List<ProjectEmailItem>
        {
            new("Re: Level 12 drawing comments", "client@example.com", "Aster Towers", "35 min ago", true),
            new("Facade scope update", "pm@example.com", "Northline Mall", "2 hr ago", false),
            new("Podium package reference files", "consultant@example.com", "Creek Residence", "5 hr ago", false)
        };

        var progressReports = new List<ProgressReportReminder>();

        var messages = new List<UserMessage>
        {
            new(Guid.NewGuid(), "Shipment due soon", "Aster Towers needs checking before end of shift.", "Shipment", "12 min ago", false),
            new(Guid.NewGuid(), "Work item blocked", "Creek Residence needs stage confirmation.", "Work", "42 min ago", false),
            new(Guid.NewGuid(), "New project email", "Northline Mall received a facade scope update.", "Email", "2 hr ago", true)
        };

        var metrics = new List<DashboardMetric>
        {
            new("Assigned shipments", shipments.Count.ToString(), "Blue"),
            new("Pending tasks", workItems.Count(item => !item.IsBlocked).ToString(), "Green"),
            new("Progress reports", progressReports.Count.ToString(), "Amber"),
            new("Unread messages", messages.Count(item => !item.IsRead).ToString(), "Red")
        };

        return new DashboardSummary(
            name,
            now.ToString("dddd, dd MMM yyyy"),
            now.AddMinutes(-18).ToString("HH:mm"),
            string.Empty,
            metrics,
            shipments,
            workItems,
            emails,
            messages,
            progressReports);
    }
}
