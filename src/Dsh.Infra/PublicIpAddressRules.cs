namespace Dsh.Infra;

using System.Net;
using System.Net.Sockets;

/// <summary>Web fetch 的全局可达单播地址判定。</summary>
public static class PublicIpAddressRules
{
    /// <summary>剥掉 IPv6 字面量的方括号。</summary>
    public static string StripBrackets(string hostname) =>
        hostname.StartsWith('[') && hostname.EndsWith(']') && hostname.Length > 2
            ? hostname[1..^1]
            : hostname;

    /// <summary>只有全局可达单播地址才是公网地址。</summary>
    public static bool IsPublicIpAddress(string input)
    {
        if (!IPAddress.TryParse(StripBrackets(input), out var address)) return false;
        if (address.AddressFamily == AddressFamily.InterNetwork) return IsPublicIpv4(address);
        if (address.IsIPv4MappedToIPv6) return IsPublicIpv4(address.MapToIPv4());
        return IsPublicIpv6(address);
    }

    /// <summary>IP 字面量且不是公网地址；普通主机名不算字面量。</summary>
    public static bool IsNonPublicIpLiteral(string hostname)
    {
        var text = StripBrackets(hostname);
        return IPAddress.TryParse(text, out _) && !IsPublicIpAddress(text);
    }

    private static bool IsPublicIpv4(IPAddress address)
    {
        var b = address.GetAddressBytes();
        if (b[0] == 0 || b[0] == 10 || b[0] == 127 || b[0] >= 224) return false;
        if (b[0] == 100 && b[1] >= 64 && b[1] <= 127) return false;
        if (b[0] == 169 && b[1] == 254) return false;
        if (b[0] == 172 && b[1] >= 16 && b[1] <= 31) return false;
        if (b[0] == 192 && b[1] == 168) return false;
        if (b[0] == 192 && b[1] == 0 && (b[2] == 0 || b[2] == 2)) return false;
        if (b[0] == 198 && (b[1] == 18 || b[1] == 19)) return false;
        return true;
    }

    private static bool IsPublicIpv6(IPAddress address)
    {
        var b = address.GetAddressBytes();
        if (address.Equals(IPAddress.IPv6Any) || address.Equals(IPAddress.IPv6Loopback)) return false;
        if (address.IsIPv6Multicast || address.IsIPv6LinkLocal || address.IsIPv6SiteLocal) return false;
        if ((b[0] & 0xfe) == 0xfc) return false;                         // unique local
        if (b[0] == 0x00 && b[1] == 0x64 && b[2] == 0xff && b[3] == 0x9b) return false; // well-known NAT64
        if (b[0] == 0x20 && b[1] == 0x02) return false;                  // 6to4
        if (b[0] == 0x20 && b[1] == 0x01 && b[2] == 0x00 && b[3] == 0x00) return false; // Teredo
        return true;
    }
}
