using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using SevenPi.ChatService.Models;

namespace SevenPi.ChatService.Services;

public sealed class ChatSessionStore(ChatConfiguration configuration)
{
    private readonly ConcurrentDictionary<string, SessionEntry> _sessions = new(StringComparer.Ordinal);

    public ChatLoginResponse Create(EmployeeRecord user)
    {
        var tokenBytes = RandomNumberGenerator.GetBytes(32);
        var token = Convert.ToBase64String(tokenBytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        var expiresAt = DateTime.UtcNow.AddHours(configuration.SessionHours);
        _sessions[Hash(token)] = new SessionEntry(new SessionIdentity(user.EmployeeId, user.DisplayName, user.EmailAddress), expiresAt);
        return new ChatLoginResponse(token, expiresAt, user);
    }

    public SessionIdentity? Find(string token)
    {
        if (string.IsNullOrWhiteSpace(token))
        {
            return null;
        }

        var key = Hash(token);
        if (!_sessions.TryGetValue(key, out var entry))
        {
            return null;
        }

        var now = DateTime.UtcNow;
        if (entry.ExpiresAtUtc <= now)
        {
            _sessions.TryRemove(key, out _);
            return null;
        }

        // Sliding expiry: a sign-in that is being used keeps going; only an unused one runs out.
        var lifetime = TimeSpan.FromHours(configuration.SessionHours);
        if (entry.ExpiresAtUtc - now < lifetime / 2)
        {
            _sessions.TryUpdate(key, entry with { ExpiresAtUtc = now + lifetime }, entry);
        }

        return entry.Identity;
    }

    public void Revoke(string token)
    {
        if (!string.IsNullOrWhiteSpace(token))
        {
            _sessions.TryRemove(Hash(token), out _);
        }
    }

    private static string Hash(string token) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));

    private sealed record SessionEntry(SessionIdentity Identity, DateTime ExpiresAtUtc);
}
