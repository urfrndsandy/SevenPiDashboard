using System.Collections.ObjectModel;
using System.Windows;
using SevenPi.Dashboard.Models;
using SevenPi.Dashboard.Services;

namespace SevenPi.Dashboard;

public partial class ProgressReportsWindow : Window
{
    private readonly IProgressReportTrackingService _service;
    private readonly AuthenticatedUser _user;
    private readonly Action _refreshDashboard;
    private readonly ObservableCollection<ProgressReportReminder> _reports;

    public ProgressReportsWindow(IProgressReportTrackingService service, AuthenticatedUser user, IEnumerable<ProgressReportReminder> reports, Action refreshDashboard)
    {
        InitializeComponent();
        _service = service;
        _user = user;
        _refreshDashboard = refreshDashboard;
        _reports = new ObservableCollection<ProgressReportReminder>(reports);
        ReportsGrid.ItemsSource = _reports;
        UpdateStatus();
    }

    private void Sent_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement element || element.Tag is not ProgressReportReminder reminder)
        {
            return;
        }

        try
        {
            _service.MarkSent(_user.EmployeeId, reminder.ProjectId, reminder.ReportDate, _user.DisplayName);
            _reports.Remove(reminder);
            _refreshDashboard();
            UpdateStatus();
        }
        catch (Exception ex)
        {
            StatusText.Text = ex.Message;
        }
    }

    private void UpdateStatus()
    {
        StatusText.Text = _reports.Count == 0 ? "No pending progress reports." : $"{_reports.Count} pending progress report(s).";
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}
