namespace SevenPi.ChatService.Services;

public sealed class ChatPresenceRegistry
{
    private readonly object _sync = new();
    private readonly Dictionary<string, HashSet<string>> _connections = new(StringComparer.Ordinal);

    public bool Add(string employeeId, string connectionId)
    {
        lock (_sync)
        {
            if (!_connections.TryGetValue(employeeId, out var connections))
            {
                connections = new HashSet<string>(StringComparer.Ordinal);
                _connections[employeeId] = connections;
            }

            var wasOffline = connections.Count == 0;
            connections.Add(connectionId);
            return wasOffline;
        }
    }

    public bool Remove(string employeeId, string connectionId)
    {
        lock (_sync)
        {
            if (!_connections.TryGetValue(employeeId, out var connections) || !connections.Remove(connectionId))
            {
                return false;
            }

            if (connections.Count > 0)
            {
                return false;
            }

            _connections.Remove(employeeId);
            return true;
        }
    }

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

    public IReadOnlyList<string> ConnectionIds(string employeeId)
    {
        lock (_sync)
        {
            return _connections.TryGetValue(employeeId, out var connections)
                ? connections.ToArray()
                : Array.Empty<string>();
        }
    }
}
