namespace Dsh.Infra;

using System.Globalization;

/// <summary>原子替换与跨进程写锁的纯协议规则。</summary>
public static class AtomicWriteRules
{
    /// <summary>Windows 上可重试的 rename 干扰码。</summary>
    public static readonly IReadOnlySet<string> WindowsTransientRenameErrors = new HashSet<string>(StringComparer.Ordinal)
    {
        "EACCES", "EBUSY", "EPERM",
    };

    /// <summary>首次 rename 重试延迟。</summary>
    public const int RenameRetryInitialMs = 20;

    /// <summary>rename 重试延迟上限。</summary>
    public const int RenameRetryMaxMs = 200;

    /// <summary>rename 最大重试次数。</summary>
    public const int RenameRetryLimit = 8;

    /// <summary>缺省写锁等待上限。</summary>
    public const int DefaultLockWaitMs = 2000;

    /// <summary>Windows 上只有三个瞬时错误码会触发 rename 重试。</summary>
    public static bool IsTransientWindowsRenameError(bool isWindows, string? code) =>
        isWindows && code is not null && WindowsTransientRenameErrors.Contains(code);

    /// <summary>有界的指数退避序列：20/40/80/160，随后封顶 200。</summary>
    public static IReadOnlyList<int> RenameRetryDelays()
    {
        var delays = new List<int>(RenameRetryLimit);
        var delay = RenameRetryInitialMs;
        for (var retries = 0; retries < RenameRetryLimit; retries += 1)
        {
            delays.Add(delay);
            delay = Math.Min(delay * 2, RenameRetryMaxMs);
        }
        return delays;
    }

    /// <summary>同目录临时文件名；六字节随机后缀按小写十六进制展开。</summary>
    public static string TempName(string filename, string hex) => $"{filename}.{hex}.tmp";

    /// <summary>EEXIST 直接是争用；EPERM 只有在锁路径确实存在时才是争用。</summary>
    public static bool IsLockContention(string? code, bool lockPathExists) => code switch
    {
        "EEXIST" => true,
        "EPERM" => lockPathExists,
        _ => false,
    };

    /// <summary>
    /// 锁记录必须是 <c>pid\n</c>；PID 0、自进程和非 ESRCH 探测都不证明持有者已退出。
    /// probe 返回 null 表示进程仍在，其他字符串是 kill(pid, 0) 的错误码。
    /// </summary>
    public static bool HolderExited(string? record, int currentPid, Func<int, string?> probe)
    {
        ArgumentNullException.ThrowIfNull(probe);
        if (string.IsNullOrEmpty(record) || record[^1] != '\n') return false;
        var digits = record[..^1];
        if (digits.Length == 0 || digits.Any(ch => ch is < '0' or > '9')) return false;
        if (!int.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out var pid)) return false;
        if (pid == 0 || pid == currentPid) return false;
        return probe(pid) == "ESRCH";
    }
}
