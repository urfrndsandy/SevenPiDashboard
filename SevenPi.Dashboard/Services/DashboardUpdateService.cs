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
        var updatePath = settings.UpdateSourceRoot ?? string.Empty;
        var localVersion = ReadVersion(Path.Combine(AppContext.BaseDirectory, VersionFileName)).VersionText;
        var serverVersion = "unknown";

        try
        {
            if (string.IsNullOrWhiteSpace(updatePath) || !Directory.Exists(updatePath))
            {
                AppendUpdateLog($"event=check_skipped currentVersion={localVersion} updatedVersion={serverVersion} updatePath=\"{updatePath}\" reason=feed_unavailable");
                return UpdateCheckResult.NotAvailable;
            }

            var serverVersionPath = Path.Combine(updatePath, VersionFileName);
            if (!File.Exists(serverVersionPath))
            {
                AppendUpdateLog($"event=check_skipped currentVersion={localVersion} updatedVersion={serverVersion} updatePath=\"{updatePath}\" reason=version_file_missing");
                return UpdateCheckResult.NotAvailable;
            }

            var publishedVersion = ReadVersion(serverVersionPath);
            serverVersion = string.IsNullOrWhiteSpace(publishedVersion.VersionText)
                ? "unknown"
                : publishedVersion.VersionText;
            if (serverVersion == "unknown")
            {
                AppendUpdateLog($"event=check_skipped currentVersion={localVersion} updatedVersion={serverVersion} updatePath=\"{updatePath}\" reason=version_missing_or_invalid");
                return UpdateCheckResult.NotAvailable;
            }

            if (!IsServerNewer(localVersion, serverVersion))
            {
                DeleteAttempt();
                AppendUpdateLog($"event=no_update currentVersion={localVersion} updatedVersion={serverVersion} updatePath=\"{updatePath}\"");
                return UpdateCheckResult.NotAvailable;
            }

            if (IsSuppressedAttempt(serverVersion))
            {
                AppendUpdateLog($"event=update_retry_suppressed currentVersion={localVersion} updatedVersion={serverVersion} updatePath=\"{updatePath}\" retryAfterMinutes={FailedUpdateRetryDelay.TotalMinutes:0}");
                return UpdateCheckResult.NotAvailable;
            }

            AppendUpdateLog($"event=update_available currentVersion={localVersion} updatedVersion={serverVersion} updatePath=\"{updatePath}\"");
            return new UpdateCheckResult(true, localVersion, serverVersion, updatePath);
        }
        catch (Exception ex)
        {
            AppendUpdateLog($"event=check_failed currentVersion={localVersion} updatedVersion={serverVersion} updatePath=\"{updatePath}\" error={ex}");
            throw;
        }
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

        // The release publisher produces a self-contained single-file updater.
        // Copy only that executable so launch does not depend on reading every
        // file (or unrelated data directory) in the running installation.
        File.Copy(updaterPath, Path.Combine(tempDirectory, UpdaterExecutableName), overwrite: true);
        return Path.Combine(tempDirectory, UpdaterExecutableName);
    }
    public void LaunchUpdater(UpdateCheckResult update)
    {
        if (!update.IsAvailable || string.IsNullOrWhiteSpace(update.SourceDirectory))
        {
            return;
        }

        var targetPath = AppContext.BaseDirectory;
        AppendUpdateLog($"event=update_launch_requested currentVersion={update.LocalVersion} updatedVersion={update.ServerVersion} updatePath=\"{update.SourceDirectory}\" targetPath=\"{targetPath}\"");
        try
        {
            var updaterPath = PrepareUpdaterCopy();
            WriteAttempt(update.ServerVersion);
            var startInfo = new ProcessStartInfo
            {
                FileName = updaterPath,
                WorkingDirectory = Path.GetDirectoryName(updaterPath),
                UseShellExecute = false
            };
            startInfo.ArgumentList.Add("--source");
            startInfo.ArgumentList.Add(update.SourceDirectory);
            startInfo.ArgumentList.Add("--target");
            startInfo.ArgumentList.Add(targetPath);
            startInfo.ArgumentList.Add("--app");
            startInfo.ArgumentList.Add(DashboardExecutableName);
            startInfo.ArgumentList.Add("--watchdog");
            startInfo.ArgumentList.Add(WatchdogExecutableName);
            startInfo.ArgumentList.Add("--pid");
            startInfo.ArgumentList.Add(Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture));

            var process = Process.Start(startInfo);
            if (process == null)
            {
                throw new InvalidOperationException("The updater process did not start.");
            }

            AppendUpdateLog($"event=updater_process_started currentVersion={update.LocalVersion} updatedVersion={update.ServerVersion} updatePath=\"{update.SourceDirectory}\" targetPath=\"{targetPath}\"");
        }
        catch (Exception ex)
        {
            DeleteAttempt();
            AppendUpdateLog($"event=update_launch_failed currentVersion={update.LocalVersion} updatedVersion={update.ServerVersion} updatePath=\"{update.SourceDirectory}\" targetPath=\"{targetPath}\" error={ex}");
            throw;
        }
    }

    private static void AppendUpdateLog(string message)
    {
        var entry = $"{DateTimeOffset.Now:O} | {message}{Environment.NewLine}";
        var installLogPath = Path.Combine(AppContext.BaseDirectory, "logs", "update.log");
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(installLogPath)!);
            File.AppendAllText(installLogPath, entry);
            return;
        }
        catch
        {
            var fallbackPath = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "7PiDashboard",
                "logs",
                "update.log");
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(fallbackPath)!);
                File.AppendAllText(fallbackPath, entry);
            }
            catch
            {
            }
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

