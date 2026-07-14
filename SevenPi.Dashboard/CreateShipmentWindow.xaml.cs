using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using SevenPi.Dashboard.Models;
using SevenPi.Dashboard.Services;
using Microsoft.Win32;

namespace SevenPi.Dashboard;

public partial class CreateShipmentWindow : Window
{
    private readonly IShipmentEventService _shipmentEventService;
    private readonly AuthenticatedUser _user;
    private readonly DatabaseSettings _settings = new();
    private readonly ObservableCollection<AttachmentChoice> _projectEmails = new();
    private readonly ObservableCollection<AttachmentChoice> _additionalFiles = new();
    private List<ProjectMasterItem> _projects = new();
    private List<ChecklistOption> _checklist = new();

    public int? CreatedEventId { get; private set; }

    public CreateShipmentWindow(IShipmentEventService shipmentEventService, AuthenticatedUser user, DateTime date)
    {
        InitializeComponent();
        _shipmentEventService = shipmentEventService;
        _user = user;
        DatePicker.SelectedDate = date;
        RoleCombo.SelectedIndex = 0;
        ProjectEmailsList.ItemsSource = _projectEmails;
        AdditionalFilesList.ItemsSource = _additionalFiles;
        LoadData();
    }

    private void LoadData()
    {
        try
        {
            _projects = _shipmentEventService.LoadOpenProjects().ToList();
            _checklist = _shipmentEventService.LoadChecklistOptions().ToList();
            ClientCombo.ItemsSource = _projects
                .GroupBy(p => p.ClientId)
                .Select(g => g.First())
                .OrderBy(p => p.ClientName)
                .ToList();
            TypeCombo.ItemsSource = _checklist.Select(c => c.Type).Distinct().OrderBy(x => x).ToList();
        }
        catch (Exception ex)
        {
            StatusText.Text = "Could not load create-shipment data: " + ex.Message;
        }
    }

    private void ClientCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ClientCombo.SelectedItem is not ProjectMasterItem client)
        {
            return;
        }

        ProjectCombo.ItemsSource = _projects
            .Where(p => p.ClientId == client.ClientId)
            .OrderBy(p => p.ProjectName)
            .ToList();
        ProjectCombo.SelectedIndex = -1;
        _projectEmails.Clear();
    }

    private void ProjectCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ProjectCombo.SelectedItem is ProjectMasterItem project)
        {
            LoadProjectEmails(project.ProjectId);
        }
        else
        {
            _projectEmails.Clear();
        }
    }

    private void TypeCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        var type = TypeCombo.SelectedItem?.ToString() ?? string.Empty;
        ElementCombo.ItemsSource = _checklist
            .Where(c => c.Type == type)
            .Select(c => c.Element)
            .Distinct()
            .OrderBy(x => x)
            .ToList();
        ElementCombo.SelectedIndex = -1;
        StageCombo.ItemsSource = null;
    }

    private void ElementCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        var type = TypeCombo.SelectedItem?.ToString() ?? string.Empty;
        var element = ElementCombo.SelectedItem?.ToString() ?? string.Empty;
        StageCombo.ItemsSource = _checklist
            .Where(c => c.Type == type && c.Element == element)
            .Select(c => c.Stage)
            .Distinct()
            .OrderBy(x => x)
            .ToList();
        StageCombo.SelectedIndex = -1;
    }

    private void LoadProjectEmails(string projectId)
    {
        _projectEmails.Clear();
        StatusText.Text = string.Empty;

        var folder = Path.Combine(_settings.EmailStorageRoot, projectId);
        if (!Directory.Exists(folder))
        {
            StatusText.Text = "No project email folder found for " + projectId + ".";
            return;
        }

        try
        {
            foreach (var file in Directory.GetFiles(folder, "*.eml", SearchOption.TopDirectoryOnly)
                         .Select(path => new FileInfo(path))
                         .OrderByDescending(file => file.CreationTime))
            {
                _projectEmails.Add(new AttachmentChoice(
                    EmailSubjectReader.GetSubject(file.FullName),
                    file.FullName,
                    file.CreationTime,
                    false));
            }
        }
        catch (Exception ex)
        {
            StatusText.Text = "Could not load project emails: " + ex.Message;
        }
    }

    private void AddFiles_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Select Files",
            Multiselect = true,
            CheckFileExists = true
        };

        if (dialog.ShowDialog(this) != true)
        {
            return;
        }

        foreach (var path in dialog.FileNames)
        {
            AddAdditionalFile(path);
        }
    }

    private void AddAdditionalFile(string path)
    {
        if (_additionalFiles.Any(item => string.Equals(item.FilePath, path, StringComparison.OrdinalIgnoreCase)))
        {
            return;
        }

        var file = new FileInfo(path);
        _additionalFiles.Add(new AttachmentChoice(file.Name, file.FullName, DateTime.Now, true));
    }

    private void RemoveSelectedEmails_Click(object sender, RoutedEventArgs e)
    {
        foreach (var item in ProjectEmailsList.SelectedItems.Cast<AttachmentChoice>().ToList())
        {
            _projectEmails.Remove(item);
        }
    }

    private void RemoveSelectedAdditionalFiles_Click(object sender, RoutedEventArgs e)
    {
        foreach (var item in AdditionalFilesList.SelectedItems.Cast<AttachmentChoice>().ToList())
        {
            _additionalFiles.Remove(item);
        }
    }

    private void OpenSelectedEmail_Click(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (ProjectEmailsList.SelectedItem is AttachmentChoice email)
        {
            EmailViewerWindow.Show(this, email.FilePath);
        }
    }

    private void OpenSelectedAdditionalFile_Click(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (AdditionalFilesList.SelectedItem is AttachmentChoice file)
        {
            OpenFile(file.FilePath);
        }
    }

    private void Create_Click(object sender, RoutedEventArgs e)
    {
        StatusText.Text = string.Empty;
        if (ClientCombo.SelectedItem is not ProjectMasterItem client || ProjectCombo.SelectedItem is not ProjectMasterItem project)
        {
            StatusText.Text = "Select client and project.";
            return;
        }

        if (DatePicker.SelectedDate == null || string.IsNullOrWhiteSpace(DescriptionBox.Text))
        {
            StatusText.Text = "Select date and enter shipment description.";
            return;
        }

        var type = TypeCombo.SelectedItem?.ToString() ?? string.Empty;
        var element = ElementCombo.SelectedItem?.ToString() ?? string.Empty;
        var stage = StageCombo.SelectedItem?.ToString() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(type) || string.IsNullOrWhiteSpace(element) || string.IsNullOrWhiteSpace(stage))
        {
            StatusText.Text = "Select Type, Element and Stage.";
            return;
        }

        var modelHours = ReadHours(ModelingHoursBox.Text);
        var editHours = ReadHours(EditingHoursBox.Text);
        var checkHours = ReadHours(CheckingHoursBox.Text);
        if (modelHours + editHours + checkHours <= 0)
        {
            StatusText.Text = "Enter at least one hour value.";
            return;
        }

        var role = (RoleCombo.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? string.Empty;
        var attachments = BuildAttachmentRequests();
        try
        {
            CreatedEventId = _shipmentEventService.CreateShipment(new CreateShipmentRequest(
                DatePicker.SelectedDate.Value,
                client.ClientId,
                client.ClientName,
                project.ProjectId,
                project.ProjectName,
                DescriptionBox.Text.Trim(),
                type,
                element,
                stage,
                role,
                modelHours,
                editHours,
                checkHours,
                _user.DisplayName + " (on Desktop)",
                attachments));
            DialogResult = true;
        }
        catch (Exception ex)
        {
            StatusText.Text = "Could not create shipment: " + ex.Message;
        }
    }

    private IReadOnlyList<ShipmentAttachmentRequest> BuildAttachmentRequests()
    {
        var rows = new List<ShipmentAttachmentRequest>();
        rows.AddRange(_projectEmails
            .Where(item => item.IsSelected)
            .Select(item => new ShipmentAttachmentRequest("EMAIL", Path.GetFileName(item.FilePath), item.FilePath, Path.GetFileName(item.FilePath))));
        rows.AddRange(_additionalFiles
            .Select(item => new ShipmentAttachmentRequest("FILE", Path.GetFileName(item.FilePath), item.FilePath, null)));
        return rows;
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
    }

    private void OpenFile(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
            }
        }
        catch (Exception ex)
        {
            StatusText.Text = "Could not open file: " + ex.Message;
        }
    }

    private static double ReadHours(string value) => double.TryParse(value, out var hours) ? hours : 0;

    private sealed class AttachmentChoice : INotifyPropertyChanged
    {
        private bool _isSelected;

        public AttachmentChoice(string fileName, string filePath, DateTime date, bool isSelected)
        {
            FileName = fileName;
            FilePath = filePath;
            DateText = date.ToString("dd MMM yyyy");
            _isSelected = isSelected;
        }

        public string FileName { get; }
        public string FilePath { get; }
        public string DateText { get; }

        public bool IsSelected
        {
            get => _isSelected;
            set
            {
                if (_isSelected == value)
                {
                    return;
                }

                _isSelected = value;
                OnPropertyChanged();
            }
        }

        public event PropertyChangedEventHandler? PropertyChanged;

        private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        }
    }
}
