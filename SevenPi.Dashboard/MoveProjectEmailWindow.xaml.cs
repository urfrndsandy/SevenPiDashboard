using System.Windows;
using System.Windows.Controls;
using SevenPi.Dashboard.Models;
using SevenPi.Dashboard.Services;

namespace SevenPi.Dashboard;

public partial class MoveProjectEmailWindow : Window
{
    private readonly IProjectEmailService _emailService;
    private readonly ProjectEmailFile _email;
    private List<ProjectMasterItem> _projects = new();

    public MoveProjectEmailWindow(IProjectEmailService emailService, ProjectEmailFile email)
    {
        InitializeComponent();
        _emailService = emailService;
        _email = email;
        SubjectText.Text = email.Subject;
        LoadProjects();
    }

    private void LoadProjects()
    {
        try
        {
            _projects = _emailService.LoadTargetProjects().ToList();
            ClientCombo.ItemsSource = _projects.GroupBy(project => project.ClientId).Select(group => group.First()).OrderBy(project => project.ClientName).ToList();
        }
        catch (Exception ex)
        {
            StatusText.Text = "Could not load projects: " + ex.Message;
        }
    }

    private void ClientCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ClientCombo.SelectedItem is not ProjectMasterItem client)
        {
            ProjectCombo.ItemsSource = null;
            return;
        }

        ProjectCombo.ItemsSource = _projects.Where(project => project.ClientId == client.ClientId).OrderBy(project => project.ProjectName).ToList();
        ProjectCombo.SelectedIndex = -1;
    }

    private void Move_Click(object sender, RoutedEventArgs e)
    {
        if (ProjectCombo.SelectedItem is not ProjectMasterItem project)
        {
            StatusText.Text = "Select a project.";
            return;
        }

        try
        {
            _emailService.MoveEmail(_email, project);
            DialogResult = true;
        }
        catch (Exception ex)
        {
            StatusText.Text = "Could not move email: " + ex.Message;
        }
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
    }
}