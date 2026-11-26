namespace Dsh.Fs.Sandbox;

using Dsh.Sandbox;
using Dsh.Session;

/// <summary>
/// 目标是否在某个可写根之下（上游 <c>isPathUnder</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>这是策略判定，不是内核边界。</b> 上游包注释写得很硬：围栏是**可信代码里的一次策略检查**，
/// 对象是**模型控制的路径**，而不是"隔离不可信代码"——后者是 <c>ctx.shell</c> 沙箱的职责。
/// 说清楚这一点的用处是：它决定我们**不需要**去处理"进程内攻击者"这一档，
/// 但必须处理"拼写不同的同一目录"这一档。
/// </para>
/// <para>
/// <b>⚠️ 一处如实未移植（`C390`）：文件系统身份回退。</b> 上游在词法判定失败后，沿目标的
/// 现存祖先逐级 <c>stat</c> 并比较 <c>(dev, ino)</c>，用来认出 Windows 的 8.3 短名与
/// 大小写别名。本仓 .NET 的 <see cref="FileInfo"/>/<see cref="DirectoryInfo"/> **不暴露
/// dev/ino**，要拿到它只能 P/Invoke（<c>GetFileInformationByHandle</c>）——那与本仓
/// AOT+零 unsafe 的取舍相冲突，收益是一条 Windows 专属的兼容路径。所以这里只落词法判定，
/// 而**词法判定在两侧都已 realpath 归一时是正确的**（`resolve` 就是这么做的）；
/// 8.3 别名那一档记成缺口，不假装覆盖。
/// </para>
/// </remarks>
public static class PathContainment
{
    /// <summary>判断 <paramref name="path"/> 是否就是 <paramref name="root"/> 或它的后代。</summary>
    /// <param name="path">规范化的目标键（**可以带一段尚不存在的后缀**）。</param>
    /// <param name="root">规范化的可写根。</param>
    /// <param name="caseSensitive">
    /// 词法比较是否区分大小写；缺省按宿主平台（Windows 不分、其它分）。
    /// </param>
    /// <returns>在根之下为 <see langword="true"/>。</returns>
    /// <exception cref="ArgumentNullException">任一参数为 <see langword="null"/>。</exception>
    /// <remarks>
    /// <b>"相等"算包含。</b> 一个可写根自己当然可写；把它判成"不在里面"会让所有直接写进根目录的
    /// 操作失败，而那种失败看起来像"权限不足"，排查方向完全错。
    /// </remarks>
    public static bool IsPathUnder(string path, string root, bool? caseSensitive = null)
    {
        ArgumentNullException.ThrowIfNull(path);
        ArgumentNullException.ThrowIfNull(root);

        var compare = caseSensitive ?? !OperatingSystem.IsWindows();
        var comparer = compare ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase;

        var target = Normalize(compare, path);
        var canonicalRoot = Normalize(compare, root);

        if (comparer.Equals(target, canonicalRoot))
        {
            return true;
        }

        // ⚠️ 前缀必须是**完整段**：根是 "/a/b" 时 "/a/bc" 不算在里面。
        //    裸 StartsWith 会让相邻目录变成子目录——那是越界写的入口（与 `Contains` 同一条）。
        var prefix = canonicalRoot.EndsWith(Path.DirectorySeparatorChar)
            ? canonicalRoot
            : canonicalRoot + Path.DirectorySeparatorChar;

        return target.StartsWith(prefix, compare ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>按需大小写归一（上游 <c>comparablePath</c>）。</summary>
    /// <param name="caseSensitive">是否区分大小写。</param>
    /// <param name="path">原路径。</param>
    /// <returns>可比较的串。</returns>
    private static string Normalize(bool caseSensitive, string path) =>
        caseSensitive ? path : path.ToLowerInvariant();
}
