using System.Net;
using System.Net.Sockets;
using MySql.Data.MySqlClient;

namespace SevenPi.Dashboard.Services;

public interface IComputerAccessService
{
    ComputerAccessResult CheckCurrentComputer();
}

public sealed class MySqlComputerAccessService(DbConnectionFactory connections) : IComputerAccessService
{
    public ComputerAccessResult CheckCurrentComputer()
    {
        var ipAddresses = MachineNetwork.GetLocalIpAddresses();
        if (ipAddresses.Count == 0)
        {
            return ComputerAccessResult.Allowed;
        }

        try
        {
            EnsureTable();
            using var conn = connections.CreateAesConnection();
            conn.Open();
            var parameterNames = ipAddresses.Select((_, index) => "@ip" + index).ToArray();
            using var cmd = new MySqlCommand($@"
SELECT ip_address, COALESCE(reason, '') AS reason
FROM aes_datastore.disabled_app_computers
WHERE is_enabled = 1
  AND ip_address IN ({string.Join(", ", parameterNames)})
LIMIT 1;", conn);

            for (var i = 0; i < ipAddresses.Count; i++)
            {
                cmd.Parameters.AddWithValue(parameterNames[i], ipAddresses[i]);
            }

            using var reader = cmd.ExecuteReader();
            if (!reader.Read())
            {
                return ComputerAccessResult.Allowed;
            }

            var ipAddress = reader["ip_address"].ToString() ?? string.Empty;
            var reason = reader["reason"].ToString() ?? string.Empty;
            return new ComputerAccessResult(false, ipAddress, reason);
        }
        catch
        {
            return ComputerAccessResult.Allowed;
        }
    }

    private void EnsureTable()
    {
        using var conn = connections.CreateAesConnection();
        conn.Open();
        using var cmd = new MySqlCommand(@"
CREATE TABLE IF NOT EXISTS aes_datastore.disabled_app_computers (
    id INT NOT NULL AUTO_INCREMENT,
    ip_address VARCHAR(45) NOT NULL,
    machine_name VARCHAR(150) NULL,
    reason VARCHAR(255) NULL,
    is_enabled TINYINT(1) NOT NULL DEFAULT 1,
    created_at DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP,
    updated_at DATETIME NULL,
    PRIMARY KEY (id),
    UNIQUE KEY uq_disabled_app_computers_ip (ip_address),
    INDEX ix_disabled_app_computers_enabled (is_enabled)
);", conn);
        cmd.ExecuteNonQuery();
    }
}

public sealed record ComputerAccessResult(bool IsAllowed, string IpAddress, string Reason)
{
    public static ComputerAccessResult Allowed { get; } = new(true, string.Empty, string.Empty);
}

public static class MachineNetwork
{
    public static IReadOnlyList<string> GetLocalIpAddresses()
    {
        try
        {
            return Dns.GetHostEntry(Dns.GetHostName()).AddressList
                .Where(ip => ip.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(ip))
                .Select(ip => ip.ToString())
                .Where(ip => !string.IsNullOrWhiteSpace(ip))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();
        }
        catch
        {
            return Array.Empty<string>();
        }
    }
}