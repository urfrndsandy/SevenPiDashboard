using System.Collections.Concurrent;

namespace SevenPi.ChatService.Services;

/// <summary>
/// Locks a sign-in key out after too many failed attempts inside a sliding window.
/// </summary>
public sealed class LoginAttemptLimiter(int maxFailures, TimeSpan window, TimeSpan lockout)
{
    private readonly ConcurrentDictionary<string, AttemptState> _attempts = new(StringComparer.OrdinalIgnoreCase);

    public TimeSpan GetRemainingLockout(string key)
    {
        if (!_attempts.TryGetValue(Normalize(key), out var state))
        {
            return TimeSpan.Zero;
        }

        lock (state)
        {
            var remaining = state.LockedUntilUtc - DateTime.UtcNow;
            return remaining > TimeSpan.Zero ? remaining : TimeSpan.Zero;
        }
    }

    public void RecordFailure(string key)
    {
        var now = DateTime.UtcNow;
        var state = _attempts.GetOrAdd(Normalize(key), _ => new AttemptState());
        lock (state)
        {
            while (state.Failures.Count > 0 && now - state.Failures.Peek() > window)
            {
                state.Failures.Dequeue();
            }

            state.Failures.Enqueue(now);
            if (state.Failures.Count >= maxFailures)
            {
                state.LockedUntilUtc = now + lockout;
                state.Failures.Clear();
            }
        }

        PruneIfLarge(now);
    }

    public void Reset(string key) => _attempts.TryRemove(Normalize(key), out _);

    private static string Normalize(string key) => (key ?? string.Empty).Trim();

    private void PruneIfLarge(DateTime now)
    {
        if (_attempts.Count < 10_000)
        {
            return;
        }

        foreach (var pair in _attempts)
        {
            lock (pair.Value)
            {
                var stale = pair.Value.LockedUntilUtc <= now
                    && (pair.Value.Failures.Count == 0 || now - pair.Value.Failures.Peek() > window);
                if (stale)
                {
                    _attempts.TryRemove(pair.Key, out _);
                }
            }
        }
    }

    private sealed class AttemptState
    {
        public Queue<DateTime> Failures { get; } = new();
        public DateTime LockedUntilUtc { get; set; } = DateTime.MinValue;
    }
}
