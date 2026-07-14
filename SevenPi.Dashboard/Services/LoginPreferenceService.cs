using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace SevenPi.Dashboard.Services;

public sealed record LoginPreference(bool RememberMe, string EmailAddress, string Password);

public sealed class LoginPreferenceService
{
    private readonly string _filePath;

    public LoginPreferenceService()
    {
        var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "7Pi Dashboard", "DesktopHub");
        Directory.CreateDirectory(folder);
        _filePath = Path.Combine(folder, "login.json");
    }

    public LoginPreference Load()
    {
        try
        {
            if (!File.Exists(_filePath))
            {
                return new LoginPreference(false, string.Empty, string.Empty);
            }

            var dto = JsonSerializer.Deserialize<LoginPreferenceDto>(File.ReadAllText(_filePath));
            if (dto == null || !dto.RememberMe)
            {
                return new LoginPreference(false, string.Empty, string.Empty);
            }

            return new LoginPreference(true, dto.EmailAddress ?? dto.EmployeeId ?? string.Empty, Unprotect(dto.ProtectedPassword));
        }
        catch
        {
            return new LoginPreference(false, string.Empty, string.Empty);
        }
    }

    public void Save(bool rememberMe, string emailAddress, string password)
    {
        if (!rememberMe)
        {
            if (File.Exists(_filePath))
            {
                File.Delete(_filePath);
            }
            return;
        }

        var dto = new LoginPreferenceDto
        {
            RememberMe = true,
            EmailAddress = emailAddress,
            ProtectedPassword = Protect(password)
        };
        File.WriteAllText(_filePath, JsonSerializer.Serialize(dto, new JsonSerializerOptions { WriteIndented = true }));
    }

    private static string Protect(string value)
    {
        var bytes = Encoding.UTF8.GetBytes(value ?? string.Empty);
        var protectedBytes = ProtectedData.Protect(bytes, null, DataProtectionScope.CurrentUser);
        return Convert.ToBase64String(protectedBytes);
    }

    private static string Unprotect(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return string.Empty;
        }

        var protectedBytes = Convert.FromBase64String(value);
        var bytes = ProtectedData.Unprotect(protectedBytes, null, DataProtectionScope.CurrentUser);
        return Encoding.UTF8.GetString(bytes);
    }

    private sealed class LoginPreferenceDto
    {
        public bool RememberMe { get; set; }
        public string? EmailAddress { get; set; }
        public string? EmployeeId { get; set; }
        public string? ProtectedPassword { get; set; }
    }
}