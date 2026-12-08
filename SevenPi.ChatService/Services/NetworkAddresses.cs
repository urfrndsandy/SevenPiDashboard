using System.Net;
using System.Net.Sockets;

namespace SevenPi.ChatService.Services;

/// <summary>
/// Tells company-network callers (office LAN, the branch office over IPsec, this server itself)
/// apart from internet callers. The router forwards internet traffic without rewriting the
/// source address, so the remote address is the caller's own public IP.
/// </summary>
public static class NetworkAddresses
{
    public static bool IsInternal(IPAddress? address)
    {
        if (address == null)
        {
            return false;
        }

        if (address.IsIPv4MappedToIPv6)
        {
            address = address.MapToIPv4();
        }

        if (IPAddress.IsLoopback(address))
        {
            return true;
        }

        if (address.AddressFamily == AddressFamily.InterNetworkV6)
        {
            // Link-local and unique-local (fc00::/7) addresses never come from the internet.
            return address.IsIPv6LinkLocal || address.IsIPv6UniqueLocal || address.IsIPv6SiteLocal;
        }

        var bytes = address.GetAddressBytes();
        return bytes[0] == 10                                       // 10.0.0.0/8 (office)
            || (bytes[0] == 172 && bytes[1] >= 16 && bytes[1] <= 31) // 172.16.0.0/12 (branch office)
            || (bytes[0] == 192 && bytes[1] == 168)                  // 192.168.0.0/16
            || (bytes[0] == 169 && bytes[1] == 254);                 // link-local
    }
}

/// <summary>Per-account failed sign-in limit that only applies to internet callers.</summary>
public sealed class InternetLoginLimiter(LoginAttemptLimiter limiter)
{
    public LoginAttemptLimiter Limiter { get; } = limiter;
}
