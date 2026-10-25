namespace Dsh.Session;

/// <summary>`node:path` 的 <c>isAbsolute</c> 语义（只这一条，不引整套路径工具）。</summary>
/// <remarks>
/// <para>
/// <b>不能换成 <see cref="Path.IsPathFullyQualified(string)"/>。</b> 那是 .NET 的判据，
/// 与 Node 的判据在两种输入上方向相反：
/// </para>
/// <list type="bullet">
/// <item><c>/foo</c>：Node 的 win32 <c>isAbsolute</c> 返回 <see langword="true"/>
/// （"根相对"就算绝对），.NET 的 <c>IsPathFullyQualified</c> 返回 <see langword="false"/>。</item>
/// <item><c>C:foo</c>：Node 返回 <see langword="false"/>（盘符相对，不是绝对），
/// .NET 的 <see cref="Path.IsPathRooted(string)"/> 返回 <see langword="true"/>。</item>
/// </list>
/// <para>
/// <c>SessionHeader.cwd</c> 的校验用的是上游这一条，所以症状会是"上游接受的工作目录
/// 在这里被拒"或反之——两者都是把一个能跑起来的会话判成坏的。
/// </para>
/// <para>
/// <b>平台分支照抄 Node。</b> <c>path.isAbsolute</c> 不是"两个判据的并集"：
/// 它在 posix 上只认前导 <c>/</c>，于是 <c>C:\x</c> 在 Linux 上**不是**绝对路径。
/// 取并集会让一份在 Linux 上写坏的会话在 Windows 上被接受，然后恢复时找不到目录。
/// </para>
/// </remarks>
internal static class NodePaths
{
    /// <summary>是否绝对路径，按当前平台的 <c>node:path</c> 判据。</summary>
    /// <param name="path">待判的路径。</param>
    /// <returns>是否绝对。</returns>
    /// <exception cref="ArgumentNullException"><paramref name="path"/> 为 <see langword="null"/>。</exception>
    public static bool IsAbsolute(string path)
    {
        ArgumentNullException.ThrowIfNull(path);

        return OperatingSystem.IsWindows() ? IsAbsoluteWin32(path) : IsAbsolutePosix(path);
    }

    /// <summary>posix：只有前导 <c>/</c> 算绝对；空串不算。</summary>
    internal static bool IsAbsolutePosix(string path) => path.Length > 0 && path[0] == '/';

    /// <summary>win32：前导分隔符，或 <c>盘符 + 分隔符</c>。</summary>
    /// <remarks>
    /// 三种被接受的开头：<c>/x</c>、<c>\x</c>（含 UNC <c>\\server\share</c>）、
    /// <c>C:/x</c> 或 <c>C:\x</c>。被拒的两种：<c>C:</c>（Node 明确返回 false）、
    /// <c>C:x</c>（盘符相对）。空串不算。
    /// <para>
    /// 这条是 <c>internal</c> 而不是 <c>private</c>：测试要在**两个平台**上各验一遍两张表。
    /// 只按当前平台验，等于只验了一条分支，而错的那条恰好是当前平台用不到的那条。
    /// </para>
    /// </remarks>
    internal static bool IsAbsoluteWin32(string path)
    {
        if (path.Length == 0)
        {
            return false;
        }

        if (path[0] is '/' or '\\')
        {
            return true;
        }

        return path.Length >= 3
            && char.IsAsciiLetter(path[0])
            && path[1] == ':'
            && path[2] is '/' or '\\';
    }
}
