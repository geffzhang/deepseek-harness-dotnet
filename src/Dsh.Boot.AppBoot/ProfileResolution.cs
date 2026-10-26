namespace Dsh.Boot.AppBoot;

using Dsh.HomePaths;

/// <summary>
/// 算一次启动的包表（上游 <c>profile.ts</c> 的 <c>createRuntimeResolution</c> 与六个私有帮手：
/// <c>collectInstallationScopePackages</c> / <c>dependencyClosure</c> /
/// <c>collectProfileScopePackages</c> / <c>installedProfilePackageNames</c> /
/// <c>readOptionalProfileManifest</c> / <c>linkedProfileRoots</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>这一层一个字节都不写盘。</b> 上游的注释就是 <c>compute the runtime resolution without writing
/// module-resolution files</c>：老的链接后端会在 <c>$DSH_HOME/profiles/node_modules</c> 里真的建出
/// 一层链接投影，于是"装了插件"和"没装插件"能以文件的形式留下痕迹，还要求每一步都跟上清理。
/// 现在的做法是把整张表算在内存里交给拦截层（<c>Dsh.Loader</c> 那条路），
/// 判据因此可以直接断"算完 <c>profiles/node_modules</c> 不存在"。
/// </para>
/// <para>
/// <b>遍历是"从每份清单的依赖与 peers 出发的 BFS"，visited 集合就是结果表本身。</b>
/// 这两件事合起来才等于 Node 的 <c>nearest-wins</c>：先解析到的那个胜出，后来遇到同名包时
/// **不覆盖目录、但仍然继续往下遍历它的依赖**——第二个 bundle 根本不在第一个 bundle 的
/// <c>node_modules</c> 下面时，这条路是它唯一的入口（见 <c>traversesEveryExplicitBundleRoot…</c>）。
/// </para>
/// <para>
/// <b>它与 <c>profile-resolution/resolver.ts</c> 是两件事。</b> 上游 <c>describe('createRuntimeResolution')</c>
/// 有 10 条 <c>it</c>，其中 5 条（<c>import-only exports</c>、条件子路径、
/// <c>legacy index</c>、无扩展名 <c>main</c>、原生 ESM 报错）要真的 import 一个模块，
/// 属 <c>profile-resolution/</c>（1072 ＋ 148 ＋ 33 ＋ 12 = 1265 行）。本仓的拦截走
/// <c>Dsh.Loader</c>，不移植那块，所以这里只对剩下的 5 条（4 个 <c>it</c>，其中一条
/// <c>it.each</c> 跑 2 遍）。
/// </para>
/// </remarks>
public static class ProfileResolution
{
    /// <summary>算一份包表（上游 <c>createRuntimeResolution</c>）。</summary>
    /// <param name="installAnchor">dsh 安装的 <c>package.json</c> 绝对路径。</param>
    /// <param name="runtimeVersion">正在跑的 DSH 版本。
    /// 上游这一层不显式要它（<c>loadProfileDirectory</c> 自己取 <c>getDshRuntimeVersion()</c>），
    /// 本仓由调用方给（同 <see cref="ProfileLoader.LoadProfileDirectory"/>，见 <c>C183</c>）；
    /// 它只在 <see cref="ProfileRuntimeResolution.ComputeLatestResolution"/> 重算 profile 时被用到。</param>
    /// <param name="profile">装载好的 profile；<see langword="null"/> 表示只要安装范围。</param>
    /// <param name="home">harness home；<see langword="null"/> 时取 <see cref="HomePath.ResolveDshHome"/>。</param>
    /// <returns>完整的不可变包表。</returns>
    /// <exception cref="System.IO.DirectoryNotFoundException">安装锚点的目录不存在。</exception>
    /// <exception cref="FormatException">某一份清单不是合法 JSON。</exception>
    /// <remarks>
    /// <b>五步的顺序是契约。</b> ① 读 profile 那份**可选**清单（它同时喂给
    /// <c>localPackageNames</c> 与 profile 范围两处，读两次会得到两份不同的东西）；
    /// ② 安装范围（它先占位，profile 范围因此不可能顶掉一个安装自带的包）；
    /// ③ <c>localPackageNames</c>（与 ② 无关：它判的是"profile 自己的 node_modules 里有没有"）；
    /// ④ profile 范围（拿 ② 的结果当保留集）；⑤ 链接根。最后按"安装范围在前"拼装。
    /// </remarks>
    public static ProfileRuntimeResolution CreateRuntimeResolution(
        string installAnchor,
        string runtimeVersion,
        Profile? profile = null,
        string? home = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(installAnchor);
        ArgumentException.ThrowIfNullOrEmpty(runtimeVersion);

        var resolvedHome = home ?? HomePath.ResolveDshHome();
        var profilesDir = Path.Join(resolvedHome, ProfileLayout.ProfilesDirectoryName);
        var manifest = ReadOptionalProfileManifest(profile);

        var installation = CollectInstallationScopePackages(installAnchor, SkippedNames(profile));
        var profileDeclarers = new Dictionary<string, string>(StringComparer.Ordinal);
        var profileVersions = new Dictionary<string, string?>(StringComparer.Ordinal);
        IReadOnlyList<string> localPackageNames = profile is null
            ? []
            : InstalledProfilePackageNames(profile, manifest);
        var profilePackages = profile is null
            ? new OrderedDictionary<string, string>(StringComparer.Ordinal)
            : CollectProfileScopePackages(
                profile, installation.PackageNames, profileDeclarers, profileVersions);
        IReadOnlyList<LinkedRoot> linkedRoots = profile is null
            ? []
            : LinkedProfileRoots(profile, profilesDir);

        var entries = new List<RuntimeResolutionEntry>(
            installation.PackageDirs.Count + profilePackages.Count);
        foreach (var pair in installation.PackageDirs)
        {
            entries.Add(new RuntimeResolutionEntry(
                pair.Key,
                pair.Value,
                installation.Versions.TryGetValue(pair.Key, out var version) ? version : null,
                installation.Declarers[pair.Key],
                ResolutionScope.Installation));
        }

        foreach (var pair in profilePackages)
        {
            entries.Add(new RuntimeResolutionEntry(
                pair.Key,
                pair.Value,
                profileVersions.TryGetValue(pair.Key, out var version) ? version : null,
                profileDeclarers[pair.Key],
                ResolutionScope.Profile));
        }

        return new ProfileRuntimeResolution(
            installAnchor,
            runtimeVersion,
            resolvedHome,
            new RuntimeResolution(profilesDir, profile?.Dir, localPackageNames, entries, linkedRoots));
    }

    /// <summary>把一个**已存在**的路径按载体文件系统规范化（上游 <c>realModuleDirectory</c>）。</summary>
    /// <param name="path">要规范化的路径。</param>
    /// <returns>规范化之后的绝对路径。</returns>
    /// <exception cref="System.IO.DirectoryNotFoundException">路径不存在。</exception>
    /// <remarks>
    /// <para>
    /// <b>"不存在"必须抛，不能退化成"爬到最近的存在祖先"。</b> 上游的
    /// <c>realpathSync.native</c> 对不存在的路径抛 <c>ENOENT</c>，而两个调用方都靠这个 code
    /// 区分"还没物化/悬空"与"主机文件系统出故障"：<c>profiles</c> 树还没建时目录里不可能有链接、
    /// 悬空链接不是 Node 能装载的包。用 <see cref="HomePath.CanonicalizeWatchPath"/> 直接顶替
    /// 会把这两条都变成"合法路径"，于是 <c>linkedProfileRoots</c> 会开始报告一些不存在的根。
    /// </para>
    /// <para>
    /// <b>一处已知差（<c>C190</c>）：两个载体合一。</b> 上游按 <c>process.pkg</c> 分叉成
    /// <c>realpathSync</c> 与 <c>realpathSync.native</c>（打包后 pkg 的虚拟文件系统不接受
    /// 原生的那次系统调用）。C# 这边没有第二个载体，只有一条实现。
    /// </para>
    /// <para>
    /// <b>"不存在"用异常类型说话，不用字符串。</b> 上游判 <c>error.code === 'ENOENT'</c>；
    /// 本仓让本方法只抛 <see cref="System.IO.DirectoryNotFoundException"/>，调用方据此判。
    /// 其它 IO 故障照上游的想法原样上抛——那些是主机的问题，不该被当成"没有"。
    /// </para>
    /// </remarks>
    internal static string RealModuleDirectory(string path)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);

        // `Directory.Exists` / `File.Exists` 都跟随链接：一条悬空链接两个都是 false，
        // 于是这里抛出的正是上游 realpath 在那种形状上抛的 ENOENT。
        if (!Directory.Exists(path) && !File.Exists(path))
        {
            throw new DirectoryNotFoundException(
                $"ENOENT: no such file or directory, realpath '{path}'");
        }

        return HomePath.CanonicalizeWatchPath(path);
    }

    /// <summary>upstream <c>dirname(anchor)</c> 规范化之后再拼回 <c>basename(anchor)</c>。</summary>
    private static string CanonicalAnchor(string anchor)
    {
        var full = Path.GetFullPath(anchor);
        return Path.Join(RealModuleDirectory(Path.GetDirectoryName(full)!), Path.GetFileName(full));
    }

    /// <summary>读一份普通包清单（上游 <c>readPackageManifest</c>：裸 <c>JSON.parse</c>，不校验）。</summary>
    private static IReadOnlyDictionary<string, object?> ReadPackageManifest(string anchor) =>
        // `JSON.parse(...) as ProfileManifest` 在 TS 里是**不校验**的：根是数组或字符串时
        // 后面每个字段读出来都是 undefined。这里用空表表达同一件事，而不是加一道上游没有的闸门。
        Dsh.Config.JsonConfig.Load(File.ReadAllText(anchor)) as IReadOnlyDictionary<string, object?> ?? Empty;

    private static readonly IReadOnlyDictionary<string, object?> Empty =
        new Dictionary<string, object?>(StringComparer.Ordinal);

    /// <summary>清单里的 <c>name</c>；不是字符串时按"没声明"处理。</summary>
    private static string? ManifestName(IReadOnlyDictionary<string, object?> manifest) =>
        manifest.TryGetValue("name", out var name) && name is string text ? text : null;

    /// <summary>清单里的 <c>version</c>；不是字符串时按"没声明"处理。</summary>
    private static string? ManifestVersion(IReadOnlyDictionary<string, object?> manifest) =>
        manifest.TryGetValue("version", out var version) && version is string text ? text : null;

    /// <summary>可能被 loader 可见插件 import 的依赖名（上游 <c>profileDependencyNames</c>）。</summary>
    /// <remarks>
    /// <b>peers 必须一起算。</b> Service Definition 包（<c>dsh-subprocess</c>、<c>dsh-compaction</c>…）
    /// 是各自实现的 <b>peer</b> 而不是普通依赖，但树外的插件会直接 import 它们；
    /// 只看 <c>dependencies</c> 会让这些包整个从表里消失。
    /// </remarks>
    private static IEnumerable<string> ProfileDependencyNames(IReadOnlyDictionary<string, object?> manifest)
    {
        foreach (var key in DependencyKeys(manifest, "dependencies")) yield return key;
        foreach (var key in DependencyKeys(manifest, "peerDependencies")) yield return key;
    }

    private static IEnumerable<string> DependencyKeys(
        IReadOnlyDictionary<string, object?> manifest,
        string field)
    {
        if (!manifest.TryGetValue(field, out var value)
            || value is not IReadOnlyDictionary<string, object?> map)
        {
            yield break;
        }

        foreach (var key in map.Keys) yield return key;
    }

    /// <summary>被跳过的 bundle 的包名集合。</summary>
    private static HashSet<string> SkippedNames(Profile? profile)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        if (profile is null) return names;

        foreach (var skipped in profile.SkippedBundles) names.Add(skipped.PackageName);
        return names;
    }

    /// <summary>安装范围：从安装锚点 BFS 一遍，得到"每个 profile 都能拿到"的那些包。</summary>
    private static InstallationScope CollectInstallationScopePackages(
        string installAnchor,
        IReadOnlySet<string> skippedBundles)
    {
        // 真实的声明路径：workspace 把包链在 node_modules 下面时，拿链接路径去解析会让
        // 后续的 `packageDirFromAnchor` 走上不同的祖先链。
        var canonicalAnchor = CanonicalAnchor(installAnchor);
        var appManifest = ReadPackageManifest(canonicalAnchor);
        var links = new OrderedDictionary<string, string>(StringComparer.Ordinal);
        var declarers = new Dictionary<string, string>(StringComparer.Ordinal);
        var versions = new Dictionary<string, string?>(StringComparer.Ordinal);

        if (ManifestName(appManifest) is { } appName)
        {
            // **目录**留着调用方给的拼写（`dirname(installAnchor)`），只有那份**清单**走规范路径：
            // CLI 的锚点来自 `import.meta.url`（本来就真实），Desktop Host 的来自运行时目录（不是链接）。
            links[appName] = Path.GetDirectoryName(Path.GetFullPath(installAnchor))!;
            declarers[appName] = canonicalAnchor;
            versions[appName] = ManifestVersion(appManifest);
        }

        // BFS；visited 集合就是 links 自己（先解析到的胜出，等于 Node 的 nearest-wins）。
        var queue = new Queue<Pending>();
        queue.Enqueue(new Pending(canonicalAnchor, appManifest));
        while (queue.Count > 0)
        {
            var next = queue.Dequeue();
            foreach (var dep in ProfileDependencyNames(next.Manifest))
            {
                if (links.ContainsKey(dep)) continue;

                var dir = BundleResolver.PackageDirFromAnchor(next.Anchor, dep);
                // 声明了却没装的依赖不可能是一个 loader 可见的插件：跳过它，不要让整次启动失败。
                if (dir is null) continue;

                // 注意这一行在 try **外面**（上游同）：`realModuleDirectory` 抛的是主机故障。
                var manifestPath = Path.Join(RealModuleDirectory(dir), ProfileLayout.ManifestFileName);

                IReadOnlyDictionary<string, object?> dependencyManifest;
                try
                {
                    // 被跳过的那几个 bundle 读的是 **profile 清单**而不是普通清单：
                    // 它坏掉的原因正是 profile 清单里的那一段，用普通路径再读一次只会再坏一次。
                    dependencyManifest = skippedBundles.Contains(dep)
                        ? ProfileManifest.Read("dsh", dir)
                        : ReadPackageManifest(manifestPath);
                }
                catch (Exception) when (skippedBundles.Contains(dep))
                {
                    // 跳过它自己，而不是把整个 profile 打成一片空白。
                    continue;
                }

                links[dep] = dir;
                declarers[dep] = next.Anchor;
                versions[dep] = ManifestVersion(dependencyManifest);
                queue.Enqueue(new Pending(manifestPath, dependencyManifest));
            }
        }

        return new InstallationScope(
            new HashSet<string>(links.Keys, StringComparer.Ordinal), links, declarers, versions);
    }

    /// <summary>为每个依赖名收集**第一个**可解析到的包目录（上游 <c>dependencyClosure</c>）。</summary>
    /// <param name="anchors">若干个包的 <c>package.json</c> 绝对路径（bundle 根）。</param>
    /// <param name="reserved">已经由安装范围占掉的包名（同时充当 BFS 的初始 visited）。</param>
    /// <param name="declarers">可选：记录"谁声明了它"。</param>
    /// <param name="versions">可选：记录清单声明的版本。</param>
    private static OrderedDictionary<string, string> DependencyClosure(
        IReadOnlyList<string> anchors,
        IReadOnlySet<string> reserved,
        IDictionary<string, string>? declarers,
        IDictionary<string, string?>? versions)
    {
        var links = new OrderedDictionary<string, string>(StringComparer.Ordinal);
        // `new Set(reserved)`——**拷贝**：保留集里的名字不进结果表，但也不许被再次解析。
        var visited = new HashSet<string>(reserved, StringComparer.Ordinal);

        foreach (var anchor in anchors)
        {
            var canonicalAnchor = CanonicalAnchor(anchor);
            var manifest = ReadPackageManifest(canonicalAnchor);
            if (ManifestName(manifest) is not { } rootName)
            {
                // 上游 `if (manifest.name === undefined) continue`：**这个锚点整棵子树都不走**。
                continue;
            }

            if (!visited.Contains(rootName))
            {
                visited.Add(rootName);
                links[rootName] = Path.GetDirectoryName(canonicalAnchor)!;
                if (declarers is not null) declarers[rootName] = canonicalAnchor;
                if (versions is not null) versions[rootName] = ManifestVersion(manifest);
            }

            // 同名包被保留下来之后**仍然要遍历它的依赖**：显式 bundle 根就是这样把
            // 自己 node_modules 里那份同名的另一份包带进来的。
            var queue = new Queue<Pending>();
            queue.Enqueue(new Pending(canonicalAnchor, manifest));
            while (queue.Count > 0)
            {
                var next = queue.Dequeue();

                // Service Provider 包常常把 Service Definition 当作 peer 暴露。
                foreach (var dep in ProfileDependencyNames(next.Manifest))
                {
                    if (visited.Contains(dep)) continue;

                    var dir = BundleResolver.PackageDirFromAnchor(next.Anchor, dep);
                    if (dir is null) continue;

                    visited.Add(dep);
                    links[dep] = dir;
                    if (declarers is not null) declarers[dep] = next.Anchor;

                    var manifestPath = Path.Join(RealModuleDirectory(dir), ProfileLayout.ManifestFileName);
                    var dependencyManifest = ReadPackageManifest(manifestPath);
                    if (versions is not null) versions[dep] = ManifestVersion(dependencyManifest);
                    queue.Enqueue(new Pending(manifestPath, dependencyManifest));
                }
            }
        }

        return links;
    }

    /// <summary>profile 范围：选中的 bundle 带进来、而安装范围没有供给的那些包。</summary>
    private static OrderedDictionary<string, string> CollectProfileScopePackages(
        Profile profile,
        IReadOnlySet<string> installationPackageNames,
        IDictionary<string, string>? declarers,
        IDictionary<string, string?>? versions)
    {
        var bundleAnchors = new List<string>();
        foreach (var layer in profile.Layers)
        {
            if (installationPackageNames.Contains(layer.PackageName)) continue;
            bundleAnchors.Add(Path.Join(layer.PackageDir, ProfileLayout.ManifestFileName));
        }

        var bundleLinks = DependencyClosure(
            bundleAnchors, installationPackageNames, declarers, versions);

        // **把每个选中 bundle 自己删掉**：它要么已经在安装范围里，要么本身就是这一层——
        // 它不是一个"由 profile 供给的依赖"。
        foreach (var layer in profile.Layers) bundleLinks.Remove(layer.PackageName);
        return bundleLinks;
    }

    /// <summary>读 profile 自己那份清单；合成 profile 没有盘上清单，所以**缺席是合法的**。</summary>
    private static IReadOnlyDictionary<string, object?>? ReadOptionalProfileManifest(Profile? profile)
    {
        if (profile is null) return null;

        try
        {
            return ReadPackageManifest(Path.Join(profile.Dir, ProfileLayout.ManifestFileName));
        }
        catch (Exception error) when (error is DirectoryNotFoundException or FileNotFoundException)
        {
            // 只有 ENOENT 算"没有这一层"（与 `C181` 同一条规矩）。其余 IO 故障照抛。
            return null;
        }
    }

    /// <summary>profile 自己 <c>node_modules</c> 里真的装着的直接依赖名。</summary>
    /// <remarks>
    /// <b>这里**不去重**，上游也不去重。</b> 一个名字同时出现在 <c>dependencies</c> 与
    /// <c>peerDependencies</c> 里时，上游的 <c>[...keys, ...keys].filter(...)</c> 会给它两行。
    /// 照抄：这个列表会被拿去决定"哪些包不需要拦截"，重复项在那里没有后果，
    /// 但它是一个**外露的形状**，两边不一样就没法逐项对。
    /// </remarks>
    private static IReadOnlyList<string> InstalledProfilePackageNames(
        Profile profile,
        IReadOnlyDictionary<string, object?>? manifest)
    {
        if (manifest is null) return [];

        var names = new List<string>();
        foreach (var name in ProfileDependencyNames(manifest))
        {
            if (File.Exists(Path.Join(profile.Dir, "node_modules", name, ProfileLayout.ManifestFileName)))
            {
                names.Add(name);
            }
        }

        return names;
    }

    /// <summary>profile 的 <c>node_modules</c> 里指向**外部**目录的那些链接（上游 <c>linkedProfileRoots</c>）。</summary>
    /// <remarks>
    /// <para>
    /// <b>两个目录必须排除：共享的 <c>profiles</c> 树与 profile 自己。</b> 指进这两处的链接是
    /// **投影**，不是外部根——把它们当成根，拦截层会在同一个位置再挂一层映射。
    /// </para>
    /// <para>
    /// <b><c>profiles</c> 树还没物化时不能抛。</b> 一个一次都没装过插件的 home 里没有
    /// <c>profiles/node_modules</c>，这正是绝大多数首次启动的形状；上游对那一次 <c>realpath</c>
    /// 的 ENOENT 退化成 `resolve(profilesDir)`，继续往下判。
    /// </para>
    /// </remarks>
    private static IReadOnlyList<LinkedRoot> LinkedProfileRoots(Profile profile, string profilesDir)
    {
        var modules = Path.Join(profile.Dir, "node_modules");
        var links = ProfileLoader.SymlinksUnder(modules);
        if (links.Count == 0) return [];

        string tree;
        try
        {
            tree = RealModuleDirectory(profilesDir) + Path.DirectorySeparatorChar;
        }
        catch (DirectoryNotFoundException)
        {
            tree = Path.GetFullPath(profilesDir) + Path.DirectorySeparatorChar;
        }

        var excludedTrees = new[]
        {
            tree,
            RealModuleDirectory(profile.Dir) + Path.DirectorySeparatorChar,
        };

        var roots = new List<LinkedRoot>();
        foreach (var linkPath in links)
        {
            string realPath;
            try
            {
                realPath = RealModuleDirectory(linkPath);
            }
            catch (DirectoryNotFoundException)
            {
                // 悬空链接不是 Node 能从 profile 装载到的包。
                continue;
            }

            var excluded = false;
            foreach (var prefix in excludedTrees)
            {
                if (!InsideExcludedTree(realPath, prefix)) continue;
                excluded = true;
                break;
            }

            if (excluded || !Directory.Exists(realPath)) continue;

            roots.Add(new LinkedRoot(RelativeLinkName(modules, linkPath), realPath));
        }

        // ⚠️ 已知差（`C190`）：上游是 `localeCompare`（ICU 排序规则，标点是可忽略的变体权重），
        // 本仓是序号比较。`@scope/x` 与 `abc` 在两边会排出不同的先后。全仓开
        // `InvariantGlobalization`，所以这里连"用不变文化顶一下"都做不到——只能选一种并登记。
        roots.Sort((left, right) => string.CompareOrdinal(left.Name, right.Name));
        return roots;
    }

    /// <summary>
    /// <paramref name="realPath"/> 是否就是 <paramref name="treeWithSeparator"/> 那个目录、或位于它下面。
    /// </summary>
    /// <remarks>
    /// 上游的写法是 `realPath + sep === prefix || realPath.startsWith(prefix)`，而 <c>prefix</c>
    /// 自带尾分隔符——所以"相等"那一支其实比的是**去掉尾分隔符的那个目录名**。
    /// 写成 <c>StartsWith(tree)</c> 会把 <c>/a/profiles2</c> 误判成 <c>/a/profiles</c> 的子目录。
    /// </remarks>
    private static bool InsideExcludedTree(string realPath, string treeWithSeparator) =>
        string.Equals(realPath + Path.DirectorySeparatorChar, treeWithSeparator, StringComparison.Ordinal)
        || realPath.StartsWith(treeWithSeparator, StringComparison.Ordinal);

    /// <summary><c>node_modules</c> 到链接的相对路径，分隔符一律写 <c>/</c>（含 scope 名）。</summary>
    private static string RelativeLinkName(string modules, string linkPath)
    {
        var relative = Path.GetRelativePath(modules, linkPath);
        return relative
            .Replace(Path.DirectorySeparatorChar, '/')
            .Replace(Path.AltDirectorySeparatorChar, '/');
    }

    /// <summary>BFS 队列里的一项：一个锚点路径，和从它读出来的清单。</summary>
    private readonly record struct Pending(string Anchor, IReadOnlyDictionary<string, object?> Manifest);

    /// <summary>安装范围的四个投影（上游那个匿名返回类型）。</summary>
    private sealed record InstallationScope(
        IReadOnlySet<string> PackageNames,
        OrderedDictionary<string, string> PackageDirs,
        Dictionary<string, string> Declarers,
        Dictionary<string, string?> Versions);
}
