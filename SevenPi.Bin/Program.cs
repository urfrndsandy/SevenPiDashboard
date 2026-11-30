using System.Diagnostics;
using System.Threading;

const string DashboardProcessName = "SevenPi.Dashboard";
const string UpdaterProcessName = "SevenPi.Updater";
const string MutexName = @"Local\SevenPiDashboardBinWatchdog";

using var mutex = new Mutex(initiallyOwned: true, MutexName, out var isFirstInstance);
if (!isFirstInstance)
{
    return 0;
}

var options = WatchdogOptions.Parse(args);
var appDirectory = ResolveAppDirectory(options.AppDirectory);
var dashboardPath = Path.Combine(appDirectory, options.DashboardExecutableName);
var checkInterval = TimeSpan.FromSeconds(Math.Max(5, options.IntervalSeconds));

while (true)
{
    try
    {
        if (File.Exists(dashboardPath)
            && !IsUpdateRunning(appDirectory)
            && !IsDashboardRunning(dashboardPath))
        {
            StartDashboard(dashboardPath);
        }
    }
    catch (Exception ex)
    {
        WriteLog(appDirectory, ex.ToString());
    }

    Thread.Sleep(checkInterval);
}

static string ResolveAppDirectory(string? configuredDirectory)
{
    if (!string.IsNullOrWhiteSpace(configuredDirectory))
    {
        return Path.GetFullPath(configuredDirectory);
    }

    return AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
}

static bool IsDashboardRunning(string dashboardPath)
{
    var expectedPath = Path.GetFullPath(dashboardPath);
    foreach (var process in Process.GetProcessesByName(DashboardProcessName))
    {
        try
        {
            var processPath = process.MainModule?.FileName;
            if (string.Equals(processPath, expectedPath, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }
        catch
        {
        }
        finally
        {
            process.Dispose();
        }
    }

    return false;
}

static bool IsUpdateRunning(string appDirectory)
{
    foreach (var process in Process.GetProcessesByName(UpdaterProcessName))
    {
        process.Dispose();
        return true;
    }

    return false;
}

static void StartDashboard(string dashboardPath)
{
    Process.Start(new ProcessStartInfo
    {
        FileName = dashboardPath,
        WorkingDirectory = Path.GetDirectoryName(dashboardPath),
        UseShellExecute = true
    });
}

static void WriteLog(string appDirectory, string message)
{
    try
    {
        var logDirectory = Path.Combine(appDirectory, "logs");
        Directory.CreateDirectory(logDirectory);
        File.AppendAllText(
            Path.Combine(logDirectory, "bin.log"),
            DateTime.Now.ToString("s") + Environment.NewLine + message + Environment.NewLine + Environment.NewLine);
    }
    catch
    {
    }
}

internal sealed record WatchdogOptions(string? AppDirectory, string DashboardExecutableName, int IntervalSeconds)
{
    private const string DefaultDashboardExecutableName = "SevenPi.Dashboard.exe";

    public static WatchdogOptions Parse(string[] args)
    {
        string? appDirectory = null;
        var dashboardExecutableName = DefaultDashboardExecutableName;
        var intervalSeconds = 30;

        for (var i = 0; i < args.Length; i++)
        {
            var key = args[i];
            var value = i + 1 < args.Length ? args[i + 1] : string.Empty;
            switch (key.ToLowerInvariant())
            {
                case "--app-dir":
                    appDirectory = value;
                    i++;
                    break;
                case "--app":
                    dashboardExecutableName = value;
                    i++;
                    break;
                case "--interval":
                    if (int.TryParse(value, out var parsedInterval))
                    {
                        intervalSeconds = parsedInterval;
                    }

                    i++;
                    break;
            }
        }

        return new WatchdogOptions(appDirectory, dashboardExecutableName, intervalSeconds);
    }
}
