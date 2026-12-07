namespace Dsh.Infra;

using System.Text.RegularExpressions;

/// <summary>SSH PTC 启动配置。</summary>
public sealed record SshLaunchSpec(
    string Kind,
    string Executable,
    string? BootstrapPath = null,
    string? BootstrapHash = null);

/// <summary>helper 连接握手输入。</summary>
public sealed record SshHelperHello(
    int Protocol,
    string Workspace,
    int LeaseMs,
    string? BootstrapPath = null);

/// <summary>SSH 私有协议里的路径、摘要、握手与帧上限纯规则。</summary>
public static class SshHandshakeRules
{
    public const int ProtocolVersion = 2;
    private const long FrameCeiling = 64L * 1024 * 1024;

    private static readonly Regex Sha256Hex = new(
        "^[0-9a-f]{64}$", RegexOptions.CultureInvariant | RegexOptions.Compiled);

    /// <summary>远端路径必须是非空、无 NUL 的 POSIX 绝对路径。</summary>
    public static bool IsRemotePath(string? value) =>
        !string.IsNullOrEmpty(value) && value[0] == '/' && !value.Contains('\0', StringComparison.Ordinal);

    /// <summary>摘要必须是小写 64 位十六进制。</summary>
    public static bool IsSha256Hex(string? value) =>
        value is not null && Sha256Hex.IsMatch(value);

    /// <summary>启动方式决定 bootstrap 的形式：node-script 必须成对，executable 不许外挂。</summary>
    public static void ValidateLaunch(SshLaunchSpec launch)
    {
        ArgumentNullException.ThrowIfNull(launch);
        if (!IsRemotePath(launch.Executable))
            throw new ArgumentException("executable must be an absolute POSIX path");
        switch (launch.Kind)
        {
            case "node-script":
                if ((launch.BootstrapPath is null) != (launch.BootstrapHash is null))
                    throw new ArgumentException("bootstrapPath and bootstrapHash must be paired");
                if (launch.BootstrapPath is not null && !IsRemotePath(launch.BootstrapPath))
                    throw new ArgumentException("bootstrapPath must be an absolute POSIX path");
                if (launch.BootstrapHash is not null && !IsSha256Hex(launch.BootstrapHash))
                    throw new ArgumentException("bootstrapHash must be a lowercase sha256 digest");
                break;
            case "executable":
                if (launch.BootstrapPath is not null || launch.BootstrapHash is not null)
                    throw new ArgumentException("executable launch uses its embedded PTC bootstrap");
                break;
            default:
                throw new ArgumentException($"unsupported launch kind {launch.Kind}");
        }
    }

    /// <summary>helper 端连接握手字段校验。</summary>
    public static void ValidateHelperHello(SshHelperHello hello)
    {
        ArgumentNullException.ThrowIfNull(hello);
        if (hello.Protocol != ProtocolVersion)
            throw new ArgumentException("unsupported SSH helper protocol version");
        if (!IsRemotePath(hello.Workspace))
            throw new ArgumentException("workspace must be an absolute POSIX path");
        if (hello.LeaseMs is < 3000 or > 600_000)
            throw new ArgumentException("leaseMs must be between 3000 and 600000");
        if (hello.BootstrapPath is not null && !IsRemotePath(hello.BootstrapPath))
            throw new ArgumentException("bootstrapPath must be an absolute POSIX path");
    }

    /// <summary>base64 快照帧上限，随收集预算增长但不超过协议天花板。</summary>
    public static long OutputSnapshotFrameLimit(long maxBytes) =>
        maxBytes >= (FrameCeiling - 1024) / 2 ? FrameCeiling : maxBytes * 2 + 1024;
}
