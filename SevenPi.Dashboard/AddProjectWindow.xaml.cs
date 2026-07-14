using System.Windows;
using System.Windows.Controls;
using SevenPi.Dashboard.Models;
using SevenPi.Dashboard.Services;

namespace SevenPi.Dashboard;

public partial class AddProjectWindow : Window
{
    private readonly IProjectManagementService _service;

    public AddProjectWindow(IProjectManagementService service)
    {
        InitializeComponent();
        _service = service;
        Loaded += AddProjectWindow_Loaded;
    }

    private void AddProjectWindow_Loaded(object sender, RoutedEventArgs e) => RefreshClients();

    private void RefreshClients(string? selectClientId = null)
    {
        var clients = _service.LoadClients(ShowClientsWithoutRunningJobsBox.IsChecked == true);
        ClientCombo.ItemsSource = clients;
        if (!string.IsNullOrWhiteSpace(selectClientId))
        {
            ClientCombo.SelectedValue = selectClientId;
        }
        else if (ClientCombo.Items.Count > 0)
        {
            ClientCombo.SelectedIndex = 0;
        }

        StatusText.Text = clients.Count == 0
            ? "No clients found for this filter. Use Add Client or switch the checkbox."
            : $"Loaded {clients.Count} client(s).";
    }

    private void RefreshClientProjects()
    {
        var clientId = ClientCombo.SelectedValue?.ToString() ?? string.Empty;
        ClientProjectsGrid.ItemsSource = _service.LoadClientProjects(clientId);
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var clientId = ClientCombo.SelectedValue?.ToString() ?? string.Empty;
            var hours = double.TryParse(HoursBox.Text, out var parsedHours) ? parsedHours : 0;
            _service.AddProject(new AddProjectRequest(ProjectIdBox.Text, ProjectNameBox.Text, clientId, ManagerBox.Text, hours));
            DialogResult = true;
            Close();
        }
        catch (Exception ex)
        {
            StatusText.Text = ex.Message;
        }
    }

    private void AddClient_Click(object sender, RoutedEventArgs e)
    {
        var window = new AddClientWindow(_service) { Owner = this };
        if (window.ShowDialog() == true)
        {
            ShowClientsWithoutRunningJobsBox.IsChecked = true;
            RefreshClients(window.CreatedClientId);
        }
    }

    private void ClientCombo_SelectionChanged(object sender, SelectionChangedEventArgs e) => RefreshClientProjects();
    private void ClientFilter_Changed(object sender, RoutedEventArgs e) => RefreshClients();
    private void Cancel_Click(object sender, RoutedEventArgs e) => Close();
}
