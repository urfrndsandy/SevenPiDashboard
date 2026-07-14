using System.Windows;
using System.Windows.Controls;
using SevenPi.Dashboard.Models;
using SevenPi.Dashboard.Services;

namespace SevenPi.Dashboard;

public partial class EditShipmentWindow : Window
{
    private readonly IShipmentEventService _shipmentEventService;
    private readonly int _eventId;
    private ShipmentEventDetail? _shipment;
    private List<ProjectMasterItem> _projects = new();
    private List<ChecklistOption> _checklist = new();
    private bool _loading;

    public EditShipmentWindow(IShipmentEventService shipmentEventService, int eventId)
    {
        InitializeComponent();
        _shipmentEventService = shipmentEventService;
        _eventId = eventId;
        LoadData();
    }

    private void LoadData()
    {
        try
        {
            _loading = true;
            _shipment = _shipmentEventService.LoadShipment(_eventId);
            if (_shipment == null)
            {
                StatusText.Text = "Shipment was not found.";
                return;
            }

            _projects = _shipmentEventService.LoadOpenProjects().ToList();
            EnsureCurrentProjectIsAvailable(_shipment);
            _checklist = _shipmentEventService.LoadChecklistOptions().ToList();

            TitleText.Text = _shipment.ProjectName;
            DatePicker.SelectedDate = _shipment.Date;
            DescriptionBox.Text = _shipment.Description;
            ModelingHoursBox.Text = _shipment.ModelingHours.ToString("0.##");
            EditingHoursBox.Text = _shipment.EditingHours.ToString("0.##");
            CheckingHoursBox.Text = _shipment.CheckingHours.ToString("0.##");

            ClientCombo.ItemsSource = _projects.GroupBy(p => p.ClientId).Select(g => g.First()).OrderBy(p => p.ClientName).ToList();
            TypeCombo.ItemsSource = _checklist.Select(c => c.Type).Distinct().OrderBy(x => x).ToList();
            SelectComboValue(TypeCombo, _shipment.Type);
            PopulateElements(_shipment.Type);
            SelectComboValue(ElementCombo, _shipment.Element);
            PopulateStages(_shipment.Type, _shipment.Element);
            SelectComboValue(StageCombo, _shipment.Stage);
            SelectRole(_shipment.Role);
            SelectClientAndProject(_shipment.ClientId, _shipment.ProjectId);
        }
        catch (Exception ex)
        {
            StatusText.Text = "Could not load shipment: " + ex.Message;
        }
        finally
        {
            _loading = false;
        }
    }

    private void EnsureCurrentProjectIsAvailable(ShipmentEventDetail shipment)
    {
        if (_projects.Any(p => p.ProjectId == shipment.ProjectId))
        {
            return;
        }

        _projects.Add(new ProjectMasterItem(shipment.ClientId, shipment.ClientName, shipment.ProjectId, shipment.ProjectName));
    }

    private void SelectClientAndProject(string clientId, string projectId)
    {
        ClientCombo.SelectedItem = ClientCombo.Items.Cast<ProjectMasterItem>().FirstOrDefault(p => p.ClientId == clientId);
        ProjectCombo.ItemsSource = _projects.Where(p => p.ClientId == clientId).OrderBy(p => p.ProjectName).ToList();
        ProjectCombo.SelectedItem = ProjectCombo.Items.Cast<ProjectMasterItem>().FirstOrDefault(p => p.ProjectId == projectId);
    }

    private void ClientCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || ClientCombo.SelectedItem is not ProjectMasterItem client)
        {
            return;
        }

        ProjectCombo.ItemsSource = _projects.Where(p => p.ClientId == client.ClientId).OrderBy(p => p.ProjectName).ToList();
        ProjectCombo.SelectedIndex = -1;
    }

    private void TypeCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading)
        {
            return;
        }

        var type = TypeCombo.SelectedItem?.ToString() ?? string.Empty;
        PopulateElements(type);
        ElementCombo.SelectedIndex = -1;
        StageCombo.ItemsSource = null;
    }

    private void ElementCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading)
        {
            return;
        }

        PopulateStages(TypeCombo.SelectedItem?.ToString() ?? string.Empty, ElementCombo.SelectedItem?.ToString() ?? string.Empty);
        StageCombo.SelectedIndex = -1;
    }

    private void PopulateElements(string type)
    {
        ElementCombo.ItemsSource = _checklist.Where(c => c.Type == type).Select(c => c.Element).Distinct().OrderBy(x => x).ToList();
    }

    private void PopulateStages(string type, string element)
    {
        StageCombo.ItemsSource = _checklist.Where(c => c.Type == type && c.Element == element).Select(c => c.Stage).Distinct().OrderBy(x => x).ToList();
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        StatusText.Text = string.Empty;
        if (DatePicker.SelectedDate == null || ClientCombo.SelectedItem is not ProjectMasterItem client || ProjectCombo.SelectedItem is not ProjectMasterItem project)
        {
            StatusText.Text = "Select date, client and project.";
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

        if (string.IsNullOrWhiteSpace(DescriptionBox.Text))
        {
            StatusText.Text = "Enter shipment description.";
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

        try
        {
            _shipmentEventService.UpdateShipment(new UpdateShipmentRequest(
                _eventId,
                DatePicker.SelectedDate.Value,
                client.ClientId,
                client.ClientName,
                project.ProjectId,
                project.ProjectName,
                DescriptionBox.Text.Trim(),
                type,
                element,
                stage,
                (RoleCombo.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? string.Empty,
                modelHours,
                editHours,
                checkHours));
            DialogResult = true;
        }
        catch (Exception ex)
        {
            StatusText.Text = "Could not save shipment: " + ex.Message;
        }
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
    }

    private static void SelectComboValue(System.Windows.Controls.ComboBox combo, string value)
    {
        combo.SelectedItem = combo.Items.Cast<object>().FirstOrDefault(item => string.Equals(item?.ToString(), value, StringComparison.OrdinalIgnoreCase));
    }

    private void SelectRole(string role)
    {
        RoleCombo.SelectedItem = RoleCombo.Items.Cast<ComboBoxItem>().FirstOrDefault(item => string.Equals(item.Content?.ToString(), role, StringComparison.OrdinalIgnoreCase));
        RoleCombo.SelectedIndex = RoleCombo.SelectedIndex < 0 ? 0 : RoleCombo.SelectedIndex;
    }

    private static double ReadHours(string value) => double.TryParse(value, out var hours) ? hours : 0;
}
