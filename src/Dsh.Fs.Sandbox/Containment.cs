namespace Dsh.Fs.Sandbox;

using Dsh.Sandbox;
using Dsh.Session;

/// <summary>
/// 一次 <c>workspace-write</c> 允许写入的根集合（上游 <c>packages/sandbox/sandbox/src/roots.ts</c>
/// 的 <c>writableRoots</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>只有 <c>workspace-write</c> 有可写根。</b> 另外两个模式返回**空集**而不是"什么都能写"：
/// <c>read-only</c> 由调用方直接拒（根本不用查根），<c>danger-full-access</c> 由调用方直接放行。
/// 把它们也表达成"空集"能让漏判的调用方**失败关闭**——反过来（返回"根是 /"）会让一次
/// 模式判断的笔误变成全盘可写。
/// </para>
/// <para>
/// <b>平台临时目录是与工作区并列的可写根，不是"顺带放行"。</b> 上游把 <c>/tmp</c> 与
/// <c>tmpdir()</c> 一起并进来：编译产物、锁文件、包管理器缓存都落在那里，把它们排除在外的
/// 沙箱会让"正常工作流"处处碰壁，最后被人整个关掉——那比多开一个根糟得多。
/// </para>
/// <para>
/// <b>归一是必须的。</b> 同一目录的三种写法（<c>/tmp</c>、<c>/tmp/</c>、带 <c>..</c> 的相对路径）
/// 不归一会让后面的包含判定出现"看起来相同但字符串不同"的假否定。
/// </para>
/// </remarks>
public static class WritableRoots
{
    /// <summary>算出这次策略允许写入的根（去重、已归一）。</summary>
    /// <param name="policy">这一次调用的执行策略。</param>
    /// <returns>可写根；非 <c>workspace-write</c> 模式为空。</returns>
    /// <exception cref="ArgumentNullException"><paramref name="policy"/> 为 <see langword="null"/>。</exception>
    public static IReadOnlyList<string> Of(SandboxExecutionPolicy policy)
    {
        ArgumentNullException.ThrowIfNull(policy);

        if (policy.Mode != SandboxMode.WorkspaceWrite)
        {
            return [];
        }

        var roots = new List<string>(3);
        var seen = new HashSet<string>(PathComparer);

        Add(policy.WorkspaceRoot);
        Add(Path.Combine(Path.GetTempPath(), "tmp")); // 上游的 '/tmp'（POSIX 语义下的公共临时目录）
        Add(Path.GetTempPath());

        return roots;

        void Add(string root)
        {
            if (string.IsNullOrEmpty(root))
            {
                return;
            }

            string canonical;
            try
            {
                canonical = Path.GetFullPath(root);
            }
            catch (Exception error) when (error is ArgumentException or NotSupportedException or PathTooLongException)
            {
                // 一个非法的根不该让整次调用崩掉：它只是不贡献可写面。
                return;
            }

            if (seen.Add(canonical))
            {
                roots.Add(canonical);
            }
        }
    }

    /// <summary>路径比较器：Windows 不分大小写，其它平台分（上游 <c>process.platform !== 'win32'</c>）。</summary>
    internal static StringComparer PathComparer { get; } =
        OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
}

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
