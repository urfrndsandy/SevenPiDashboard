namespace SevenPi.ChatService.Services;

/// <summary>
/// Who is connected, and whether they are at their desk. An employee is "online" while any of
/// their dashboards is active, "away" when every connected dashboard reports the user idle or
/// the workstation locked, and "offline" with no connection at all.
/// </summary>
public sealed class ChatPresenceRegistry
{
    public const string Online = "online";
    public const string Away = "away";
    public const string Offline = "offline";

    private readonly object _sync = new();
    // employee id -> (connection id -> that connection reports the user as away)
    private readonly Dictionary<string, Dictionary<string, bool>> _connections = new(StringComparer.Ordinal);

    /// <summary>Registers a connection. Returns the employee's status before and after.</summary>
    public (string Before, string After) Add(string employeeId, string connectionId)
    {
        lock (_sync)
        {
            var before = StatusCore(employeeId);
            if (!_connections.TryGetValue(employeeId, out var connections))
            {
                connections = new Dictionary<string, bool>(StringComparer.Ordinal);
                _connections[employeeId] = connections;
            }

            connections[connectionId] = false;
            return (before, StatusCore(employeeId));
        }
    }

    /// <summary>Removes a connection. Returns the employee's status before and after.</summary>
    public (string Before, string After) Remove(string employeeId, string connectionId)
    {
        lock (_sync)
        {
            var before = StatusCore(employeeId);
            if (_connections.TryGetValue(employeeId, out var connections) && connections.Remove(connectionId) && connections.Count == 0)
            {
                _connections.Remove(employeeId);
            }

            return (before, StatusCore(employeeId));
        }
    }

    /// <summary>Marks one connection idle/back. Returns the employee's status before and after.</summary>
    public (string Before, string After) SetAway(string employeeId, string connectionId, bool away)
    {
        lock (_sync)
        {
            var before = StatusCore(employeeId);
            if (_connections.TryGetValue(employeeId, out var connections) && connections.ContainsKey(connectionId))
            {
                connections[connectionId] = away;
            }

            return (before, StatusCore(employeeId));
        }
    }

    public string Status(string employeeId)
    {
        lock (_sync)
        {
            return StatusCore(employeeId);
        }
    }

    private string StatusCore(string employeeId)
    {
        if (!_connections.TryGetValue(employeeId, out var connections) || connections.Count == 0)
        {
            return Offline;
        }

        return connections.Values.All(away => away) ? Away : Online;
    }

    /// <summary>Connected at all (online or away): messages reach their dashboard.</summary>
    public bool IsOnline(string employeeId)
    {
        lock (_sync)
        {
            return _connections.TryGetValue(employeeId, out var connections) && connections.Count > 0;
        }
    }

    public IReadOnlyList<string> OnlineEmployeeIds()
    {
        lock (_sync)
        {
            return _connections.Where(entry => entry.Value.Count > 0).Select(entry => entry.Key).ToArray();
        }
    }

    public IReadOnlyList<string> AwayEmployeeIds()
    {
        lock (_sync)
        {
            return _connections.Where(entry => entry.Value.Count > 0 && entry.Value.Values.All(away => away))
                .Select(entry => entry.Key)
                .ToArray();
        }
    }

    public IReadOnlyList<string> ConnectionIds(string employeeId)
    {
        lock (_sync)
        {
            return _connections.TryGetValue(employeeId, out var connections)
                ? connections.Keys.ToArray()
                : Array.Empty<string>();
        }
    }
}
