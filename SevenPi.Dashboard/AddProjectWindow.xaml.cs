using System.Windows;
using System.Windows.Controls;
using SevenPi.Dashboard.Models;
using SevenPi.Dashboard.Services;

namespace SevenPi.Dashboard;

public partial class AddProjectWindow : Window
{
    private readonly IProjectManagementService _service;
    private List<ClientProjectHistoryItem> _clientProjectHistory = new();
    private string _suggestedProjectId = string.Empty;
    private bool _loadingSuggestions;

    public AddProjectWindow(IProjectManagementService service)
    {
        InitializeComponent();
        _service = service;
        ProjectIdSuggestionPanel.Visibility = Visibility.Collapsed;
        Loaded += AddProjectWindow_Loaded;
    }

    private void AddProjectWindow_Loaded(object sender, RoutedEventArgs e)
    {
        FitToDesktopWorkArea();
        RefreshClients();
    }

    private void FitToDesktopWorkArea()
    {
        const double desiredHeight = 680;
        const double desiredWidth = 900;
        const double windowMargin = 24;
        var workArea = SystemParameters.WorkArea;
        var availableHeight = Math.Max(480, workArea.Height - windowMargin);
        var availableWidth = Math.Max(720, workArea.Width - windowMargin);

        MinHeight = Math.Min(560, availableHeight);
        MinWidth = Math.Min(780, availableWidth);
        MaxHeight = availableHeight;
        MaxWidth = availableWidth;
        Height = Math.Min(desiredHeight, availableHeight);
        Width = Math.Min(desiredWidth, availableWidth);
    }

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
        _clientProjectHistory = _service.LoadClientProjects(clientId).ToList();
        ClientProjectsGrid.ItemsSource = _clientProjectHistory;
        _suggestedProjectId = _service.SuggestNextProjectId(clientId);
        NextProjectIdText.Text = string.IsNullOrWhiteSpace(_suggestedProjectId)
            ? string.Empty
            : "Suggested next project ID: " + _suggestedProjectId;
        RefreshProjectIdSuggestions();
        RefreshProjectFolderPreview();
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var clientId = ClientCombo.SelectedValue?.ToString() ?? string.Empty;
            var clientName = (ClientCombo.SelectedItem as ProjectClientOption)?.ClientName ?? string.Empty;
            var hours = double.TryParse(HoursBox.Text, out var parsedHours) ? parsedHours : 0;
            _service.AddProject(new AddProjectRequest(ProjectIdBox.Text, ProjectNameBox.Text, clientId, clientName, ManagerBox.Text, hours, CreateProjectFolderBox.IsChecked == true));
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
    private void ProjectIdBox_TextChanged(object sender, TextChangedEventArgs e) => RefreshProjectIdSuggestions();
    private void ProjectNameBox_TextChanged(object sender, TextChangedEventArgs e) => RefreshProjectFolderPreview();
    private void CreateProjectFolderBox_Changed(object sender, RoutedEventArgs e) => RefreshProjectFolderPreview();
    private void Cancel_Click(object sender, RoutedEventArgs e) => Close();

    private void RefreshProjectIdSuggestions()
    {
        if (_loadingSuggestions)
        {
            return;
        }

        var typed = ProjectIdBox.Text.Trim();
        var suggestions = _clientProjectHistory
            .Where(item => string.IsNullOrWhiteSpace(typed) || item.ProjectId.Contains(typed, StringComparison.OrdinalIgnoreCase))
            .Take(8)
            .ToList();

        _loadingSuggestions = true;
        ProjectIdSuggestionList.ItemsSource = suggestions;
        ProjectIdSuggestionPanel.Visibility = suggestions.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        _loadingSuggestions = false;
    }

    private void ProjectIdSuggestionList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loadingSuggestions || ProjectIdSuggestionList.SelectedItem is not ClientProjectHistoryItem item)
        {
            return;
        }

        ProjectIdBox.Text = item.ProjectId;
        ProjectIdBox.CaretIndex = ProjectIdBox.Text.Length;
        ProjectIdSuggestionPanel.Visibility = Visibility.Collapsed;
        ProjectIdSuggestionList.SelectedItem = null;
    }

    private void NextProjectIdText_MouseLeftButtonDown(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_suggestedProjectId))
        {
            return;
        }

        ProjectIdBox.Text = _suggestedProjectId;
        ProjectIdBox.CaretIndex = ProjectIdBox.Text.Length;
    }

    private void RefreshProjectFolderPreview()
    {
        if (CreateProjectFolderBox.IsChecked != true)
        {
            ProjectFolderPreviewText.Text = string.Empty;
            return;
        }

        var clientName = (ClientCombo.SelectedItem as ProjectClientOption)?.ClientName ?? string.Empty;
        try
        {
            var preview = _service.PreviewProjectFolder(clientName, ProjectNameBox.Text);
            ProjectFolderPreviewText.Text = string.IsNullOrWhiteSpace(preview)
                ? "Folder path will appear after selecting a client and entering a project name."
                : preview;
        }
        catch (Exception ex)
        {
            ProjectFolderPreviewText.Text = "Could not preview folder: " + ex.Message;
        }
    }
}
