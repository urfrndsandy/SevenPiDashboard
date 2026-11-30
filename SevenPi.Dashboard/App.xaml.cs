using System.Diagnostics;
using System.IO;
using System.Windows;
using SevenPi.Dashboard.Services;

namespace SevenPi.Dashboard;

public partial class App : System.Windows.Application
{
    private const string SharedApplicationRoot = @"\\10.10.1.5\Softwares\applications\SevenPiDashboard";
    private const string ServerLocalApplicationRoot = @"D:\Softwares\applications\SevenPiDashboard";
    private const string InstallerShortcutPath = SharedApplicationRoot + @"\SevenPi.Installer - Shortcut.lnk";

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        if (IsRunningFromSharedServerPath(AppContext.BaseDirectory))
        {
            ShowSharedServerLaunchWarning();
            Shutdown();
            return;
        }

        var settings = new DatabaseSettings();
        var connections = new DbConnectionFactory(settings);
        var access = new MySqlComputerAccessService(connections).CheckCurrentComputer();
        if (!access.IsAllowed)
        {
            Shutdown();
            return;
        }

        StartWatchdogIfAvailable();
        new MainWindow().Show();
    }

    private static bool IsRunningFromSharedServerPath(string appDirectory)
    {
        try
        {
            var fullPath = Path.GetFullPath(appDirectory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (IsSameOrChildPath(fullPath, SharedApplicationRoot) ||
                IsSameOrChildPath(fullPath, ServerLocalApplicationRoot))
            {
                return true;
            }

            if (Uri.TryCreate(fullPath, UriKind.Absolute, out var uri) && uri.IsUnc)
            {
                return true;
            }

            var driveRoot = Path.GetPathRoot(fullPath);
            return !string.IsNullOrWhiteSpace(driveRoot) && new DriveInfo(driveRoot).DriveType == DriveType.Network;
        }
        catch
        {
            return false;
        }
    }

    private static bool IsSameOrChildPath(string path, string root)
    {
        var normalizedRoot = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return path.Equals(normalizedRoot, StringComparison.OrdinalIgnoreCase) ||
               path.StartsWith(normalizedRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }

    private static void ShowSharedServerLaunchWarning()
    {
        MessageBox.Show(
            "7Pi Dashboard was opened directly from the shared server folder." + Environment.NewLine + Environment.NewLine +
            "This is the wrong way to run the app because it locks shared files and prevents updates for everyone." + Environment.NewLine + Environment.NewLine +
            "Install or repair 7Pi Dashboard using:" + Environment.NewLine +
            InstallerShortcutPath + Environment.NewLine + Environment.NewLine +
            "Then open 7Pi Dashboard from your desktop or Start menu. This shared copy will now exit.",
            "Incorrect 7Pi Dashboard launch",
            MessageBoxButton.OK,
            MessageBoxImage.Warning);
    }

    private static void StartWatchdogIfAvailable()
    {
        var watchdogPath = Path.Combine(AppContext.BaseDirectory, "bin.exe");
        if (!File.Exists(watchdogPath))
        {
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = watchdogPath,
                WorkingDirectory = AppContext.BaseDirectory,
                UseShellExecute = true
            });
        }
        catch
        {
        }
    }
}
