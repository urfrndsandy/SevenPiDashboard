using System.Windows;
using SevenPi.Dashboard.Models;
using SevenPi.Dashboard.Services;

namespace SevenPi.Dashboard;

public partial class EndOfDayWindow : Window
{
    private readonly IEndOfDayService _service;
    private readonly AuthenticatedUser _user;

    public EndOfDayWindow(IEndOfDayService service, AuthenticatedUser user)
    {
        InitializeComponent();
        _service = service;
        _user = user;
        LoadTasks();
    }

    private void LoadTasks()
    {
        try
        {
            TaskGrid.ItemsSource = _service.LoadTasks(_user.EmployeeId);
            StatusText.Text = TaskGrid.Items.Count == 0 ? "No pending end-of-day shipments." : string.Empty;
        }
        catch (Exception ex)
        {
            StatusText.Text = "Could not load end-of-day tasks: " + ex.Message;
        }
    }

    private void Complete_Click(object sender, RoutedEventArgs e)
    {
        if (TaskGrid.SelectedItem is not EndOfDayTaskItem item)
        {
            StatusText.Text = "Select a shipment.";
            return;
        }

        try
        {
            _service.CompleteShipment(item.EventId);
            StatusText.Text = "Shipment closed.";
            LoadTasks();
        }
        catch (Exception ex)
        {
            StatusText.Text = "Could not close shipment: " + ex.Message;
        }
    }

    private void Postpone_Click(object sender, RoutedEventArgs e)
    {
        if (TaskGrid.SelectedItem is not EndOfDayTaskItem item)
        {
            StatusText.Text = "Select a shipment.";
            return;
        }

        try
        {
            var date = _service.PostponeShipment(item.EventId);
            StatusText.Text = "Shipment moved to " + date.ToString("dd MMM yyyy") + ".";
            LoadTasks();
        }
        catch (Exception ex)
        {
            StatusText.Text = "Could not postpone shipment: " + ex.Message;
        }
    }

    private void Close_Click(object sender, RoutedEventArgs e)
    {
        Close();
    }
}