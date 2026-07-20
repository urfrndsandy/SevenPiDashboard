using System.Windows;
using SevenPi.Dashboard.Services;

namespace SevenPi.Dashboard;

public partial class App : System.Windows.Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        var settings = new DatabaseSettings();
        var connections = new DbConnectionFactory(settings);
        var access = new MySqlComputerAccessService(connections).CheckCurrentComputer();
        if (!access.IsAllowed)
        {
            var reason = string.IsNullOrWhiteSpace(access.Reason) ? string.Empty : Environment.NewLine + access.Reason;
            MessageBox.Show(
                "7Pi Dashboard is disabled on this computer." + Environment.NewLine + "IP: " + access.IpAddress + reason,
                "7Pi Dashboard",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            Shutdown();
            return;
        }

        new MainWindow().Show();
    }
}