using System.Windows;
using System.Windows.Controls;
using SevenPi.Dashboard.Models;
using SevenPi.Dashboard.Services;

namespace SevenPi.Dashboard;

public partial class WorkSelectionWindow : Window
{
    private readonly IWorkService _workService;
    private readonly AuthenticatedUser _user;
    private readonly bool _projectManagementMode;

    public CurrentWorkSession? StartedSession { get; private set; }

    public WorkSelectionWindow(IWorkService workService, AuthenticatedUser user)
    {
        InitializeComponent();
        _workService = workService;
        _user = user;
        _projectManagementMode = _workService.CanLogProjectManagement(_user.EmployeeId);
        ConfigureMode();
        LoadWork();
    }

    private void ConfigureMode()
    {
        if (!_projectManagementMode)
        {
            return;
        }

        Title = "Log Project Management";
        WindowTitleText.Text = "Choose active projects";
        WindowSubtitleText.Text = "Select one or more active projects for project-management time.";
        WorkListTitleText.Text = "Active Projects";
        TaskPanelTitleText.Text = "Project Management";
        SelectedWorkText.Text = "Select one or more projects.";
        DepartmentBox.Text = "Project Manager";
        TaskCombo.IsEnabled = false;
        TaskCombo.ItemsSource = new[] { new WorkTask("Project Manager", "Project Management", string.Empty) };
        TaskCombo.SelectedIndex = 0;
        WorkList.SelectionMode = SelectionMode.Extended;
        StartButton.Content = "Log Project Management";
    }

    private void LoadWork()
    {
        try
        {
            if (_projectManagementMode)
            {
                var projects = _workService.LoadProjectManagementProjects(_user.EmployeeId);
                WorkList.ItemsSource = projects;
                StatusText.Text = projects.Count == 0 ? "No active projects were found for your project team." : string.Empty;
                return;
            }

            var work = _workService.LoadAllottedWork(_user.EmployeeId);
            WorkList.ItemsSource = work;
            StatusText.Text = work.Count == 0 ? "No allotted work was found." : string.Empty;
        }
        catch (Exception ex)
        {
            StatusText.Text = _projectManagementMode
                ? "Could not load active projects: " + ex.Message
                : "Could not load allotted work: " + ex.Message;
        }
    }

    private void WorkList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_projectManagementMode)
        {
            var selectedProjects = WorkList.SelectedItems.Cast<ProjectManagementWorkOption>().ToList();
            SelectedWorkText.Text = selectedProjects.Count switch
            {
                0 => "Select one or more projects.",
                1 => selectedProjects[0].DisplayTitle,
                _ => selectedProjects.Count + " projects selected"
            };
            DepartmentBox.Text = "Project Manager";
            StatusText.Text = string.Empty;
            return;
        }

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
        if (_projectManagementMode)
        {
            var selectedProjects = WorkList.SelectedItems.Cast<ProjectManagementWorkOption>().ToList();
            if (selectedProjects.Count == 0)
            {
                StatusText.Text = "Select at least one active project.";
                return;
            }

            try
            {
                StartedSession = _workService.StartProjectManagement(_user, selectedProjects);
                DialogResult = true;
            }
            catch (Exception ex)
            {
                StatusText.Text = "Could not log project management: " + ex.Message;
            }

            return;
        }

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
