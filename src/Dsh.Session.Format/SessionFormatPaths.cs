namespace Dsh.Session.Format;

/// <summary>JS <c>node:path.isAbsolute</c> 的对等物（本仓第二份，见 `C129`）。</summary>
/// <remarks>
/// <para>
/// <b>"绝对路径"在 JS 里是**按运行平台分叉的两个函数**，不是一个并集。</b>
/// POSIX 只认首个字符是 <c>/</c>；Windows 认首个字符是 <c>/</c> 或 <c>\</c>，
/// 或"盘符 + 冒号 + 分隔符"且**总长严格大于 2**。三条都要，少一条就有反例：
/// </para>
/// <list type="bullet">
/// <item><description><c>IsPathFullyQualified("/foo")</c> 在 Windows 上返回 <b>false</b>，JS 返回 true；</description></item>
/// <item><description><c>IsPathRooted("C:foo")</c> 在 Windows 上返回 <b>true</b>，JS 返回 false（长度 5 &gt; 2 但第三个字符不是分隔符）；</description></item>
/// <item><description><c>Path.IsPathRooted("/foo")</c> 在 POSIX 上恰好对，在 Windows 上也对——但它同时把 <c>\foo</c> 判成真，POSIX 下 JS 判假。</description></item>
/// </list>
/// <para>
/// 所以这里按平台选表，两边各写各的，**不取并集**。取并集的后果是"在某些平台上
/// 一份本该被拒的日志被接受"，而这条判定守的是"<c>cwd</c> 必须是绝对路径"。
/// </para>
/// </remarks>
public static class SessionFormatPaths
{
    /// <summary>判断一个路径是不是绝对路径。</summary>
    /// <param name="path">路径。</param>
    /// <returns>是不是。</returns>
    public static bool IsAbsolute(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        if (path.Length == 0)
        {
            return false;
        }

        return Path.DirectorySeparatorChar == '\\' ? IsWindowsAbsolute(path) : path[0] == '/';
    }

    private static bool IsWindowsAbsolute(string path)
    {
        var first = path[0];
        if (first is '/' or '\\')
        {
            return true;
        }

        // 长度必须是 > 2：`C:` 不是绝对路径（它表示"当前盘的工作目录"），`C:\` 才是。
        return path.Length > 2
            && first is (>= 'a' and <= 'z') or (>= 'A' and <= 'Z')
            && path[1] == ':'
            && path[2] is '/' or '\\';
    }
}
