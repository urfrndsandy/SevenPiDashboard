using System.Windows;
using SevenPi.Dashboard.Services;

namespace SevenPi.Dashboard;

public partial class ReportsWindow : Window
{
    private readonly IReportsService _reportsService;

    public ReportsWindow(IReportsService reportsService)
    {
        InitializeComponent();
        _reportsService = reportsService;
        StartDatePicker.SelectedDate = DateTime.Today.AddDays(-30);
        EndDatePicker.SelectedDate = DateTime.Today;
        LoadReports();
    }

    private void Refresh_Click(object sender, RoutedEventArgs e)
    {
        LoadReports();
    }

    private void LoadReports()
    {
        var start = StartDatePicker.SelectedDate ?? DateTime.Today.AddDays(-30);
        var end = EndDatePicker.SelectedDate ?? DateTime.Today;
        DailyHoursGrid.ItemsSource = _reportsService.LoadDailyHours(end);
        ProjectHoursGrid.ItemsSource = _reportsService.LoadProjectHours(start, end);
        TeamActivityGrid.ItemsSource = _reportsService.LoadTeamActivity();
    }
}