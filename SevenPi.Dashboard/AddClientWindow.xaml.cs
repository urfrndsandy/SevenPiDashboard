using System.Windows;
using SevenPi.Dashboard.Models;
using SevenPi.Dashboard.Services;

namespace SevenPi.Dashboard;

public partial class AddClientWindow : Window
{
    private readonly IProjectManagementService _service;

    public string? CreatedClientId { get; private set; }

    public AddClientWindow(IProjectManagementService service)
    {
        InitializeComponent();
        _service = service;
        Loaded += AddClientWindow_Loaded;
    }

    private void AddClientWindow_Loaded(object sender, RoutedEventArgs e)
    {
        ClientIdBox.Text = _service.SuggestNextClientId();
        ClientNameBox.Focus();
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            _service.AddClient(new AddClientRequest(ClientIdBox.Text, ClientNameBox.Text));
            CreatedClientId = ClientIdBox.Text.Trim();
            DialogResult = true;
            Close();
        }
        catch (Exception ex)
        {
            StatusText.Text = ex.Message;
        }
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => Close();
}
