namespace Dsh.Infra;

using System.Net;
using System.Net.Sockets;

/// <summary>webserver 的绑定地址分类、规范化与 URL 表达。</summary>
public static class BindAddressRules
{
    /// <summary>是否请求绑定所有网卡。</summary>
    public static bool IsWildcardHost(string host)
    {
        var parsed = Parse(host);
        return parsed is not null && parsed.GetAddressBytes().All(part => part == 0);
    }

    /// <summary>是否命名本机回环地址（含 IPv4-mapped 形式）。</summary>
    public static bool IsLoopbackHost(string host)
    {
        var parsed = Parse(host);
        if (parsed is null) return false;
        if (parsed.AddressFamily == AddressFamily.InterNetwork)
            return parsed.GetAddressBytes()[0] == 127;
        return parsed.Equals(IPAddress.IPv6Loopback);
    }

    /// <summary>规范化为 socket 实际绑定的地址文本。</summary>
    public static string NormalizeBindAddress(string host)
    {
        var parsed = Parse(host) ?? throw new ArgumentException(
            $"webserver: host {Quote(host)} is not a concrete IPv4 or IPv6 address literal");
        return parsed.ToString();
    }

    /// <summary>地址的 URL host 形式；非回环的 zone 无法表达为 URL。</summary>
    public static string? BindUrlHost(string host)
    {
        ArgumentNullException.ThrowIfNull(host);
        var zoneAt = host.IndexOf('%', StringComparison.Ordinal);
        var bare = zoneAt == -1 ? host : host[..zoneAt];
        if (!IsLoopbackHost(bare) && zoneAt != -1) return null;
        var text = IsLoopbackHost(bare) ? NormalizeBindAddress(bare) : host;
        return Parse(text)?.AddressFamily == AddressFamily.InterNetworkV6 ? $"[{text}]" : text;
    }

    private static IPAddress? Parse(string host)
    {
        ArgumentNullException.ThrowIfNull(host);
        if (host.Length == 0) return null;
        var zoneAt = host.IndexOf('%', StringComparison.Ordinal);
        var bare = zoneAt == -1 ? host : host[..zoneAt];
        if (!IPAddress.TryParse(bare, out var parsed)) return null;
        return parsed.AddressFamily == AddressFamily.InterNetworkV6 && parsed.IsIPv4MappedToIPv6
            ? parsed.MapToIPv4()
            : parsed;
    }

    private static string Quote(string value) => $"\"{value.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal)}\"";
}
