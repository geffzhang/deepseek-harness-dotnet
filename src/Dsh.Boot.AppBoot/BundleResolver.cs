namespace Dsh.Boot.AppBoot;

using Dsh.Config;

/// <summary>
/// 两个锚点的 bundle 目录解析（上游 <c>profile.ts</c> 的 <c>resolveBundleDir</c> 与
/// <c>packageDirFromAnchor</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>两个锚点的顺序是契约：先 dsh 安装自己，再 profile 目录。</b> 出厂 bundle
/// （<c>@deepseek-ai/dsh-base</c> 以及每一个 in-box bundle）因此**永远**来自与正在运行的
/// dsh 同一份安装，绝不会被 profile 里的本地副本顶掉——否则一次 <c>pnpm add</c> 就能让
/// 插件与宿主拿两个不同的 cordis。
/// </para>
/// <para>
/// <b>为什么不用 <c>resolve</c>（即"解析 <c>&lt;pkg&gt;/package.json</c>"）：</b> 一个
/// <c>exports</c> 映射里没写 <c>"./package.json"</c> 的包（npm 上很常见）会让
/// <c>require.resolve('&lt;pkg&gt;/package.json')</c> 抛 <c>ERR_PACKAGE_PATH_NOT_EXPORTED</c>，
/// 于是"装好的包"被误报成"没装"。上游因此改走 <c>resolve.paths()</c>，逐个候选目录探
/// <c>&lt;dir&gt;/package.json</c> 是否存在——这也是 Node 自己的 node_modules 查找顺序，
/// 所以结果与 Loader 从同一个锚点 import 到的一致（<c>existsSync</c> 会跟随 pnpm 布局里的符号链接）。
/// </para>
/// </remarks>
public static class BundleResolver
{
    /// <summary>把一个 bundle 包名解析成它的绝对目录。</summary>
    /// <param name="binName">诊断前缀。</param>
    /// <param name="packageName">bundle 的包名（来自 <c>dsh.profile.bundles</c>）。</param>
    /// <param name="installAnchor">dsh 应用包内某个文件的绝对路径（通常就是它的 package.json）。</param>
    /// <param name="profileDir">profile 目录（第二个锚点）。</param>
    /// <returns>bundle 包的绝对目录。</returns>
    /// <exception cref="InvalidOperationException">两个锚点都解析不到。</exception>
    public static string ResolveBundleDir(
        string binName,
        string packageName,
        string installAnchor,
        string profileDir)
    {
        ArgumentException.ThrowIfNullOrEmpty(binName);
        ArgumentNullException.ThrowIfNull(packageName);
        ArgumentException.ThrowIfNullOrEmpty(installAnchor);
        ArgumentException.ThrowIfNullOrEmpty(profileDir);

        foreach (var anchor in new[] { installAnchor, Path.Join(profileDir, ProfileLayout.ManifestFileName) })
        {
            var dir = PackageDirFromAnchor(anchor, packageName);
            if (dir is not null) return dir;
        }

        throw new InvalidOperationException(
            $"{binName}: cannot resolve profile bundle {JsJsonText.Quote(packageName)} "
            + $"from the dsh installation or {profileDir}; "
            + $"run 'dsh plugin --profile {ProfileNames.BaseName(profileDir)} install' "
            + "if its dependency is not installed");
    }

    /// <summary>从一个锚点出发，按 Node 的 node_modules 查找顺序找到包目录。</summary>
    /// <param name="anchor">锚点文件路径（**不需要存在**：这里只做路径运算）。</param>
    /// <param name="packageName">包名（可以带 scope，如 <c>@scope/pkg</c>）。</param>
    /// <returns>包目录；找不到为 <see langword="null"/>。</returns>
    /// <remarks>
    /// <b>带 scope 的包名必须归一化（<c>C191</c>）。</b> <c>Path.Join</c> 只拼接、不归一化：
    /// <c>Path.Join(@"C:\a\node_modules", "@scope/pkg")</c> 得到
    /// <c>C:\a\node_modules\@scope/pkg</c>——**两种分隔符混在一个路径里**。打开文件不会因此失败
    /// （Windows 容忍混用），但它的返回值是要**外露**的（进 <c>ProfileLayer.PackageDir</c>、
    /// 进 <c>RuntimeResolutionEntry.PackageDir</c>、进而进诊断与判据），混合分隔符就是同一个
    /// 目录的第二种拼法。Node 的 <c>join</c> 会归一化，所以上游没有这个问题。
    /// </remarks>
    internal static string? PackageDirFromAnchor(string anchor, string packageName)
    {
        var start = Path.GetDirectoryName(Path.GetFullPath(anchor));
        if (start is null) return null;

        foreach (var searchPath in NodeModulePaths(start))
        {
            // `GetFullPath` 而不是裸 `Join`：前者与 Node 的 `join` 一样既归一化分隔符、
            // 又折叠 `..`（`packageName` 来自清单，是外部输入）。
            var candidate = Path.GetFullPath(Path.Join(searchPath, packageName));
            if (File.Exists(Path.Join(candidate, ProfileLayout.ManifestFileName))) return candidate;
        }

        return null;
    }

    /// <summary>Node <c>Module._nodeModulePaths(from)</c>：从某目录往上，每一层的 <c>node_modules</c>。</summary>
    /// <param name="from">起始目录。</param>
    /// <returns>候选查找目录，最深的在前。</returns>
    /// <remarks>
    /// <para>
    /// <b>名字叫 <c>node_modules</c> 的那一层要跳过。</b> 那是 Node 的规则：从
    /// <c>/a/node_modules/b</c> 出发，候选是 <c>/a/node_modules/b/node_modules</c>、
    /// <c>/a/node_modules</c>（**只有一次**），而不是再来一遍
    /// <c>/a/node_modules/node_modules</c>。漏掉这条会在 pnpm 的嵌套布局里找到错的东西。
    /// </para>
    /// <para>
    /// <b>不追加 Node 的全局目录</b>（<c>$HOME/.node_modules</c>、<c>$PREFIX/lib/node</c>）：
    /// 这里每找一个候选都要"该目录下有 package.json"才算命中，而那几个目录在本场景里不存在，
    /// 追加与否不改变任何结果（<c>C180</c> 里登记）。
    /// </para>
    /// </remarks>
    internal static IEnumerable<string> NodeModulePaths(string from)
    {
        var current = Path.GetFullPath(from);
        while (true)
        {
            if (!string.Equals(ProfileNames.BaseName(current), "node_modules", StringComparison.Ordinal))
            {
                yield return Path.Join(current, "node_modules");
            }

            var parent = Path.GetDirectoryName(current);
            if (parent is null || string.Equals(parent, current, StringComparison.Ordinal)) yield break;
            current = parent;
        }
    }
}
