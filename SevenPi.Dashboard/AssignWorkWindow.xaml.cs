using System.Windows;
using System.Windows.Controls;
using SevenPi.Dashboard.Models;
using SevenPi.Dashboard.Services;

namespace SevenPi.Dashboard;

public partial class AssignWorkWindow : Window
{
    private readonly IWorkService _workService;
    private readonly ShipmentAssignmentTarget _shipment;
    private bool _isLoading;

    public AssignWorkWindow(IWorkService workService, ShipmentAssignmentTarget shipment)
    {
        InitializeComponent();
        _workService = workService;
        _shipment = shipment;
        ShipmentText.Text = shipment.Project + "  |  " + shipment.Description + "  |  " + shipment.Date.ToString("dd MMM yyyy");
        LoadFilters();
        LoadUsers();
        LoadSummary();
    }

    private void LoadFilters()
    {
        TeamCombo.ItemsSource = new[]
        {
            new AssignmentOption("A", "A - Aldrin"),
            new AssignmentOption("V", "V - Vijay"),
            new AssignmentOption("S", "S - Selva"),
            new AssignmentOption("T", "T - Taj"),
            new AssignmentOption("N", "N - Nithin"),
            new AssignmentOption("", "All teams")
        };
        RoleCombo.ItemsSource = new[]
        {
            new AssignmentOption("Modeler", "Modeling"),
            new AssignmentOption("Editor", "Editing"),
            new AssignmentOption("Checker", "Checking")
        };
        TeamCombo.SelectedValue = string.IsNullOrWhiteSpace(_shipment.TeamKey) || _shipment.TeamKey == "UNKNOWN" ? "" : _shipment.TeamKey;
        RoleCombo.SelectedValue = RoleFromShipment(_shipment.Role);
    }

    private void Filters_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isLoading || !IsLoaded)
        {
            return;
        }

        LoadUsers();
    }

    private void LoadUsers()
    {
        if (RoleCombo.SelectedValue is not string role)
        {
            return;
        }

        var team = TeamCombo.SelectedValue as string ?? string.Empty;
        try
        {
            _isLoading = true;
            var assigned = _workService.LoadAssignedUsers(_shipment.EventId, role)
                .Select(user => user.NormalizedName)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            var users = _workService.LoadAssignableUsers(role, team)
                .Select(user => new AssignableUserSelection(user, assigned.Contains(user.NormalizedName)))
                .ToList();
            UserList.ItemsSource = users;
            UserCountText.Text = users.Count == 1 ? "1 available user" : users.Count + " available users";
            StatusText.Text = string.Empty;
        }
        catch (Exception ex)
        {
            UserList.ItemsSource = null;
            UserCountText.Text = string.Empty;
            StatusText.Text = "Could not load users: " + ex.Message;
        }
        finally
        {
            _isLoading = false;
        }
    }

    private void LoadSummary()
    {
        try
        {
            SummaryList.ItemsSource = _workService.LoadAssignmentSummary(_shipment.EventId)
                .Select(item => new AssignmentSummaryView(item.Role, item.Users.Count == 0 ? "Not assigned" : string.Join(", ", item.Users.Select(user => user.EmployeeName))))
                .ToList();
        }
        catch (Exception ex)
        {
            StatusText.Text = "Could not load assignment summary: " + ex.Message;
        }
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        if (RoleCombo.SelectedValue is not string role)
        {
            StatusText.Text = "Select a role.";
            return;
        }

        var selectedUsers = UserList.Items.OfType<AssignableUserSelection>()
            .Where(item => item.IsSelected)
            .Select(item => item.User)
            .ToList();

        try
        {
            _workService.SaveShipmentAssignments(new ShipmentAssignmentRequest(
                _shipment.EventId,
                role,
                _shipment.Project,
                _shipment.Date,
                _shipment.Description,
                selectedUsers));
            DialogResult = true;
        }
        catch (Exception ex)
        {
            StatusText.Text = "Could not save assignment: " + ex.Message;
        }
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
    }

    private static string RoleFromShipment(string role)
    {
        return role switch
        {
            "Modeler" or "Editor" or "Checker" => role,
            _ => "Modeler"
        };
    }

    private sealed record AssignmentOption(string Key, string Name);
    private sealed record AssignmentSummaryView(string Role, string Names);

    private sealed class AssignableUserSelection(AssignableUser user, bool isSelected)
    {
        public AssignableUser User { get; } = user;
        public bool IsSelected { get; set; } = isSelected;
    }
}

public sealed record ShipmentAssignmentTarget(
    int EventId,
    string Project,
    string Description,
    DateTime Date,
    string Role,
    string TeamKey);