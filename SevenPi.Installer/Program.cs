using System.Diagnostics;
using Microsoft.Win32;

var defaultServerCurrent = @"\\10.10.1.5\Softwares\applications\SevenPiDashboard\Current";
const string DashboardExecutableName = "SevenPi.Dashboard.exe";
const string StartupName = "7Pi Dashboard";

var options = InstallerOptions.Parse(args, defaultServerCurrent);
var serverSource = options.ServerSource;
var installRoot = options.InstallRoot ?? ResolveInstallRoot();
var installCurrent = Path.Combine(installRoot, "Current");
var dashboardPath = Path.Combine(installCurrent, DashboardExecutableName);

try
{
    if (installRoot.Length == 0)
    {
        ShowMessage("7Pi Dashboard Installer", "D: or E: drive was not found. Installation was not completed.");
        return 2;
    }

    if (!Directory.Exists(serverSource))
    {
        ShowMessage("7Pi Dashboard Installer", "Server application folder was not found:\n" + serverSource);
        return 3;
    }

    Directory.CreateDirectory(installCurrent);
    MirrorDirectory(serverSource, installCurrent);
    RegisterStartup(dashboardPath);
    StartDashboard(dashboardPath);
    return 0;
}
catch (Exception ex)
{
    WriteLog(installRoot, ex.ToString());
    ShowMessage("7Pi Dashboard Installer", "Installation failed:\n" + ex.Message);
    return 1;
}

static string ResolveInstallRoot()
{
    if (Directory.Exists(@"D:\"))
    {
        return @"D:\SevenPiDashboard";
    }

    if (Directory.Exists(@"E:\"))
    {
        return @"E:\SevenPiDashboard";
    }

    return string.Empty;
}

static void MirrorDirectory(string sourceDirectory, string targetDirectory)
{
    CopyDirectory(sourceDirectory, targetDirectory);
    DeleteStaleFiles(sourceDirectory, targetDirectory);
}

static void CopyDirectory(string sourceDirectory, string targetDirectory)
{
    Directory.CreateDirectory(targetDirectory);

    foreach (var sourceFile in Directory.EnumerateFiles(sourceDirectory))
    {
        var targetFile = Path.Combine(targetDirectory, Path.GetFileName(sourceFile));
        CopyFileWithRetry(sourceFile, targetFile);
    }

    foreach (var sourceSubdirectory in Directory.EnumerateDirectories(sourceDirectory))
    {
        var targetSubdirectory = Path.Combine(targetDirectory, Path.GetFileName(sourceSubdirectory));
        CopyDirectory(sourceSubdirectory, targetSubdirectory);
    }
}

static void DeleteStaleFiles(string sourceDirectory, string targetDirectory)
{
    foreach (var targetFile in Directory.EnumerateFiles(targetDirectory))
    {
        var sourceFile = Path.Combine(sourceDirectory, Path.GetFileName(targetFile));
        if (!File.Exists(sourceFile))
        {
            DeleteWithRetry(targetFile);
        }
    }

    foreach (var targetSubdirectory in Directory.EnumerateDirectories(targetDirectory))
    {
        var sourceSubdirectory = Path.Combine(sourceDirectory, Path.GetFileName(targetSubdirectory));
        if (Directory.Exists(sourceSubdirectory))
        {
            DeleteStaleFiles(sourceSubdirectory, targetSubdirectory);
        }
        else
        {
            Directory.Delete(targetSubdirectory, recursive: true);
        }
    }
}

static void CopyFileWithRetry(string sourceFile, string targetFile)
{
    Directory.CreateDirectory(Path.GetDirectoryName(targetFile)!);
    Retry(() => File.Copy(sourceFile, targetFile, overwrite: true));
}

static void DeleteWithRetry(string targetFile)
{
    Retry(() => File.Delete(targetFile));
}

static void Retry(Action action)
{
    Exception? lastError = null;
    for (var attempt = 0; attempt < 10; attempt++)
    {
        try
        {
            action();
            return;
        }
        catch (IOException ex)
        {
            lastError = ex;
            Thread.Sleep(500);
        }
        catch (UnauthorizedAccessException ex)
        {
            lastError = ex;
            Thread.Sleep(500);
        }
    }

    throw lastError ?? new IOException("File operation failed.");
}

static void RegisterStartup(string dashboardPath)
{
    using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", writable: true)
        ?? Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", writable: true);
    key.SetValue(StartupName, Quote(dashboardPath));
}

static void StartDashboard(string dashboardPath)
{
    if (!File.Exists(dashboardPath))
    {
        throw new FileNotFoundException("Dashboard executable was not found after install.", dashboardPath);
    }

    Process.Start(new ProcessStartInfo
    {
        FileName = dashboardPath,
        WorkingDirectory = Path.GetDirectoryName(dashboardPath),
        UseShellExecute = true
    });
}

static void WriteLog(string installRoot, string message)
{
    try
    {
        var logRoot = string.IsNullOrWhiteSpace(installRoot) ? Path.Combine(Path.GetTempPath(), "SevenPiDashboard") : installRoot;
        var logDirectory = Path.Combine(logRoot, "logs");
        Directory.CreateDirectory(logDirectory);
        File.AppendAllText(Path.Combine(logDirectory, "installer.log"), DateTime.Now.ToString("s") + Environment.NewLine + message + Environment.NewLine + Environment.NewLine);
    }
    catch
    {
    }
}

static void ShowMessage(string title, string message)
{
    try
    {
        System.Windows.Forms.MessageBox.Show(message, title, System.Windows.Forms.MessageBoxButtons.OK, System.Windows.Forms.MessageBoxIcon.Information);
    }
    catch
    {
    }
}

static string Quote(string value) => "\"" + value.Replace("\"", "\\\"") + "\"";

internal sealed record InstallerOptions(string ServerSource, string? InstallRoot)
{
    public static InstallerOptions Parse(string[] args, string defaultServerCurrent)
    {
        var serverSource = defaultServerCurrent;
        string? installRoot = null;

        for (var i = 0; i < args.Length; i++)
        {
            var key = args[i];
            var value = i + 1 < args.Length ? args[i + 1] : string.Empty;
            switch (key.ToLowerInvariant())
            {
                case "--source":
                    serverSource = value;
                    i++;
                    break;
                case "--install-root":
                    installRoot = value;
                    i++;
                    break;
            }
        }

        return new InstallerOptions(serverSource, installRoot);
    }
}

