using System.Diagnostics;
using System.Security.Cryptography;
using Microsoft.Win32;

var defaultServerCurrent = @"\\10.10.1.5\Softwares\applications\SevenPiDashboard\Current";
const string DashboardExecutableName = "SevenPi.Dashboard.exe";
const string WatchdogExecutableName = "bin.exe";
const string StartupName = "7Pi Dashboard";

var options = InstallerOptions.Parse(args, ResolveDefaultServerSource(defaultServerCurrent));
var serverSource = options.ServerSource;
var installRoot = options.InstallRoot ?? ResolveInstallRoot();
var installCurrent = Path.Combine(installRoot, "Current");
var dashboardPath = Path.Combine(installCurrent, DashboardExecutableName);
var watchdogPath = Path.Combine(installCurrent, WatchdogExecutableName);
var currentVersion = TryReadVersion(installCurrent);
var updatedVersion = TryReadVersion(serverSource);

WriteLog(installRoot, $"event=install_started currentVersion={currentVersion} updatedVersion={updatedVersion} updatePath=\"{serverSource}\" targetPath=\"{installCurrent}\"");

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

    StopInstalledProcesses(dashboardPath, watchdogPath);
    Directory.CreateDirectory(installCurrent);
    MirrorDirectory(serverSource, installCurrent);
    VerifyInstalledVersion(serverSource, installCurrent);
    RegisterStartup(watchdogPath);
    StartWatchdog(watchdogPath, dashboardPath);
    WriteLog(installRoot, $"event=install_succeeded currentVersion={currentVersion} updatedVersion={updatedVersion} updatePath=\"{serverSource}\" targetPath=\"{installCurrent}\"");
    return 0;
}
catch (Exception ex)
{
    WriteLog(installRoot, $"event=install_failed currentVersion={currentVersion} updatedVersion={updatedVersion} updatePath=\"{serverSource}\" targetPath=\"{installCurrent}\" error={ex}");
    ShowMessage("7Pi Dashboard Installer", "Installation failed:\n" + ex.Message);
    return 1;
}

static string ResolveDefaultServerSource(string fallback)
{
    try
    {
        var installerDirectory = new DirectoryInfo(AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        var version = installerDirectory.Name;
        var serverRoot = installerDirectory.Parent?.Parent?.FullName;
        if (!string.IsNullOrWhiteSpace(serverRoot) && !string.IsNullOrWhiteSpace(version))
        {
            var versionedRelease = Path.Combine(serverRoot, "Releases", version);
            if (Directory.Exists(versionedRelease))
            {
                return versionedRelease;
            }
        }
    }
    catch
    {
    }

    return fallback;
}

static void VerifyInstalledVersion(string sourceDirectory, string targetDirectory)
{
    var sourceVersion = ReadVersion(sourceDirectory);
    var installedVersion = ReadVersion(targetDirectory);
    if (string.IsNullOrWhiteSpace(sourceVersion)
        || !string.Equals(sourceVersion, installedVersion, StringComparison.OrdinalIgnoreCase))
    {
        throw new InvalidDataException($"Installation version verification failed. Source='{sourceVersion}', installed='{installedVersion}'.");
    }
}

static string ReadVersion(string directory)
{
    using var document = System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(directory, "version.json")));
    return document.RootElement.TryGetProperty("versionText", out var version)
        ? version.GetString() ?? string.Empty
        : string.Empty;
}

static string TryReadVersion(string directory)
{
    try
    {
        return ReadVersion(directory);
    }
    catch
    {
        return "unknown";
    }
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

static void StopInstalledProcesses(string dashboardPath, string watchdogPath)
{
    // Stop the watchdog first so it cannot restart the dashboard while the
    // installer is replacing the application files. Process matching includes
    // the full executable path, so unrelated processes with the same name are
    // never targeted.
    StopProcessesAtPath(watchdogPath, graceful: false);
    StopProcessesAtPath(dashboardPath, graceful: true);
}

static void StopProcessesAtPath(string executablePath, bool graceful)
{
    var fullExecutablePath = Path.GetFullPath(executablePath);
    var processName = Path.GetFileNameWithoutExtension(fullExecutablePath);
    var matches = new List<Process>();

    foreach (var process in Process.GetProcessesByName(processName))
    {
        try
        {
            var runningPath = process.MainModule?.FileName;
            if (!string.Equals(runningPath, fullExecutablePath, StringComparison.OrdinalIgnoreCase))
            {
                process.Dispose();
                continue;
            }

            matches.Add(process);
        }
        catch (InvalidOperationException)
        {
            process.Dispose();
        }
        catch (System.ComponentModel.Win32Exception)
        {
            process.Dispose();
        }
    }

    try
    {
        if (graceful)
        {
            foreach (var process in matches.Where(process => !process.HasExited && process.MainWindowHandle != IntPtr.Zero))
            {
                process.CloseMainWindow();
            }

            foreach (var process in matches)
            {
                if (!process.HasExited)
                {
                    process.WaitForExit(5000);
                }
            }
        }

        foreach (var process in matches)
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                process.WaitForExit(5000);
            }
        }
    }
    finally
    {
        foreach (var process in matches)
        {
            process.Dispose();
        }
    }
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
        CopyFileIfChanged(sourceFile, targetFile);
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
        if (Path.GetFileName(targetSubdirectory).Equals("logs", StringComparison.OrdinalIgnoreCase))
        {
            continue;
        }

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

static void CopyFileIfChanged(string sourceFile, string targetFile)
{
    Directory.CreateDirectory(Path.GetDirectoryName(targetFile)!);
    if (File.Exists(targetFile) && FilesAreEqual(sourceFile, targetFile))
    {
        return;
    }

    Retry(() => File.Copy(sourceFile, targetFile, overwrite: true));
}

static bool FilesAreEqual(string sourceFile, string targetFile)
{
    try
    {
        using var source = new FileStream(sourceFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var target = new FileStream(targetFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        return SHA256.HashData(source).AsSpan().SequenceEqual(SHA256.HashData(target));
    }
    catch (IOException)
    {
        return false;
    }
    catch (UnauthorizedAccessException)
    {
        return false;
    }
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

static void RegisterStartup(string watchdogPath)
{
    using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", writable: true)
        ?? Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", writable: true);
    key.SetValue(StartupName, Quote(watchdogPath));
}

static void StartWatchdog(string watchdogPath, string dashboardPath)
{
    if (!File.Exists(watchdogPath))
    {
        throw new FileNotFoundException("Dashboard watchdog executable was not found after install.", watchdogPath);
    }

    if (!File.Exists(dashboardPath))
    {
        throw new FileNotFoundException("Dashboard executable was not found after install.", dashboardPath);
    }

    Process.Start(new ProcessStartInfo
    {
        FileName = watchdogPath,
        WorkingDirectory = Path.GetDirectoryName(watchdogPath),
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
        File.AppendAllText(Path.Combine(logDirectory, "installer.log"), DateTimeOffset.Now.ToString("O") + Environment.NewLine + message + Environment.NewLine + Environment.NewLine);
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

