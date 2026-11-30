using System.Security.Cryptography;
using System.Text.Json;
using MySql.Data.MySqlClient;
using SevenPi.ChatService.Models;

namespace SevenPi.ChatService.Services;

public sealed class ChatConfiguration
{
    public const string ChatSecretPath = @"C:\ProgramData\SevenPi\Chat\mysql-chat-app.dpapi";
    public const string EmployeeSecretPath = @"C:\ProgramData\SevenPi\Chat\employee-db.dpapi";

    public string ChatDatabaseSecretPath { get; } = Environment.GetEnvironmentVariable("SEVENPI_CHAT_DB_SECRET") ?? ChatSecretPath;
    public string EmployeeDatabaseSecretPath { get; } = Environment.GetEnvironmentVariable("SEVENPI_CHAT_EMPLOYEE_DB_SECRET") ?? EmployeeSecretPath;
    public int MaxMessageLength { get; } = int.TryParse(Environment.GetEnvironmentVariable("SEVENPI_CHAT_MAX_MESSAGE_LENGTH"), out var value) ? Math.Clamp(value, 256, 12000) : 4000;
    public int MessageHistoryPageSize { get; } = int.TryParse(Environment.GetEnvironmentVariable("SEVENPI_CHAT_HISTORY_PAGE_SIZE"), out var pageSize) ? Math.Clamp(pageSize, 20, 200) : 100;
    public string AttachmentRoot { get; } = Environment.GetEnvironmentVariable("SEVENPI_CHAT_ATTACHMENTS") ?? @"C:\ProgramData\SevenPi\ChatAttachments";
    public long MaxAttachmentBytes { get; } = long.TryParse(Environment.GetEnvironmentVariable("SEVENPI_CHAT_MAX_ATTACHMENT_MB"), out var attachmentMb) ? Math.Clamp(attachmentMb, 1, 200) * 1024 * 1024 : 25L * 1024 * 1024;
    public int SessionHours { get; } = int.TryParse(Environment.GetEnvironmentVariable("SEVENPI_CHAT_SESSION_HOURS"), out var hours) ? Math.Clamp(hours, 1, 72) : 12;

    public string LoadChatConnectionString()
    {
        var secret = LoadSecret<ChatSecret>(ChatDatabaseSecretPath);
        var builder = new MySqlConnectionStringBuilder
        {
            Server = secret.Host,
            Port = (uint)secret.Port,
            Database = secret.Database,
            UserID = secret.Username,
            Password = secret.Password,
            SslMode = MySqlSslMode.Disabled,
            ConnectionTimeout = 8,
            DefaultCommandTimeout = 20,
            Pooling = true
        };
        return builder.ConnectionString;
    }

    public string LoadEmployeeConnectionString()
    {
        var secret = LoadSecret<EmployeeDatabaseSecret>(EmployeeDatabaseSecretPath);
        var builder = new MySqlConnectionStringBuilder(secret.ConnectionString)
        {
            ConnectionTimeout = 8,
            DefaultCommandTimeout = 20,
            Pooling = true,
            SslMode = MySqlSslMode.Required
        };
        if (!builder.Database.Equals("aes_datastore", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("The chat employee data connection must use the aes_datastore database.");
        }

        return builder.ConnectionString;
    }

    private static T LoadSecret<T>(string path)
    {
        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException("7Pi Chat Service reads machine-encrypted secrets using Windows DPAPI.");
        }

        if (!File.Exists(path))
        {
            throw new FileNotFoundException("A required machine-encrypted chat service credential is not configured.", path);
        }

        var cipherText = File.ReadAllBytes(path);
        var plainText = ProtectedData.Unprotect(cipherText, null, DataProtectionScope.LocalMachine);
        return JsonSerializer.Deserialize<T>(plainText) ?? throw new InvalidDataException("A chat service credential file is invalid.");
    }
}
