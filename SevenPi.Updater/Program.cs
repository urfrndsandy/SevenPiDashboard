using System.Diagnostics;

var options = UpdateOptions.Parse(args);
if (!options.IsValid)
{
    return 2;
}

try
{
    WaitForDashboardToExit(options.DashboardProcessId, TimeSpan.FromSeconds(45));
    MirrorDirectory(options.SourceDirectory, options.TargetDirectory);
    StartDashboard(options.TargetDirectory, options.DashboardExecutableName);
    return 0;
}
catch (Exception ex)
{
    WriteLog(options.TargetDirectory, ex.ToString());
    return 1;
}

static void WaitForDashboardToExit(int? processId, TimeSpan timeout)
{
    if (processId is not > 0)
    {
        return;
    }

    try
    {
        using var process = Process.GetProcessById(processId.Value);
        process.WaitForExit((int)timeout.TotalMilliseconds);
    }
    catch (ArgumentException)
    {
    }
    catch (InvalidOperationException)
    {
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

static void StartDashboard(string targetDirectory, string dashboardExecutableName)
{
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
        var logDirectory = Path.Combine(targetDirectory, "logs");
        Directory.CreateDirectory(logDirectory);
        File.AppendAllText(Path.Combine(logDirectory, "updater.log"), DateTime.Now.ToString("s") + Environment.NewLine + message + Environment.NewLine + Environment.NewLine);
    }
    catch
    {
    }
}

internal sealed record UpdateOptions(string SourceDirectory, string TargetDirectory, string DashboardExecutableName, int? DashboardProcessId)
{
    public bool IsValid => !string.IsNullOrWhiteSpace(SourceDirectory)
        && !string.IsNullOrWhiteSpace(TargetDirectory)
        && !string.IsNullOrWhiteSpace(DashboardExecutableName);

    public static UpdateOptions Parse(string[] args)
    {
        string source = string.Empty;
        string target = string.Empty;
        string app = "SevenPi.Dashboard.exe";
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
                case "--pid":
                    if (int.TryParse(value, out var parsedPid))
                    {
                        pid = parsedPid;
                    }
                    i++;
                    break;
            }
        }

        return new UpdateOptions(source, target, app, pid);
    }
}
