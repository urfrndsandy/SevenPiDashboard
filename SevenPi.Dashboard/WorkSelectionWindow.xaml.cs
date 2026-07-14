using System.Windows;
using System.Windows.Controls;
using SevenPi.Dashboard.Models;
using SevenPi.Dashboard.Services;

namespace SevenPi.Dashboard;

public partial class WorkSelectionWindow : Window
{
    private readonly IWorkService _workService;
    private readonly AuthenticatedUser _user;

    public CurrentWorkSession? StartedSession { get; private set; }

    public WorkSelectionWindow(IWorkService workService, AuthenticatedUser user)
    {
        InitializeComponent();
        _workService = workService;
        _user = user;
        LoadWork();
    }

    private void LoadWork()
    {
        try
        {
            WorkList.ItemsSource = _workService.LoadAllottedWork(_user.EmployeeId);
        }
        catch (Exception ex)
        {
            StatusText.Text = "Could not load allotted work: " + ex.Message;
        }
    }

    private void WorkList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (WorkList.SelectedItem is not WorkOption work)
        {
            return;
        }

        SelectedWorkText.Text = work.DisplayTitle;
        DepartmentBox.Text = work.Department;
        try
        {
            TaskCombo.ItemsSource = _workService.LoadTasks(work.Department);
            TaskCombo.SelectedIndex = TaskCombo.Items.Count > 0 ? 0 : -1;
            StatusText.Text = TaskCombo.Items.Count == 0 ? "No tasklist activities found for " + work.Department + "." : string.Empty;
        }
        catch (Exception ex)
        {
            StatusText.Text = "Could not load tasks: " + ex.Message;
        }
    }

    private void Start_Click(object sender, RoutedEventArgs e)
    {
        if (WorkList.SelectedItem is not WorkOption work || TaskCombo.SelectedItem is not WorkTask task)
        {
            StatusText.Text = "Select an allotted work item and activity.";
            return;
        }

        try
        {
            StartedSession = _workService.StartWork(_user, work, task);
            DialogResult = true;
        }
        catch (Exception ex)
        {
            StatusText.Text = "Could not start work: " + ex.Message;
        }
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
    }
}
