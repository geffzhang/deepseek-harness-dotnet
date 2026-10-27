namespace Dsh.Boot.AppBoot;

using Dsh.Config;
using Dsh.HomePaths;
using Dsh.Loader;

/// <summary>一个被选中的 bundle 没能贡献出层，以及原因（上游 <c>SkippedBundle</c>）。</summary>
/// <param name="PackageName">来自 <c>dsh.profile.bundles</c> 的包名。</param>
/// <param name="Reason">解析、清单、兼容性判定或补丁加载的失败描述。</param>
public sealed record SkippedBundle(string PackageName, string Reason);

/// <summary>一个解析成功、能贡献补丁的 bundle 层（上游 <c>ProfileLayer</c>）。</summary>
/// <remarks>
/// <b>四个字段一起构成"这一层是什么"，缺一个都不足以复盘。</b>
/// <c>PackageDir</c> 是**解析到的**目录（两个锚点里先命中的那个），
/// <c>PatchPaths</c> 是它声明的补丁文件按应用顺序，<c>Patches</c> 是那些文件拍平后的补丁列表——
/// 最后一个才真正参与合成，前三个是"为什么是这个结果"的唯一证据。
/// </remarks>
public sealed class ProfileLayer
{
    /// <summary>造一层。</summary>
    /// <param name="packageName">bundle 的包名。</param>
    /// <param name="packageDir">解析到的 bundle 包绝对目录。</param>
    /// <param name="patchPaths">补丁文件的绝对路径，按应用顺序。</param>
    /// <param name="patches">各文件解析出来的补丁，按应用顺序拍平。</param>
    public ProfileLayer(
        string packageName,
        string packageDir,
        IReadOnlyList<string> patchPaths,
        IReadOnlyList<PatchOptions> patches)
    {
        ArgumentException.ThrowIfNullOrEmpty(packageName);
        ArgumentException.ThrowIfNullOrEmpty(packageDir);
        ArgumentNullException.ThrowIfNull(patchPaths);
        ArgumentNullException.ThrowIfNull(patches);

        PackageName = packageName;
        PackageDir = packageDir;
        PatchPaths = patchPaths;
        Patches = patches;
    }

    /// <summary>bundle 的包名。</summary>
    public string PackageName { get; }

    /// <summary>解析到的 bundle 包绝对目录。</summary>
    public string PackageDir { get; }

    /// <summary>补丁文件的绝对路径，按应用顺序。</summary>
    public IReadOnlyList<string> PatchPaths { get; }

    /// <summary>各文件解析出来的补丁，按应用顺序拍平。</summary>
    public IReadOnlyList<PatchOptions> Patches { get; }
}

/// <summary>装好的 profile：解析成功的 bundle 层 ＋ 用户自己那一层（上游 <c>Profile</c>）。</summary>
/// <remarks>
/// <para>
/// <b><see cref="Patches"/> 为空有两种原因，必须分开看。</b> 一种是文件不存在（没有用户层，
/// 合法）；另一种是 <see cref="ProfileLoader.LoadProfileDirectory"/> 被要求跳过用户层
/// （<c>userLayer: false</c>，给只关心 bundle 的消费者用）。两者都表现为空列表——
/// 上游就是这么定的，因此调用方不能拿"空"当"文件坏了"。
/// </para>
/// <para>
/// <b><see cref="SkippedBundles"/> 是数据，不是日志。</b> 加载过程**一个字都不打印**；
/// 每个跳过的 bundle 记在这里，由启动器每个进程报一次
/// （<see cref="ProfileLoader.ReportSkippedBundles"/>）。这样同一个 profile 在一次启动里被
/// 加载多次（读配置、探能力、真装载）时，用户不会看到三遍同样的告警。
/// </para>
/// </remarks>
public sealed class Profile
{
    /// <summary>造一个装好的 profile。</summary>
    /// <param name="name">profile 名（目录的 <c>basename</c>）。</param>
    /// <param name="dir">profile 目录的绝对路径。</param>
    /// <param name="layers">bundle 层，按 <c>dsh.profile.bundles</c> 顺序。</param>
    /// <param name="patchPath">profile 自己那份补丁文件的绝对路径（**不论存不存在**都有值）。</param>
    /// <param name="patches">profile 自己的补丁；文件缺席或跳过用户层时为空。</param>
    /// <param name="skippedBundles">没能贡献层的 bundle，按选中顺序。</param>
    public Profile(
        string name,
        string dir,
        IReadOnlyList<ProfileLayer> layers,
        string patchPath,
        IReadOnlyList<PatchOptions> patches,
        IReadOnlyList<SkippedBundle> skippedBundles)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentException.ThrowIfNullOrEmpty(dir);
        ArgumentNullException.ThrowIfNull(layers);
        ArgumentException.ThrowIfNullOrEmpty(patchPath);
        ArgumentNullException.ThrowIfNull(patches);
        ArgumentNullException.ThrowIfNull(skippedBundles);

        Name = name;
        Dir = dir;
        Layers = layers;
        PatchPath = patchPath;
        Patches = patches;
        SkippedBundles = skippedBundles;
    }

    /// <summary>profile 名（它目录的 <c>basename</c>）。</summary>
    public string Name { get; }

    /// <summary>profile 目录的绝对路径。</summary>
    public string Dir { get; }

    /// <summary>bundle 层，按 <c>dsh.profile.bundles</c> 顺序。</summary>
    public IReadOnlyList<ProfileLayer> Layers { get; }

    /// <summary>profile 自己那份补丁文件的绝对路径（**不论存不存在**都有值）。</summary>
    public string PatchPath { get; }

    /// <summary>profile 自己的补丁；文件缺席或跳过用户层时为空。</summary>
    public IReadOnlyList<PatchOptions> Patches { get; }

    /// <summary>没能贡献层的 bundle，按选中顺序。</summary>
    public IReadOnlyList<SkippedBundle> SkippedBundles { get; }
}

/// <summary>
/// 装载一个 profile 目录（上游 <c>profile.ts</c> 的 <c>loadProfileDirectory</c> / <c>loadProfile</c>
/// / <c>reportSkippedBundles</c> / <c>removeLinkProjections</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>这一层自己不解析包，也不判兼容性。</b> 它只做四件编排：把
/// <c>dsh.profile.bundles</c> 的每一项换成"两个锚点里先命中的那个包目录"
/// （<see cref="BundleResolver"/>）、把包声明的补丁文件读成补丁列表
/// （<see cref="PatchDocument.LoadOverlay"/>）、用 profile 自己的豁免表判它能不能跑
/// （<see cref="ProfileCompatibility"/> ＋ <see cref="PluginCompatibility"/>）、
/// 最后把失败的那些**收进数据**而不是抛出去。真正的算法都在被调的那几处。
/// </para>
/// <para>
/// <b>三种失败的去处不一样，这是本层最容易被改错的地方：</b>
/// ① **某个 bundle** 解析不到 / 清单坏 / 不是 bundle / 补丁读不了或解析不了 / 兼容性不满足
/// ——**跳过它**，其余照装，理由进 <see cref="Profile.SkippedBundles"/>；
/// ② **profile 自己的清单**读不了或坏 —— 抛（没有清单就没有 profile）；
/// ③ **profile 自己的补丁文件**读不了或坏 —— 抛（用户手写的东西出错必须让他知道）。
/// 把 ② ③ 也收进 <c>SkippedBundles</c> 就会让"清单是 `{`"变成"这个 profile 什么都没有"，
/// 而启动器会带着一个空树继续跑。
/// </para>
/// <para>
/// <b>没有任何一步写盘。</b> 唯一的例外是两条"归一化"：退役 bundle 从列表里删掉
/// （<see cref="ProfileManifest.DropRetiredBundles"/>）、安装方拥有的 headless 元组改回出厂模板
/// （<see cref="ProfileManifest.NormalizeShippedProfile"/>）——它们**只在真的改到了**才写回，
/// 且只在 <see cref="LoadProfile"/> 这条"按名字打开"的路径上发生。按目录打开的
/// <see cref="LoadProfileDirectory"/> 只做退役 bundle 那一条（上游就是这样：应用方拥有的
/// profile 不参与模板归一化）。
/// </para>
/// </remarks>
public static class ProfileLoader
{
    /// <summary>链接后端（dsh 0.1.5 那几版）往 profile 里投的包，放在这个目录下。</summary>
    private const string LinkProjectionDirectory = ".dsh-module-fallback";

    /// <summary>按目录装载一个已经初始化好的 profile（上游 <c>loadProfileDirectory</c>）。</summary>
    /// <param name="binName">诊断前缀（上游是 <c>dsh</c>）。</param>
    /// <param name="dir">profile 包的绝对目录。</param>
    /// <param name="installAnchor">拥有这个 profile 的 dsh 应用的 <c>package.json</c> 绝对路径。</param>
    /// <param name="runtimeVersion">正在跑的 DSH 版本，用于判每个 bundle 自己的 dsh 要求。
    /// 上游是 <c>getDshRuntimeVersion()</c>，本仓由调用方给（同 <see cref="PluginCompatibility.Evaluate"/>，见 <c>C183</c>）。</param>
    /// <param name="userLayer">是否读 profile 自己的 <c>cordis.patch.yml</c>；
    /// <see langword="false"/> 给"只要 bundle"的消费者用（<c>--dump-default-config</c>、恢复性诊断），
    /// 这样一份坏的用户层不会让它们全盘失败。</param>
    /// <returns>装好的 profile。</returns>
    /// <exception cref="InvalidOperationException">profile 清单读不了或形状不对。</exception>
    /// <exception cref="FormatException">profile 自己的补丁文件不是合法的补丁列表。</exception>
    /// <remarks>
    /// <b>退役 bundle 先删再读列表。</b> 上游的顺序是 <c>dropRetiredBundles(dir, readProfileManifest(...))</c>
    /// ——读一次、删一次（删到了才写回）、然后**用返回的那份**当作后续的清单。少了最后半步，
    /// 一个刚删掉退役 bundle 的 profile 在**这一次**启动里仍会去解析那个已经不存在的包，
    /// 于是每次都多一条"skipping profile bundle"的告警。
    /// </remarks>
    public static Profile LoadProfileDirectory(
        string binName,
        string dir,
        string installAnchor,
        string runtimeVersion,
        bool userLayer = true)
    {
        ArgumentException.ThrowIfNullOrEmpty(binName);
        ArgumentException.ThrowIfNullOrEmpty(dir);
        ArgumentException.ThrowIfNullOrEmpty(installAnchor);
        ArgumentException.ThrowIfNullOrEmpty(runtimeVersion);

        var manifest = ProfileManifest.DropRetiredBundles(dir, ProfileManifest.Read(binName, dir));
        var bundles = ProfileManifest.Bundles(manifest);
        var layers = new List<ProfileLayer>(bundles.Count);
        var skipped = new List<SkippedBundle>();

        // 一个 bundle 都没有时**不去碰**豁免文件（上游同一个短路）：没有要判的东西，
        // 也就没有理由去读一份可能被用户改坏的文件。
        var exemptions = bundles.Count == 0
            ? new System.Collections.Generic.OrderedDictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal)
            : ProfileCompatibility.ReadVersionExemptions(dir);

        foreach (var packageName in bundles)
        {
            try
            {
                layers.Add(LoadLayer(binName, packageName, installAnchor, dir, runtimeVersion, exemptions));
            }
            catch (Exception error)
            {
                // 上游是 `catch (error) { skippedBundles.push(...) }`——**什么都收**。
                // 这里必须一样宽：一个 bundle 的清单是 `{`、补丁是 `[invalid`、包根本没装，
                // 都只该让**它自己**缺席。
                skipped.Add(new SkippedBundle(packageName, Describe(error)));
            }
        }

        var patchPath = Path.Join(dir, ProfileLayout.PatchFileName);
        var patches = userLayer && File.Exists(patchPath)
            ? PatchDocument.LoadOverlay(binName, patchPath)
            : [];

        return new Profile(
            ProfileNames.BaseName(dir), dir, layers, patchPath, patches, skipped);
    }

    /// <summary>按名字装载 $DSH_HOME/profiles/&lt;name&gt;（上游 <c>loadProfile</c>）。</summary>
    /// <param name="binName">诊断前缀。</param>
    /// <param name="name">profile 名。</param>
    /// <param name="installAnchor">dsh 应用的 <c>package.json</c> 绝对路径（第一个解析锚点）。</param>
    /// <param name="runtimeVersion">正在跑的 DSH 版本（见 <see cref="LoadProfileDirectory"/>）。</param>
    /// <param name="home">harness home；为空时取 <see cref="HomePath.ResolveDshHome"/>。</param>
    /// <param name="userLayer">是否读 profile 自己的补丁层。</param>
    /// <returns>装好的 profile。</returns>
    /// <exception cref="InvalidOperationException">profile 不存在且名字不是出厂模板。</exception>
    /// <remarks>
    /// <para>
    /// <b>只有出厂模板会被自动初始化。</b> <c>custom</c> 这种名字目录不存在时**抛**
    /// （提示用 <c>dsh plugin --profile custom add &lt;package&gt;</c>），而不是悄悄建一个空 profile——
    /// 后者会让一个拼错的名字看起来"能用"，然后一路跑到"没有挂载任何东西"的怪状态。
    /// </para>
    /// <para>
    /// <b>顺序是契约：初始化 → 清链接投影 → 归一化 → 按目录装载。</b>
    /// <c>removeLinkProjections</c> 必须在装载**之前**：旧链接后端投影出来的包会让
    /// bundle 从错误的位置解析到（profile 里那份副本顶掉安装里那份，正是两锚点顺序要防的事）。
    /// 归一化必须在装载之前，否则这一次启动仍会用旧元组去解析。
    /// </para>
    /// </remarks>
    public static Profile LoadProfile(
        string binName,
        string name,
        string installAnchor,
        string runtimeVersion,
        string? home = null,
        bool userLayer = true)
    {
        ArgumentException.ThrowIfNullOrEmpty(binName);
        ArgumentNullException.ThrowIfNull(name);
        ArgumentException.ThrowIfNullOrEmpty(installAnchor);
        ArgumentException.ThrowIfNullOrEmpty(runtimeVersion);

        var dir = ProfileLayout.ResolveProfileDir(name, home);
        if (!File.Exists(Path.Join(dir, ProfileLayout.ManifestFileName)))
        {
            if (!ProfileLayout.Templates.TryGetValue(name, out var template))
            {
                throw new InvalidOperationException(
                    $"{binName}: profile {JsJsonText.Quote(name)} does not exist; "
                    + $"create it with 'dsh plugin --profile {name} add <package>'");
            }

            ProfileLayout.InitProfile(dir, template);
        }

        RemoveLinkProjections(dir);
        ProfileManifest.NormalizeShippedProfile(name, dir, ProfileManifest.Read(binName, dir));

        return LoadProfileDirectory(binName, dir, installAnchor, runtimeVersion, userLayer);
    }

    /// <summary>把每个被跳过的 bundle 报一次（上游 <c>reportSkippedBundles</c>）。</summary>
    /// <param name="binName">诊断前缀。</param>
    /// <param name="profile">装好的 profile。</param>
    /// <param name="sink">去处；启动器传 <see cref="Console.Error"/>。</param>
    /// <remarks>
    /// <b>加载不打印，报告是单独一次动作。</b> 上游把它拆开是因为同一个 profile 在一次启动里
    /// 会被加载多次（派生 flag、<c>--dump-config</c>、真装载），把 <c>write</c> 埋在加载里就会
    /// 打印三遍。本仓把去处做成参数还有第二个好处：判据不需要抢 <c>Console.Error</c>
    /// （那条规定是"改 <c>Console.SetError</c> 的用例不许并行"）。
    /// </remarks>
    public static void ReportSkippedBundles(string binName, Profile profile, TextWriter sink)
    {
        ArgumentException.ThrowIfNullOrEmpty(binName);
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(sink);

        foreach (var skipped in profile.SkippedBundles)
        {
            sink.Write(
                $"{binName}: skipping profile bundle {JsJsonText.Quote(skipped.PackageName)}: {skipped.Reason}\n");
        }
    }

    /// <summary>删掉旧链接后端投在 profile 里的包投影（上游 <c>removeLinkProjections</c>）。</summary>
    /// <param name="dir">profile 目录。</param>
    /// <remarks>
    /// <para>
    /// <b>只删"指向 <c>.dsh-module-fallback/node_modules</c> 里面"的那些链接。</b>
    /// 判据是**把链接目标的父目录规范化之后**再比前缀：链接目标可以是相对的、可以绕几个弯，
    /// 只有 realpath 之后才谈得上"在不在里面"。用户自己 <c>npm link</c> 进来的包指向别处，
    /// 一个都不许动。
    /// </para>
    /// <para>
    /// <b>悬空链接要留着。</b> 目标父目录已经不在的链接，上游让 <c>realpath</c> 抛 ENOENT、
    /// 捕获后判"不是我们的投影"，于是**不删**。这一条容易被顺手写成"删不掉就算了"或者
    /// "全都删掉"——前者的后果是不清理，后者的后果是删掉用户的断链（它可能只是网络盘暂时没挂）。
    /// </para>
    /// <para>
    /// <b>本机判据的边界。</b> 这台开发机没有 <c>SeCreateSymbolicLinkPrivilege</c>，
    /// <c>Directory.CreateSymbolicLink</c> **不抛异常但什么也没创建**（§136 起的同一件事）。
    /// 所以"哪些链接该删"这一半在本地零判据，只有"目录不存在就什么都不动"与
    /// "没有 <c>node_modules</c> 时只删那个目录"两半被判到（`C189`）。
    /// </para>
    /// </remarks>
    public static void RemoveLinkProjections(string dir)
    {
        ArgumentException.ThrowIfNullOrEmpty(dir);

        var owned = Path.Join(dir, LinkProjectionDirectory);
        if (!Directory.Exists(owned)) return;

        var ownedModules = Path.Join(owned, "node_modules");
        foreach (var link in SymlinksUnder(Path.Join(dir, "node_modules")))
        {
            if (PointsInto(link, ownedModules)) DeleteLink(link);
        }

        if (Directory.Exists(owned)) Directory.Delete(owned, recursive: true);
    }

    /// <summary>读一层：解析目录 → 读清单 → 判兼容性 → 读补丁。</summary>
    private static ProfileLayer LoadLayer(
        string binName,
        string packageName,
        string installAnchor,
        string profileDir,
        string runtimeVersion,
        IReadOnlyDictionary<string, IReadOnlyList<string>> exemptions)
    {
        var packageDir = BundleResolver.ResolveBundleDir(binName, packageName, installAnchor, profileDir);
        var bundleManifest = ProfileManifest.Read(binName, packageDir);

        // 上游是 `bundleManifest.dsh?.bundle; if (bundle === undefined) throw`。
        // 注意它判的是**缺席**，不是"不是对象"：`"dsh": { "bundle": "./x.yml" }` 那种形状会
        // 一路走到 `bundle.patch`（undefined）再报"patch 必须是路径或路径列表"。
        // 这里把"不是对象"当成空对象，是为了让那句报错一字不差地出现——两种形状跳过的是同一个 bundle，
        // 但**理由**不一样，而理由是要给用户看的。
        if (!ProfileManifest.TryNested(bundleManifest, "dsh", "bundle", out var bundle))
        {
            throw new InvalidOperationException(
                $"{binName}: profile bundle {JsJsonText.Quote(packageName)} declares no dsh.bundle in its package.json");
        }

        // 一个 bundle 不是一行插件，所以这里的准入**不读它自己的 dsh 要求**——读的是它自己的
        // 清单（上游注释就是这个意思：`row admission never reads its own dsh requirements`）。
        var issue = PluginCompatibility.Evaluate(bundleManifest, exemptions, runtimeVersion);
        if (issue is not null && !issue.Exempted)
        {
            throw new InvalidOperationException(PluginCompatibility.Warning(issue));
        }

        var patchPaths = ProfileManifest.BundlePatchPaths(packageDir, bundle);
        var patches = new List<PatchOptions>();
        foreach (var patchPath in patchPaths)
        {
            patches.AddRange(PatchDocument.LoadOverlay(binName, patchPath));
        }

        return new ProfileLayer(packageName, packageDir, patchPaths, patches);
    }

    /// <summary>把一个异常说成"给人看的一句话"，前缀与上游 <c>String(error)</c> 一致。</summary>
    /// <remarks>
    /// <b>这里刻意保留 <c>Error: </c> 前缀（与 `C183` 那几处相反）。</b>
    /// 那一层丢掉前缀是因为消息最终变成**异常消息**；而这里的字符串是**数据**——
    /// 它会被 <see cref="ReportSkippedBundles"/> 原样打到 stderr 上，上游的
    /// <c>String(new Error('...'))</c> 就带这个前缀。丢掉它，跳过任何一个 bundle 的那行字
    /// 都会与上游不同。
    /// </remarks>
    private static string Describe(Exception error) => $"Error: {error.Message}";

    /// <summary>一个 <c>node_modules</c> 下面顶层与 scope 目录里的链接。</summary>
    /// <remarks>
    /// <b>它不是"这一层的私有细节"：</b> <see cref="ProfileResolution"/> 算链接根时用的是同一份
    /// 枚举（上游两个函数在同一个模块里直接共用 <c>symlinksUnder</c>）。拷一份就会有两个
    /// "什么算链接"的答案，而清理与上报必须对同一批对象成立。
    /// </remarks>
    internal static List<string> SymlinksUnder(string modules)
    {
        var links = new List<string>();
        if (!Directory.Exists(modules)) return links;

        foreach (var entry in new DirectoryInfo(modules).EnumerateFileSystemInfos())
        {
            if (entry.LinkTarget is not null)
            {
                links.Add(entry.FullName);
                continue;
            }

            // scope 目录（`@scope`）要往里看一层。判"是目录"必须排除链接：
            // 上游的 `entry.isDirectory()` 是 lstat 语义，指向目录的链接在那里**不是**目录。
            if (!entry.Name.StartsWith('@') || entry is not DirectoryInfo scope) continue;
            foreach (var child in scope.EnumerateFileSystemInfos())
            {
                if (child.LinkTarget is not null) links.Add(child.FullName);
            }
        }

        return links;
    }

    /// <summary>链接是否指进 <paramref name="root"/> 里面。</summary>
    private static bool PointsInto(string link, string root)
    {
        var target = new DirectoryInfo(link).LinkTarget;
        if (target is null) return false;

        // ⚠️ **不能用 `Path.Join`**：它对"第二个参数是绝对路径"不做处理，
        // `Path.Join(@"E:\a", @"E:\c")` 会拼成 `E:\a\E:\c` 这种垃圾，于是 `parent` 不存在、
        // 这里恒定返回 false（链接永远摘不掉）。上游那句是 `path.resolve(dirname(link), target)`，
        // 而 `path.resolve` 在第二个参数是绝对路径时**直接返回它**；等价的 BCL 是
        // `Path.GetFullPath(path, basePath)`（`Path.Combine` 也行，但这一个的语义正好是 resolve）。
        // 这条缺陷从 §146 一直潜伏到 §150：本机此前建不了符号链接，那条判据一直自跳，
        // 链接一旦真建得出来就当场红了。
        var resolved = ResolveLinkTarget(link, target);
        var parent = Path.GetDirectoryName(resolved);
        if (parent is null) return false;

        // 目标父目录不在了 ⇒ 上游 realpath 抛 ENOENT ⇒ 判"不是我们的投影"。
        // 不能拿 `CanonicalizeWatchPath` 顶替：它对缺失后缀会爬回最近的存在祖先再拼回去，
        // 于是"根下面一个还不存在的目录"会被算成"在里面"，而 links 里正是这种悬空形状。
        if (!Directory.Exists(parent)) return false;

        try
        {
            var parentReal = HomePath.CanonicalizeWatchPath(parent);
            var rootReal = HomePath.CanonicalizeWatchPath(root);
            return string.Equals(parentReal, rootReal, StringComparison.Ordinal)
                || parentReal.StartsWith(rootReal + Path.DirectorySeparatorChar, StringComparison.Ordinal);
        }
        catch (IOException)
        {
            // 主机文件系统的其它故障：上游会原样抛出去；这里退化成"不是我们的投影"，
            // 因为下一个动作是**删除**——判不准的时候不动比动错好。
            return false;
        }
    }

    /// <summary>把链接存的目标解析成绝对路径（上游 <c>path.resolve(dirname(link), target)</c>）。</summary>
    /// <param name="link">链接自己的绝对路径。</param>
    /// <param name="target">链接里存的目标（可能是相对，也可能是绝对）。</param>
    /// <returns>绝对路径。</returns>
    /// <remarks>
    /// <para>
    /// <b>单独抽出来是为了让判据不依赖"这台机器能不能建链接"。</b> 原来这段逻辑长在
    /// <see cref="PointsInto"/> 里，而它的唯一判据是一条需要
    /// <c>SeCreateSymbolicLinkPrivilege</c> 的用例——本机建不了链接的那些日子里它一直
    /// <see cref="Assert.Skip"/>，缺陷于是从 §146 活到 §150（链接真的建得出来那天当场红了）。
    /// 抽成纯路径函数之后，两条用例在任何机器上都跑得动。
    /// </para>
    /// <para>
    /// <b>用 <see cref="Path.GetFullPath(string, string)"/> 而不是 <see cref="Path.Join(string, string)"/>。</b>
    /// 后者对"第二个参数是绝对路径"不做任何处理：<c>Path.Join(@"E:\a", @"E:\c")</c> 给
    /// <c>E:\a\E:\c</c>。而 <c>path.resolve</c> 遇到绝对路径会**直接返回它**，
    /// <c>Path.GetFullPath(path, basePath)</c> 正是这个语义。
    /// </para>
    /// </remarks>
    internal static string ResolveLinkTarget(string link, string target) =>
        Path.GetFullPath(target, Path.GetDirectoryName(link) ?? ".");

    /// <summary>删掉链接本身（不是它指向的东西）。</summary>
    private static void DeleteLink(string link)
    {
        // 指向目录的链接要 Directory.Delete（它删的是重解析点，不是目标内容）；
        // File.Delete 对目录链接会失败。
        if (Directory.Exists(link))
        {
            Directory.Delete(link);
        }
        else
        {
            File.Delete(link);
        }
    }
}
