namespace SevenPi.Dashboard.Services;

public sealed partial class DatabaseSettings
{
    private static readonly LocalDatabaseDefaults LocalDefaults = CreateLocalDefaults();

    public string AesDataStore { get; init; } = ReadAesDataStoreSetting();
    public string Calendar { get; init; } = ReadSetting("SEVENPI_CALENDAR", LocalDefaults.Calendar);
    public string SevenProcess { get; init; } = ReadSetting("SEVENPI_SEVENPROCESS", LocalDefaults.SevenProcess);
    public string EmailStorageRoot { get; init; } = ReadSetting("SEVENPI_EMAIL_STORAGE_ROOT", LocalDefaults.EmailStorageRoot);
    public string UpdateSourceRoot { get; init; } = Environment.GetEnvironmentVariable("SEVENPI_UPDATE_SOURCE_ROOT") ?? @"\\10.10.1.5\Softwares\applications\SevenPiDashboard\Current";
    public int UpdateCheckMinutes { get; init; } = int.TryParse(Environment.GetEnvironmentVariable("SEVENPI_UPDATE_CHECK_MINUTES"), out var updateMinutes) ? Math.Max(updateMinutes, 1) : 60;

    public string UsbAlertSmtpHost { get; init; } = Environment.GetEnvironmentVariable("SEVENPI_USB_SMTP_HOST") ?? string.Empty;
    public int UsbAlertSmtpPort { get; init; } = int.TryParse(Environment.GetEnvironmentVariable("SEVENPI_USB_SMTP_PORT"), out var port) ? port : 587;
    public bool UsbAlertEnableSsl { get; init; } = !string.Equals(Environment.GetEnvironmentVariable("SEVENPI_USB_SMTP_SSL"), "false", StringComparison.OrdinalIgnoreCase);
    public string UsbAlertSenderEmail { get; init; } = Environment.GetEnvironmentVariable("SEVENPI_USB_SMTP_USER") ?? string.Empty;
    public string UsbAlertSenderPassword { get; init; } = Environment.GetEnvironmentVariable("SEVENPI_USB_SMTP_PASSWORD") ?? string.Empty;
    public IReadOnlyList<string> UsbAlertRecipients { get; init; } = (Environment.GetEnvironmentVariable("SEVENPI_USB_ALERT_RECIPIENTS") ?? string.Empty)
        .Split(new[] { ';', ',' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private static string ReadSetting(string environmentVariableName, string? localDefault)
    {
        return Environment.GetEnvironmentVariable(environmentVariableName) ?? localDefault ?? string.Empty;
    }

    private static string ReadAesDataStoreSetting()
    {
        var localDefault = LocalDefaults.AesDataStore ?? string.Empty;
        var configured = Environment.GetEnvironmentVariable("SEVENPI_AES_DATASTORE");
        if (string.IsNullOrWhiteSpace(configured))
        {
            return localDefault;
        }

        try
        {
            var candidate = new MySql.Data.MySqlClient.MySqlConnectionStringBuilder(configured);
            if (!candidate.Database.Equals("aes_datastore", StringComparison.OrdinalIgnoreCase))
            {
                return localDefault;
            }

            if (!string.IsNullOrWhiteSpace(LocalDefaults.SevenProcess) &&
                !string.IsNullOrWhiteSpace(localDefault))
            {
                var sevenProcess = new MySql.Data.MySqlClient.MySqlConnectionStringBuilder(LocalDefaults.SevenProcess);
                var aesDataStore = new MySql.Data.MySqlClient.MySqlConnectionStringBuilder(localDefault);
                if (candidate.Server.Equals(sevenProcess.Server, StringComparison.OrdinalIgnoreCase) &&
                    !candidate.Server.Equals(aesDataStore.Server, StringComparison.OrdinalIgnoreCase))
                {
                    return localDefault;
                }
            }

            return configured;
        }
        catch (ArgumentException)
        {
            return localDefault;
        }
    }

    private static LocalDatabaseDefaults CreateLocalDefaults()
    {
        string? aesDataStore = null;
        string? calendar = null;
        string? sevenProcess = null;
        string? emailStorageRoot = null;
        ConfigureLocalDefaults(ref aesDataStore, ref calendar, ref sevenProcess, ref emailStorageRoot);
        return new LocalDatabaseDefaults(aesDataStore, calendar, sevenProcess, emailStorageRoot);
    }

    static partial void ConfigureLocalDefaults(ref string? aesDataStore, ref string? calendar, ref string? sevenProcess, ref string? emailStorageRoot);

    private sealed record LocalDatabaseDefaults(string? AesDataStore, string? Calendar, string? SevenProcess, string? EmailStorageRoot);
}

