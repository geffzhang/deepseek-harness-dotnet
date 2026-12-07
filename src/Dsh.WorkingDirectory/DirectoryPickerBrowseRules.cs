namespace Dsh.WorkingDirectory;

using System.Text.RegularExpressions;

/// <summary>流式目录清单的一个候选条目。</summary>
public sealed record DirectoryListingCandidate(
    string Name,
    bool IsDirectory,
    bool IsSymbolicLink);

/// <summary>目录浏览后端的纯规则：合格路径、单段名字与有界排序窗口。</summary>
public static class DirectoryPickerBrowseRules
{
    private static readonly Regex FullyQualifiedWindows = new(
        @"^(?:[A-Za-z]:[\\/]|[\\/]{2}[^\\/]+[\\/]+[^\\/]+)",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);

    /// <summary>POSIX 绝对路径，或 Windows 的盘符限定/完整 UNC 路径。</summary>
    public static bool FullyQualified(string path, bool windows)
    {
        ArgumentNullException.ThrowIfNull(path);
        return windows
            ? FullyQualifiedWindows.IsMatch(path)
            : path.StartsWith('/');
    }

    /// <summary>只接受一个非空白路径段，不接受 `.`/`..` 或分隔符。</summary>
    public static bool IsSingleSegment(string name) =>
        !string.IsNullOrWhiteSpace(name)
        && name is not ("." or "..")
        && !name.Contains('/')
        && !name.Contains('\\');

    /// <summary>
    /// 按名字把候选二分插进升序窗口，超出 keep 时淘汰名字最大的一项；
    /// 返回是否发生了淘汰。
    /// </summary>
    public static bool BoundedInsert(
        List<DirectoryListingCandidate> window,
        DirectoryListingCandidate candidate,
        int keep)
    {
        ArgumentNullException.ThrowIfNull(window);
        ArgumentNullException.ThrowIfNull(candidate);
        if (keep < 1) throw new ArgumentOutOfRangeException(nameof(keep));

        if (window.Count == keep
            && string.CompareOrdinal(candidate.Name, window[^1].Name) >= 0)
        {
            return true;
        }

        var lo = 0;
        var hi = window.Count;
        while (lo < hi)
        {
            var mid = (lo + hi) >>> 1;
            if (string.CompareOrdinal(candidate.Name, window[mid].Name) < 0) hi = mid;
            else lo = mid + 1;
        }
        window.Insert(lo, candidate);
        if (window.Count <= keep) return false;
        window.RemoveAt(window.Count - 1);
        return true;
    }
}
