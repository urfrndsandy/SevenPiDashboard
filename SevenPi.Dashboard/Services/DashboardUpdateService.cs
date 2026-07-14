using System.IO;
using System.Diagnostics;
using System.Text.Json;

namespace SevenPi.Dashboard.Services;

public sealed class DashboardUpdateService(DatabaseSettings settings)
{
    private const string VersionFileName = "version.json";
    private const string UpdaterExecutableName = "SevenPi.Updater.exe";
    private const string DashboardExecutableName = "SevenPi.Dashboard.exe";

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

        return IsServerNewer(localVersion.VersionText, serverVersion.VersionText)
            ? new UpdateCheckResult(true, localVersion.VersionText, serverVersion.VersionText, settings.UpdateSourceRoot)
            : UpdateCheckResult.NotAvailable;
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

        foreach (var file in Directory.EnumerateFiles(AppContext.BaseDirectory, "SevenPi.Updater.*"))
        {
            File.Copy(file, Path.Combine(tempDirectory, Path.GetFileName(file)), overwrite: true);
        }

        return Path.Combine(tempDirectory, UpdaterExecutableName);
    }

    public void LaunchUpdater(UpdateCheckResult update)
    {
        if (!update.IsAvailable || string.IsNullOrWhiteSpace(update.SourceDirectory))
        {
            return;
        }

        var updaterPath = PrepareUpdaterCopy();
        var arguments = $"--source {Quote(update.SourceDirectory)} --target {Quote(AppContext.BaseDirectory)} --app {Quote(DashboardExecutableName)} --pid {Environment.ProcessId}";
        Process.Start(new ProcessStartInfo
        {
            FileName = updaterPath,
            Arguments = arguments,
            WorkingDirectory = Path.GetDirectoryName(updaterPath),
            UseShellExecute = false
        });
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

