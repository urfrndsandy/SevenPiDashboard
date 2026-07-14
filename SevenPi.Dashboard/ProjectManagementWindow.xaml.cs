using System.Windows;
using SevenPi.Dashboard.Models;
using SevenPi.Dashboard.Services;

namespace SevenPi.Dashboard;

public partial class ProjectManagementWindow : Window
{
    private readonly IProjectManagementService _service;
    private List<ProjectManagementItem> _projects = new();

    public ProjectManagementWindow(IProjectManagementService service)
    {
        InitializeComponent();
        _service = service;
        Loaded += ProjectManagementWindow_Loaded;
    }

    private void ProjectManagementWindow_Loaded(object sender, RoutedEventArgs e) => RefreshProjects();

    private void RefreshProjects()
    {
        _projects = _service.LoadProjects(ShowClosedBox.IsChecked == true).ToList();
        ApplyFilter();
        StatusText.Text = $"Loaded {_projects.Count} project(s).";
    }

    private void ApplyFilter()
    {
        var query = SearchBox.Text.Trim();
        IEnumerable<ProjectManagementItem> filtered = _projects;
        if (!string.IsNullOrWhiteSpace(query))
        {
            filtered = filtered.Where(item =>
                item.ProjectId.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                item.ProjectName.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                item.ClientName.Contains(query, StringComparison.OrdinalIgnoreCase));
        }

        ProjectsGrid.ItemsSource = filtered.ToList();
    }

    private void AddProject_Click(object sender, RoutedEventArgs e)
    {
        var window = new AddProjectWindow(_service) { Owner = this };
        if (window.ShowDialog() == true)
        {
            RefreshProjects();
            StatusText.Text = "Project added and marked OPEN.";
        }
    }

    private void AddClient_Click(object sender, RoutedEventArgs e)
    {
        var window = new AddClientWindow(_service) { Owner = this };
        if (window.ShowDialog() == true)
        {
            StatusText.Text = "Client added.";
        }
    }

    private void CloseProject_Click(object sender, RoutedEventArgs e)
    {
        var project = SelectedProject();
        if (project == null)
        {
            return;
        }

        try
        {
            _service.CloseProject(project.ProjectId);
            RefreshProjects();
            StatusText.Text = project.ProjectName + " was closed.";
        }
        catch (Exception ex)
        {
            StatusText.Text = ex.Message;
        }
    }

    private void ActivateProject_Click(object sender, RoutedEventArgs e)
    {
        var project = SelectedProject();
        if (project == null)
        {
            return;
        }

        try
        {
            _service.ActivateProject(project.ProjectId);
            ShowClosedBox.IsChecked = true;
            RefreshProjects();
            StatusText.Text = project.ProjectName + " is active again.";
        }
        catch (Exception ex)
        {
            StatusText.Text = ex.Message;
        }
    }

    private ProjectManagementItem? SelectedProject()
    {
        if (ProjectsGrid.SelectedItem is ProjectManagementItem project)
        {
            return project;
        }

        StatusText.Text = "Select a project first.";
        return null;
    }

    private void SearchBox_TextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e) => ApplyFilter();
    private void ShowClosedBox_Changed(object sender, RoutedEventArgs e) => RefreshProjects();
    private void Refresh_Click(object sender, RoutedEventArgs e) => RefreshProjects();
    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}
