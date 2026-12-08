using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using SevenPi.Dashboard.Services;

namespace SevenPi.Dashboard;

public partial class AboutWindow : Window
{
    public AboutWindow()
    {
        InitializeComponent();

        var settings = new DatabaseSettings();
        var build = ReadBuildInfo();
        var assemblyVersion = Assembly.GetEntryAssembly()?.GetName().Version?.ToString();

        BuildVersionValue.Text = !string.IsNullOrWhiteSpace(build.VersionText)
            ? build.VersionText
            : assemblyVersion ?? "Unknown";
        PublishedValue.Text = build.PublishedAt?.ToString("yyyy-MM-dd HH:mm:ss") ?? "Not available";
        InstallPathValue.Text = AppContext.BaseDirectory.TrimEnd(
            Path.DirectorySeparatorChar,
            Path.AltDirectorySeparatorChar);
        UpdatePathValue.Text = settings.UpdateSourceRoot;
    }

    private static AppVersionInfo ReadBuildInfo()
    {
        try
        {
            var path = Path.Combine(AppContext.BaseDirectory, "version.json");
            return JsonSerializer.Deserialize<AppVersionInfo>(File.ReadAllText(path), new JsonSerializerOptions
            {
                PropertyNameCaseInsensitive = true
            }) ?? AppVersionInfo.Empty;
        }
        catch
        {
            return AppVersionInfo.Empty;
        }
    }
}
