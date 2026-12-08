using System.Security.Cryptography;
using System.Text;

namespace SevenPi.ChatService.Services;

/// <summary>
/// Employee password storage shared by the web dashboard, the chat service and the desktop dashboard.
/// Stored values are either legacy plain text or "pbkdf2-sha256$iterations$salt$hash" (Base64).
/// Every reader accepts both; only writers decide which form to store (see Passwords:StoreHashed).
/// Keep this file identical (apart from the namespace) in all three projects.
/// </summary>
public static class EmployeePasswords
{
    public const string Prefix = "pbkdf2-sha256$";
    private const int Iterations = 600_000;
    private const int SaltBytes = 16;
    private const int HashBytes = 32;

    public static bool IsHashed(string? stored) =>
        !string.IsNullOrEmpty(stored) && stored.StartsWith(Prefix, StringComparison.Ordinal);

    public static string Hash(string password)
    {
        var salt = RandomNumberGenerator.GetBytes(SaltBytes);
        var hash = Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(password.Trim()), salt, Iterations, HashAlgorithmName.SHA256, HashBytes);
        return Prefix + Iterations + "$" + Convert.ToBase64String(salt) + "$" + Convert.ToBase64String(hash);
    }

    public static bool Verify(string? supplied, string? stored)
    {
        if (string.IsNullOrEmpty(supplied) || string.IsNullOrEmpty(stored)) return false;
        var candidate = supplied.Trim();

        if (!IsHashed(stored))
        {
            var plain = stored.Trim();
            return plain.Length > 0 && CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(candidate), Encoding.UTF8.GetBytes(plain));
        }

        var parts = stored.Split('$');
        if (parts.Length != 4 || !int.TryParse(parts[1], out var iterations) || iterations < 10_000) return false;
        try
        {
            var salt = Convert.FromBase64String(parts[2]);
            var expected = Convert.FromBase64String(parts[3]);
            var actual = Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(candidate), salt, iterations, HashAlgorithmName.SHA256, expected.Length);
            return CryptographicOperations.FixedTimeEquals(actual, expected);
        }
        catch (FormatException)
        {
            return false;
        }
    }
}
