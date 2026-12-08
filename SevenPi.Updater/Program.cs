using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;

UpdateOptions? options = null;
var currentVersion = "unknown";
var updatedVersion = "unknown";
try
{
    options = UpdateOptions.Parse(args);
    currentVersion = ReadVersionOrUnknown(Path.Combine(options.TargetDirectory, "version.json"));
    updatedVersion = ReadVersionOrUnknown(Path.Combine(options.SourceDirectory, "version.json"));
    if (!options.IsValid)
    {
        WriteLog(options.TargetDirectory, $"event=update_rejected currentVersion={currentVersion} updatedVersion={updatedVersion} updatePath=\"{options.SourceDirectory}\" targetPath=\"{options.TargetDirectory}\" reason=invalid_arguments arguments={string.Join(' ', args)}");
        return 2;
    }

    WriteLog(options.TargetDirectory, $"event=update_started currentVersion={currentVersion} updatedVersion={updatedVersion} updatePath=\"{options.SourceDirectory}\" targetPath=\"{options.TargetDirectory}\"");
    WaitForDashboardToExit(options.DashboardProcessId, options.TargetDirectory, options.DashboardExecutableName, TimeSpan.FromSeconds(120));
    WriteLog(options.TargetDirectory, $"event=dashboard_stopped currentVersion={currentVersion} updatedVersion={updatedVersion} updatePath=\"{options.SourceDirectory}\" targetPath=\"{options.TargetDirectory}\"");
    WaitForDashboardExecutablesToExit(options.TargetDirectory, options.DashboardExecutableName, TimeSpan.FromSeconds(30));
    WaitForWatchdogExecutablesToExit(options.TargetDirectory, options.WatchdogExecutableName, TimeSpan.FromSeconds(30));
    WriteLog(options.TargetDirectory, $"event=copy_started currentVersion={currentVersion} updatedVersion={updatedVersion} updatePath=\"{options.SourceDirectory}\" targetPath=\"{options.TargetDirectory}\"");
    MirrorDirectory(options.SourceDirectory, options.TargetDirectory);
    VerifyInstalledVersion(options.SourceDirectory, options.TargetDirectory);
    var installedVersion = ReadVersion(Path.Combine(options.TargetDirectory, "version.json"));
    StartWatchdogOrDashboard(options.TargetDirectory, options.WatchdogExecutableName, options.DashboardExecutableName);
    ClearUpdateAttempt();
    WriteLog(options.TargetDirectory, $"event=update_succeeded currentVersion={currentVersion} updatedVersion={installedVersion} updatePath=\"{options.SourceDirectory}\" targetPath=\"{options.TargetDirectory}\"");
    return 0;
}
catch (Exception ex)
{
    var updatePath = options?.SourceDirectory ?? "unknown";
    var targetPath = options?.TargetDirectory ?? string.Empty;
    WriteLog(targetPath, $"event=update_failed currentVersion={currentVersion} updatedVersion={updatedVersion} updatePath=\"{updatePath}\" targetPath=\"{targetPath}\" error={ex}");
    return 1;
}

static string ReadVersionOrUnknown(string path)
{
    try
    {
        return ReadVersion(path);
    }
    catch
    {
        return "unknown";
    }
}

static void VerifyInstalledVersion(string sourceDirectory, string targetDirectory)
{
    var sourceVersion = ReadVersion(Path.Combine(sourceDirectory, "version.json"));
    var installedVersion = ReadVersion(Path.Combine(targetDirectory, "version.json"));
    if (string.IsNullOrWhiteSpace(sourceVersion)
        || !string.Equals(sourceVersion, installedVersion, StringComparison.OrdinalIgnoreCase))
    {
        throw new InvalidDataException($"Version verification failed. Source='{sourceVersion}', installed='{installedVersion}'.");
    }
}

static string ReadVersion(string path)
{
    using var document = JsonDocument.Parse(File.ReadAllText(path));
    return document.RootElement.TryGetProperty("versionText", out var version)
        ? version.GetString() ?? string.Empty
        : string.Empty;
}

static void ClearUpdateAttempt()
{
    var statePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "7PiDashboard",
        "update-attempt.json");
    File.Delete(statePath);
}

static void WaitForDashboardToExit(int? processId, string targetDirectory, string dashboardExecutableName, TimeSpan timeout)
{
    if (processId is not > 0)
    {
        return;
    }

    try
    {
        using var process = Process.GetProcessById(processId.Value);
        var expectedPath = Path.GetFullPath(Path.Combine(targetDirectory, dashboardExecutableName));
        string? processPath;
        try
        {
            processPath = process.MainModule?.FileName;
        }
        catch
        {
            processPath = null;
        }

        if (!string.Equals(processPath, expectedPath, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        if (process.WaitForExit((int)timeout.TotalMilliseconds))
        {
            return;
        }

        process.Kill(entireProcessTree: true);
        process.WaitForExit(15000);
    }
    catch (ArgumentException)
    {
    }
    catch (InvalidOperationException)
    {
    }
}

static void WaitForDashboardExecutablesToExit(string targetDirectory, string dashboardExecutableName, TimeSpan timeout)
{
    var dashboardPath = Path.GetFullPath(Path.Combine(targetDirectory, dashboardExecutableName));
    var deadline = DateTime.UtcNow + timeout;
    while (DateTime.UtcNow < deadline)
    {
        var running = FindDashboardProcesses(dashboardPath).ToList();
        if (running.Count == 0)
        {
            return;
        }

        Thread.Sleep(1000);
    }

    foreach (var process in FindDashboardProcesses(dashboardPath))
    {
        try
        {
            process.Kill(entireProcessTree: true);
            process.WaitForExit(10000);
        }
        catch
        {
        }
        finally
        {
            process.Dispose();
        }
    }
}

static IEnumerable<Process> FindDashboardProcesses(string dashboardPath)
{
    foreach (var process in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(dashboardPath)))
    {
        string? processPath = null;
        try
        {
            processPath = process.MainModule?.FileName;
        }
        catch
        {
        }

        if (string.Equals(processPath, dashboardPath, StringComparison.OrdinalIgnoreCase))
        {
            yield return process;
        }
        else
        {
            process.Dispose();
        }
    }
}

static void WaitForWatchdogExecutablesToExit(string targetDirectory, string watchdogExecutableName, TimeSpan timeout)
{
    var watchdogPath = Path.GetFullPath(Path.Combine(targetDirectory, watchdogExecutableName));
    var deadline = DateTime.UtcNow + timeout;
    while (DateTime.UtcNow < deadline)
    {
        var running = FindProcessesByPath(watchdogPath).ToList();
        if (running.Count == 0)
        {
            return;
        }

        Thread.Sleep(1000);
    }

    foreach (var process in FindProcessesByPath(watchdogPath))
    {
        try
        {
            process.Kill(entireProcessTree: true);
            process.WaitForExit(10000);
        }
        catch
        {
        }
        finally
        {
            process.Dispose();
        }
    }
}

static IEnumerable<Process> FindProcessesByPath(string executablePath)
{
    foreach (var process in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(executablePath)))
    {
        string? processPath = null;
        try
        {
            processPath = process.MainModule?.FileName;
        }
        catch
        {
        }

        if (string.Equals(processPath, executablePath, StringComparison.OrdinalIgnoreCase))
        {
            yield return process;
        }
        else
        {
            process.Dispose();
        }
    }
}

static void MirrorDirectory(string sourceDirectory, string targetDirectory)
{
    var source = new DirectoryInfo(sourceDirectory);
    if (!source.Exists)
    {
        throw new DirectoryNotFoundException("Update source was not found: " + sourceDirectory);
    }

    Directory.CreateDirectory(targetDirectory);
    CopyDirectory(source.FullName, targetDirectory);
    DeleteStaleFiles(source.FullName, targetDirectory);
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
        if (Path.GetFileName(sourceSubdirectory).Equals("logs", StringComparison.OrdinalIgnoreCase))
        {
            continue;
        }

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
    for (var attempt = 0; attempt < 40; attempt++)
    {
        try
        {
            action();
            return;
        }
        catch (IOException ex)
        {
            lastError = ex;
            Thread.Sleep(750);
        }
        catch (UnauthorizedAccessException ex)
        {
            lastError = ex;
            Thread.Sleep(750);
        }
    }

    throw lastError ?? new IOException("File operation failed.");
}

static void StartWatchdogOrDashboard(string targetDirectory, string watchdogExecutableName, string dashboardExecutableName)
{
    var watchdogPath = Path.Combine(targetDirectory, watchdogExecutableName);
    if (File.Exists(watchdogPath))
    {
        Process.Start(new ProcessStartInfo
        {
            FileName = watchdogPath,
            WorkingDirectory = targetDirectory,
            UseShellExecute = true
        });
        return;
    }

    var dashboardPath = Path.Combine(targetDirectory, dashboardExecutableName);
    if (!File.Exists(dashboardPath))
    {
        throw new FileNotFoundException("Dashboard executable was not found after update.", dashboardPath);
    }

    Process.Start(new ProcessStartInfo
    {
        FileName = dashboardPath,
        WorkingDirectory = targetDirectory,
        UseShellExecute = true
    });
}

static void WriteLog(string targetDirectory, string message)
{
    try
    {
        var logDirectory = !string.IsNullOrWhiteSpace(targetDirectory)
            ? Path.Combine(targetDirectory, "logs")
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "7PiDashboard", "logs");
        Directory.CreateDirectory(logDirectory);
        File.AppendAllText(Path.Combine(logDirectory, "updater.log"), DateTimeOffset.Now.ToString("O") + Environment.NewLine + message + Environment.NewLine + Environment.NewLine);
    }
    catch
    {
        try
        {
            var fallbackLogDirectory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "7PiDashboard", "logs");
            Directory.CreateDirectory(fallbackLogDirectory);
            File.AppendAllText(Path.Combine(fallbackLogDirectory, "updater.log"), DateTimeOffset.Now.ToString("O") + Environment.NewLine + message + Environment.NewLine + Environment.NewLine);
        }
        catch
        {
        }
    }
}

internal sealed record UpdateOptions(string SourceDirectory, string TargetDirectory, string DashboardExecutableName, string WatchdogExecutableName, int? DashboardProcessId)
{
    public bool IsValid => !string.IsNullOrWhiteSpace(SourceDirectory)
        && !string.IsNullOrWhiteSpace(TargetDirectory)
        && !string.IsNullOrWhiteSpace(DashboardExecutableName)
        && !string.IsNullOrWhiteSpace(WatchdogExecutableName);

    public static UpdateOptions Parse(string[] args)
    {
        string source = string.Empty;
        string target = string.Empty;
        string app = "SevenPi.Dashboard.exe";
        string watchdog = "bin.exe";
        int? pid = null;

        for (var i = 0; i < args.Length; i++)
        {
            var key = args[i];
            var value = i + 1 < args.Length ? args[i + 1] : string.Empty;
            switch (key.ToLowerInvariant())
            {
                case "--source":
                    source = value;
                    i++;
                    break;
                case "--target":
                    target = value;
                    i++;
                    break;
                case "--app":
                    app = value;
                    i++;
                    break;
                case "--watchdog":
                    watchdog = value;
                    i++;
                    break;
                case "--pid":
                    if (int.TryParse(value, out var parsedPid))
                    {
                        pid = parsedPid;
                    }
                    i++;
                    break;
            }
        }

        return new UpdateOptions(source, target, app, watchdog, pid);
    }
}
