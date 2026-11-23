namespace Dsh.Sandbox.WindowsAcl;

/// <summary>
/// 目录边界判定（上游 <c>sandbox-windows-acl/src/path-boundary.ts</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 这两条断言防的是"能力泄漏"，不是"路径写错"。</b> 沙箱里有两种授予：
/// 长期的工作区写权限（standing ACE）与可撤销的临时目录写权限。**若两者的目录有重叠，
/// 两种能力就合并成了一种**——而合并之后，撤销临时权限并不能真的收回能力。
/// </para>
/// <para>
/// <b>⚠️ 所以它在启动时就失败（fail-closed），而不是运行时才发现。</b>
/// 一个重叠的配置在启动后每跑一步都是错的，但不会有任何症状——直到某次撤销失效。
/// </para>
/// </remarks>
public static class PathBoundary
{
    /// <summary>
    /// 断言临时目录的**父目录**在工作区之外。
    /// </summary>
    /// <param name="workspaceRoot">接收长期 ACE 的工作区根。</param>
    /// <param name="tempRoot">将在其下创建私有临时子目录的既存父目录。</param>
    /// <exception cref="ArgumentException">当 <paramref name="tempRoot"/> 在工作区内。</exception>
    /// <remarks>
    /// <b>⚠️ 判的是"父目录"，不是"临时目录本身"。</b> 上游注释：
    /// *"every child created below it would inherit the standing workspace capability"*——
    /// 在工作区内创建的任何子目录都会**继承**那条长期 ACE。所以哪怕临时目录本身是新建的、
    /// 名字随机的，只要父目录在工作区内，它一创建就带着工作区写权限。
    /// </remarks>
    public static void AssertTempRootOutsideWorkspace(string workspaceRoot, string tempRoot)
    {
        ArgumentNullException.ThrowIfNull(workspaceRoot);
        ArgumentNullException.ThrowIfNull(tempRoot);

        if (ContainsDirectory(workspaceRoot, tempRoot))
        {
            throw new ArgumentException(
                $"Windows ACL temp root must be outside the workspace: "
                + $"workspace={workspaceRoot}; temp={tempRoot}");
        }
    }

    /// <summary>
    /// 断言隐私临时目录与**每一个**可写目录都不重叠（双向）。
    /// </summary>
    /// <param name="writableDirs">携带长期工作区能力的目录。</param>
    /// <param name="tempDir">携带可撤销临时能力的既存目录。</param>
    /// <exception cref="ArgumentException">当任一方向存在包含关系。</exception>
    /// <remarks>
    /// <para>
    /// <b>⚠️ 必须**双向**判。** 上游注释：*"either inheritance direction would merge the two
    /// capabilities"*。两个方向泄漏的东西不同：
    /// </para>
    /// <list type="bullet">
    /// <item>可写目录**包含**临时目录 ⇒ 临时目录继承了工作区 ACE ⇒ 撤销临时权限后仍可写；</item>
    /// <item>临时目录**包含**可写目录 ⇒ 可写目录继承了临时 ACE ⇒ 它随临时权限一起被撤销，
    /// 工作区写能力被意外拿掉。</item>
    /// </list>
    /// <para>
    /// 只判一个方向会漏掉另一方向。这两个错误的症状相反（一个"撤销不掉"、一个"不该失效时失效"），
    /// 但都源于同一个重叠。
    /// </para>
    /// </remarks>
    public static void AssertPrivateTempDisjoint(IReadOnlyList<string> writableDirs, string tempDir)
    {
        ArgumentNullException.ThrowIfNull(writableDirs);
        ArgumentNullException.ThrowIfNull(tempDir);

        foreach (var writableDir in writableDirs)
        {
            if (ContainsDirectory(writableDir, tempDir) || ContainsDirectory(tempDir, writableDir))
            {
                throw new ArgumentException(
                    $"AclSandbox private temp directory must be disjoint from writable directories: "
                    + $"writable={writableDir}; temp={tempDir}");
            }
        }
    }

    /// <summary>
    /// <paramref name="root"/> 是否**就是** <paramref name="candidate"/>，或包含它。
    /// </summary>
    /// <param name="root">候选的容器目录。</param>
    /// <param name="candidate">被检查的目录。</param>
    /// <returns>包含（或相等）时为 <see langword="true"/>。</returns>
    /// <remarks>
    /// <para>
    /// <b>⚠️ 三个条件缺一不可，每一个都对应一种会被误判的情形：</b>
    /// </para>
    /// <list type="number">
    /// <item><c>relative</c> 为空 ⇒ **同一个目录**。要算作"包含"——一个目录当然在它自己里面。</item>
    /// <item><c>relative</c> 不是绝对路径 ⇒ 没有跑到别的盘/卷上。若它是绝对路径，说明两者
    /// **不在同一棵树下**（Windows 上跨卷时 `relative` 返回绝对路径），那就是不包含。</item>
    /// <item><c>relative</c> 不以 <c>..</c> 开头 ⇒ 确实是往下的。否则 <paramref name="candidate"/>
    /// 在 <paramref name="root"/> 的**外面**。</item>
    /// </list>
    /// <para>
    /// <b>⚠️ 第 2 条不是第 3 条的特例。</b> 跨卷时 `relative` 返回的是**目标全路径**，
    /// 它同样不以 `..` 开头——只判第 3 条会把"另一个盘上的任意目录"判成"在根里"。
    /// </para>
    /// <para>
    /// <b>⚠️ 上游用的是 <c>realpathSync.native</c>（解析符号链接后再比）。</b>
    /// 本仓用 <see cref="Path.GetFullPath(string)"/>——它规范化 <c>..</c> 与分隔符，
    /// 但**不解析符号链接**。差别在于：一个指向工作区外的链接，上游会判"在外面"，
    /// 本仓会判"在里面"（因为按字面路径算）。**这是保守方向**——本仓拒绝得更多，
    /// 而这类断言的作用是"发现重叠就报错"，多报一次比漏报安全。
    /// 这个差异已记入差异账。
    /// </para>
    /// </remarks>
    public static bool ContainsDirectory(string root, string candidate)
    {
        ArgumentNullException.ThrowIfNull(root);
        ArgumentNullException.ThrowIfNull(candidate);

        var relation = Path.GetRelativePath(Normalize(root), Normalize(candidate));

        // 同一个目录。
        if (relation == ".") return true;
        // 跨卷：GetRelativePath 会返回绝对路径。
        if (Path.IsPathRooted(relation)) return false;
        // 往上走 ⇒ 在外面。
        if (relation == "..") return false;
        if (relation.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal)) return false;

        return true;
    }

    /// <summary>把路径规范化为绝对形式（处理 <c>..</c> 与分隔符）。</summary>
    /// <param name="path">原路径。</param>
    /// <returns>规范化后的绝对路径。</returns>
    /// <remarks>
    /// <b>⚠️ 规范化是这条判定的前提，不是可选项。</b> 若拿 <c>a/../b</c> 与 <c>b</c> 直接比，
    /// 字面上它们不同，但它们指向同一个目录——不规范化会让"同一个目录"被判成"不包含"，
    /// 于是重叠检查失效。**这正是 §592 那类"看起来在判、实际没判"的典型来源。**
    /// </remarks>
    private static string Normalize(string path) => Path.GetFullPath(path);
}
