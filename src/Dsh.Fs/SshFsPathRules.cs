namespace Dsh.Fs;

using System.Text;

/// <summary>远端 POSIX 目标的 URL 与包含关系规则（上游 <c>ssh/fs-ssh</c> 的纯逻辑面）。</summary>
/// <remarks>只判定不透明身份键的字节形状；不打开连接、不解析宿主路径。</remarks>
public static class SshFsPathRules
{
    /// <summary>把远端绝对路径变成 POSIX file URL；未保留字节按 UTF-8 逐字节百分号编码。</summary>
    public static string FileUrl(FsTarget target)
    {
        ArgumentNullException.ThrowIfNull(target);
        var path = target.TargetKey.Value;
        if (!path.StartsWith('/'))
        {
            throw new ArgumentException("remote target key must be an absolute POSIX path", nameof(target));
        }

        var url = new StringBuilder("file://");
        foreach (var value in Encoding.UTF8.GetBytes(path))
        {
            var b = (char)value;
            if (b is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9'
                || b is '-' or '.' or '_' or '~' or '/')
            {
                url.Append(b);
            }
            else
            {
                url.Append('%').Append(value.ToString("X2"));
            }
        }
        return url.ToString();
    }

    /// <summary>按 POSIX 规范身份判断 parent 是否包含 child；兄弟前缀不算。</summary>
    public static bool Contains(FsTarget parent, FsTarget child) =>
        Contains(parent.TargetKey.Value, child.TargetKey.Value);

    private static bool Contains(string parent, string child)
    {
        if (string.Equals(parent, child, StringComparison.Ordinal)) return true;
        if (parent == "/") return child.StartsWith('/') && child.Length > 1;
        return child.StartsWith(parent + "/", StringComparison.Ordinal);
    }
}
