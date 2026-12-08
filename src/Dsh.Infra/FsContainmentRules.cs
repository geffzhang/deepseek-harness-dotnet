namespace Dsh.Infra;

/// <summary>fs-sandbox 的路径包含判定：词法快路径 + 文件系统身份回退。</summary>
public static class FsContainmentRules
{
    /// <summary>target 是 root 自身或后代才返回 true；stat 只用来辨认别名等价根。</summary>
    public static bool IsPathUnder(
        string path,
        string root,
        bool caseSensitive,
        char separator,
        Func<string, FsIdentity?> stat)
    {
        ArgumentNullException.ThrowIfNull(path);
        ArgumentNullException.ThrowIfNull(root);
        ArgumentNullException.ThrowIfNull(stat);
        if (IsLexicallyUnder(path, root, caseSensitive, separator)) return true;

        var rootInfo = stat(root);
        if (rootInfo is null) return false;

        var ancestor = path;
        while (true)
        {
            var info = stat(ancestor);
            if (info is not null && SameIdentity(info, rootInfo)) return true;
            var parent = Parent(ancestor, separator);
            if (parent is null) return false;
            ancestor = parent;
        }
    }

    private static bool IsLexicallyUnder(string path, string root, bool caseSensitive, char separator)
    {
        var target = caseSensitive ? path : path.ToLowerInvariant();
        var comparableRoot = caseSensitive ? root : root.ToLowerInvariant();
        if (string.Equals(target, comparableRoot, StringComparison.Ordinal)) return true;
        var prefix = comparableRoot.EndsWith(separator)
            ? comparableRoot
            : string.Concat(comparableRoot, separator);
        return target.StartsWith(prefix, StringComparison.Ordinal);
    }

    private static bool SameIdentity(FsIdentity left, FsIdentity right) =>
        left.Device == right.Device && left.Inode == right.Inode;

    private static string? Parent(string path, char separator)
    {
        var trimmed = path.TrimEnd(separator);
        if (trimmed.Length == 0) return null;
        var index = trimmed.LastIndexOf(separator);
        if (index < 0) return null;
        if (index == 0) return separator.ToString();
        if (index == 2 && trimmed[1] == ':') return trimmed[..3];
        return trimmed[..index];
    }
}

/// <summary>stat 的 dev/ino 身份；缺失路径返回 null，非缺失错误由探针抛出。</summary>
public sealed record FsIdentity(ulong Device, ulong Inode);
