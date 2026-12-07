namespace Dsh.WorkingDirectory;

using System.Net;

/// <summary>自动选择器最终挂载的交互后端。</summary>
public enum DirectoryPickerBackendKind
{
    /// <summary>本机 OS 目录选择器。</summary>
    Native,

    /// <summary>应用内浏览，适用于远端或无人值守会话。</summary>
    Browse,
}

/// <summary>决定目录选择器后端的一次启动采样。</summary>
public sealed record DirectoryPickerHostFacts(
    string BindHost,
    bool AllowsRemoteAuthorities,
    string Platform,
    bool Ssh,
    string? Display,
    string? WaylandDisplay,
    bool LinuxChooser);

/// <summary>自动选择目录选择器后端与 Linux chooser 探测的纯规则。</summary>
public static class DirectoryPickerAutoRules
{
    private static readonly string[] LinuxChooserBinaries = ["zenity", "kdialog"];

    /// <summary>远端信任、非回环绑定或 SSH 都只能走 browse。</summary>
    public static DirectoryPickerBackendKind Resolve(DirectoryPickerHostFacts facts)
    {
        ArgumentNullException.ThrowIfNull(facts);
        if (facts.AllowsRemoteAuthorities || !IsLoopbackHost(facts.BindHost)) return DirectoryPickerBackendKind.Browse;
        if (facts.Ssh) return DirectoryPickerBackendKind.Browse;
        if (facts.Platform is "darwin" or "win32") return DirectoryPickerBackendKind.Native;
        if (facts.Platform != "linux" || !facts.LinuxChooser) return DirectoryPickerBackendKind.Browse;
        return Present(facts.Display) || Present(facts.WaylandDisplay)
            ? DirectoryPickerBackendKind.Native
            : DirectoryPickerBackendKind.Browse;
    }

    /// <summary>扫描 PATH 中任一非空段，找可执行 zenity 或 kdialog。</summary>
    public static bool HasLinuxChooserBinary(string? pathValue, Func<string, bool> isExecutable)
    {
        ArgumentNullException.ThrowIfNull(isExecutable);
        var separator = OperatingSystem.IsWindows() ? ';' : ':';
        foreach (var dir in (pathValue ?? "").Split(separator))
        {
            if (dir.Length == 0) continue;
            foreach (var name in LinuxChooserBinaries)
            {
                if (isExecutable(Path.Join(dir, name))) return true;
            }
        }
        return false;
    }

    /// <summary>空字符串按 shell 约定视为未设置。</summary>
    public static bool Present(string? value) => value is not null && value.Length > 0;

    private static bool IsLoopbackHost(string host)
    {
        if (string.IsNullOrWhiteSpace(host)) return false;
        if (host is "localhost" or "127.0.0.1" or "::1") return true;
        return IPAddress.TryParse(host, out var address) && IPAddress.IsLoopback(address);
    }
}
