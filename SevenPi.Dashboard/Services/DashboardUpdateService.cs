using System.IO;
using System.Diagnostics;
using System.Text.Json;

namespace SevenPi.Dashboard.Services;

public sealed class DashboardUpdateService(DatabaseSettings settings)
{
    private const string VersionFileName = "version.json";
    private const string UpdaterExecutableName = "SevenPi.Updater.exe";
    private const string DashboardExecutableName = "SevenPi.Dashboard.exe";
    private const string WatchdogExecutableName = "bin.exe";
    private static readonly TimeSpan FailedUpdateRetryDelay = TimeSpan.FromHours(1);
    private static readonly string UpdateStatePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "7PiDashboard",
        "update-attempt.json");

    public UpdateCheckResult CheckForUpdate()
    {
        if (string.IsNullOrWhiteSpace(settings.UpdateSourceRoot) || !Directory.Exists(settings.UpdateSourceRoot))
        {
            return UpdateCheckResult.NotAvailable;
        }

        var serverVersionPath = Path.Combine(settings.UpdateSourceRoot, VersionFileName);
        if (!File.Exists(serverVersionPath))
        {
            return UpdateCheckResult.NotAvailable;
        }

        var localVersion = ReadVersion(Path.Combine(AppContext.BaseDirectory, VersionFileName));
        var serverVersion = ReadVersion(serverVersionPath);
        if (string.IsNullOrWhiteSpace(serverVersion.VersionText))
        {
            return UpdateCheckResult.NotAvailable;
        }

        if (!IsServerNewer(localVersion.VersionText, serverVersion.VersionText))
        {
            DeleteAttempt();
            return UpdateCheckResult.NotAvailable;
        }

        return IsSuppressedAttempt(serverVersion.VersionText)
            ? UpdateCheckResult.NotAvailable
            : new UpdateCheckResult(true, localVersion.VersionText, serverVersion.VersionText, settings.UpdateSourceRoot);
    }

    public string PrepareUpdaterCopy()
    {
        var updaterPath = Path.Combine(AppContext.BaseDirectory, UpdaterExecutableName);
        if (!File.Exists(updaterPath))
        {
            throw new FileNotFoundException("Updater executable was not found.", updaterPath);
        }

        var tempDirectory = Path.Combine(Path.GetTempPath(), "SevenPiDashboardUpdater", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDirectory);

        CopyUpdaterRuntime(AppContext.BaseDirectory, tempDirectory);

        return Path.Combine(tempDirectory, UpdaterExecutableName);
    }

    private static void CopyUpdaterRuntime(string sourceDirectory, string tempDirectory)
    {
        foreach (var file in Directory.EnumerateFiles(sourceDirectory))
        {
            var fileName = Path.GetFileName(file);
            if (fileName.Equals("version.json", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            File.Copy(file, Path.Combine(tempDirectory, fileName), overwrite: true);
        }

        foreach (var directory in Directory.EnumerateDirectories(sourceDirectory))
        {
            var name = Path.GetFileName(directory);
            if (name.Equals("logs", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            CopyDirectory(directory, Path.Combine(tempDirectory, name));
        }
    }

    private static void CopyDirectory(string sourceDirectory, string targetDirectory)
    {
        Directory.CreateDirectory(targetDirectory);
        foreach (var file in Directory.EnumerateFiles(sourceDirectory))
        {
            File.Copy(file, Path.Combine(targetDirectory, Path.GetFileName(file)), overwrite: true);
        }

        foreach (var directory in Directory.EnumerateDirectories(sourceDirectory))
        {
            CopyDirectory(directory, Path.Combine(targetDirectory, Path.GetFileName(directory)));
        }
    }
    public void LaunchUpdater(UpdateCheckResult update)
    {
        if (!update.IsAvailable || string.IsNullOrWhiteSpace(update.SourceDirectory))
        {
            return;
        }

        var updaterPath = PrepareUpdaterCopy();
        var arguments = $"--source {Quote(update.SourceDirectory)} --target {Quote(AppContext.BaseDirectory)} --app {Quote(DashboardExecutableName)} --watchdog {Quote(WatchdogExecutableName)} --pid {Environment.ProcessId}";
        WriteAttempt(update.ServerVersion);
        try
        {
            var process = Process.Start(new ProcessStartInfo
            {
                FileName = updaterPath,
                Arguments = arguments,
                WorkingDirectory = Path.GetDirectoryName(updaterPath),
                UseShellExecute = false
            });
            if (process == null)
            {
                throw new InvalidOperationException("The updater process did not start.");
            }
        }
        catch
        {
            DeleteAttempt();
            throw;
        }
    }

    private static bool IsSuppressedAttempt(string serverVersion)
    {
        try
        {
            var state = JsonSerializer.Deserialize<UpdateAttemptState>(File.ReadAllText(UpdateStatePath));
            return state != null
                && string.Equals(state.ServerVersion, serverVersion, StringComparison.OrdinalIgnoreCase)
                && DateTimeOffset.UtcNow - state.AttemptedAtUtc is { } age
                && age >= TimeSpan.Zero
                && age < FailedUpdateRetryDelay;
        }
        catch
        {
            return false;
        }
    }

    private static void WriteAttempt(string serverVersion)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(UpdateStatePath)!);
        var temporaryPath = UpdateStatePath + ".tmp";
        File.WriteAllText(temporaryPath, JsonSerializer.Serialize(new UpdateAttemptState(serverVersion, DateTimeOffset.UtcNow)));
        File.Move(temporaryPath, UpdateStatePath, overwrite: true);
    }

    private static void DeleteAttempt()
    {
        try
        {
            File.Delete(UpdateStatePath);
        }
        catch
        {
        }
    }

    private static AppVersionInfo ReadVersion(string path)
    {
        if (!File.Exists(path))
        {
            return AppVersionInfo.Empty;
        }

        try
        {
            var version = JsonSerializer.Deserialize<AppVersionInfo>(File.ReadAllText(path), new JsonSerializerOptions
            {
                PropertyNameCaseInsensitive = true
            });
            return version ?? AppVersionInfo.Empty;
        }
        catch
        {
            return AppVersionInfo.Empty;
        }
    }

    private static bool IsServerNewer(string localVersion, string serverVersion)
    {
        if (Version.TryParse(NormalizeVersion(localVersion), out var local) && Version.TryParse(NormalizeVersion(serverVersion), out var server))
        {
            return server > local;
        }

        return !string.Equals(localVersion, serverVersion, StringComparison.OrdinalIgnoreCase);
    }

    private static string NormalizeVersion(string version)
    {
        var parts = version.Split('.', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return parts.Length switch
        {
            0 => "0.0",
            1 => parts[0] + ".0",
            _ => string.Join('.', parts)
        };
    }

    private static string Quote(string value) => "\"" + value.Replace("\"", "\\\"") + "\"";
}

public sealed record UpdateCheckResult(bool IsAvailable, string LocalVersion, string ServerVersion, string SourceDirectory)
{
    public static UpdateCheckResult NotAvailable { get; } = new(false, string.Empty, string.Empty, string.Empty);
}

public sealed record AppVersionInfo(string VersionText, DateTime? PublishedAt)
{
    public static AppVersionInfo Empty { get; } = new(string.Empty, null);
}

internal sealed record UpdateAttemptState(string ServerVersion, DateTimeOffset AttemptedAtUtc);

