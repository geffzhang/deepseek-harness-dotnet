namespace Dsh.Cli;

using Dsh.Boot.AppBoot;
using Dsh.Config;
using Dsh.HomePaths;

/// <summary>
/// 每个 <c>dsh</c> 表面共用的一段启动前处理（上游 <c>apps/cli/src/profile-boot.ts</c> 的
/// <c>homePatchPath</c> / <c>PROFILE_ROOT_FILENAME</c> / <c>PROFILE_ROOT_CONFIG</c> /
/// <c>initializeProfileFromDefault</c> / <c>prepareProfile</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>这一片只接"能单独落地"的那半边，剩下的按依赖继续切。</b> 上游 353 行的导出面分两类：
/// ① 不碰 cordis 运行时的（本文这一组 ＋ <see cref="ComposeProfile"/>）——它们只读写磁盘上的
/// profile 目录与 argv 里的路径；② <c>runProfile</c>——要 <c>PluginPackages</c>、
/// <c>LaunchEnvironment</c> 与 <c>installProxyFromEnvironment</c> 三个**本仓还没有**的东西
/// （见 <c>05-roadmap.md</c> §148 与 §156）。把一整块当成一个依赖就会挡掉可做的半边，
/// 这正是 §146 那条教训的第二次应用。
/// ⚠️ **§370 时效标注**：上面「三个本仓还没有」是 §146 时点的快照，按 §337 保留作历史。
/// <c>runProfile</c> 已落在 <c>RunProfile.cs</c>，<c>LaunchEnvironment</c> 已由
/// <c>Prepare</c> 挂成服务；§370 又把 <c>composed.Resolution</c> 挂成
/// <c>PluginPackages</c> 服务（只收「挂载并可读」这一支）。
/// 仍缺的是 <c>PluginPackages</c> 完整的 <c>packageOf</c>／<c>replace</c>／<c>refresh</c>
/// 能力面与它依赖的 <c>plugin.ts</c> 包加载器（<c>C220</c>／<c>C229</c> 仍为 <c>gap</c>）。
/// </para>
/// <para>
/// <b>两处"必须每次重算"。</b> <see cref="HomePatchPath"/> 与
/// <see cref="InitializeProfileFromDefault"/> 的默认 <c>home</c> 都是**按调用**解析的，
/// 不是模块加载时算好的常量：<c>$DSH_HOME</c> 可能被启动器或测试在 import 之后才设。
/// 上游在注释里专门写了这一条，本仓照抄——C# 里把 <see cref="HomePath.ResolveDshHome()"/>
/// 塞进 <c>static readonly</c> 字段是同一个陷阱，而且是**静态构造一次就永久错**。
/// </para>
/// </remarks>
public static partial class ProfileBoot
{
    /// <summary>诊断行前缀（上游 <c>const NAME = 'dsh'</c>）。</summary>
    public const string BinName = "dsh";

    /// <summary>profile 目录里那份"空根配置"的文件名。</summary>
    public const string ProfileRootFileName = "cordis.yml";

    /// <summary>
    /// 每个 profile 树都从这份空条目列表开始打补丁。
    /// </summary>
    /// <remarks>
    /// <b>逐字照抄上游</b>（含那三个反引号里的注释与末尾换行）。它同时是"给用户看的说明书"：
    /// 让人知道该改 <c>cordis.patch.yml</c> 而不是这个文件。改字就是改用户可见的输出——
    /// <c>--dump-config</c> 与真启动共用同一个根。
    /// </remarks>
    public const string ProfileRootConfig =
        "# dsh profile root — an empty entry list. The tree is composed as patches:\n"
        + "# each bundle in package.json's dsh.profile.bundles, then cordis.patch.yml, then any\n"
        + "# --patch overlays. Edit cordis.patch.yml, not this file.\n"
        + "[]\n";

    /// <summary>
    /// home 级用户补丁层（<c>$DSH_HOME/cordis.patch.yml</c>），叠在每个 profile 自己那层之上。
    /// </summary>
    /// <param name="home">harness home；为空时现取 <see cref="HomePath.ResolveDshHome"/>。</param>
    /// <returns>绝对路径（**文件可能不存在**）。</returns>
    /// <remarks>
    /// <b>每次调用都重算 home</b>，理由见类型注释。上游那句
    /// "Resolved per call, not at module load" 说的是同一件事。
    /// </remarks>
    public static string HomePatchPath(string? home = null) =>
        Path.Join(home ?? HomePath.ResolveDshHome(), ProfileLayout.PatchFileName);

    /// <summary>
    /// 用一个出厂的模板整份替换指定的自定义 profile。
    /// </summary>
    /// <param name="name">要创建或替换的 profile 名。</param>
    /// <param name="fromDefaultProfile">出厂模板名（<see cref="ProfileLayout.Templates"/> 的键）。</param>
    /// <param name="home">harness home；为空时现取 <see cref="HomePath.ResolveDshHome"/>。</param>
    /// <param name="stderr">"替换成功但暂存删不掉"那条告警的去处；为空时用 <see cref="Console.Error"/>。</param>
    /// <exception cref="InvalidOperationException">模板不认识、目标名是出厂 profile、或目标在两个改名之间被别人重建。</exception>
    /// <exception cref="AggregateException">替换失败且旧目录也搬不回去；消息里带着那个还留着旧 profile 的暂存路径。</exception>
    /// <remarks>
    /// <para>
    /// <b>只拷模板的 bundle 列表。</b> 同名的出厂 profile 里的本地状态（依赖、用户补丁、
    /// <c>node_modules</c>）一个都不读，继承元数据也不落盘——这是一条救急通道，
    /// 产出的必须是"刚 init 出来"的样子。
    /// </para>
    /// <para>
    /// <b>四次盘面动作的顺序就是契约：</b>
    /// ① 在 <c>&lt;profiles&gt;/</c> 下造一个 <c>.&lt;name&gt;.staging-*</c> 暂存目录
    /// （**必须与目标同盘**，否则改名会跨盘拷贝，两步 rename 的原子性就没了）；
    /// ② 在暂存里 <c>new/&lt;name&gt;</c> 造好新 profile；
    /// ③ 旧目标改名进 <c>previous</c>（**不存在算正常**，其余错误照抛）；
    /// ④ 新的改名到目标位置。
    /// 只有在 ④ 成功之后才删暂存——旧目标连同它的依赖与用户补丁一起，是随暂存一起消失的。
    /// </para>
    /// <para>
    /// <b>④ 失败时有两种完全不同的结局，判据是"目标现在在不在"：</b>
    /// 在 ⇒ 有人在这中间重建了目标，**他赢**：把 <c>previous</c> 删掉、报
    /// "was recreated concurrently"；不在 ⇒ 把 <c>previous</c> 搬回去，搬不回去才抛
    /// <see cref="AggregateException"/>（旧 profile 留在暂存里，消息里给出路径）。
    /// 上游注释说得很清楚：Windows 对"目标已被占用"报 <c>EPERM</c> 而不是
    /// <c>EEXIST</c>/<c>ENOTEMPTY</c>，所以**不能靠错误码认并发**，只能看目标的状态。
    /// </para>
    /// <para>
    /// <b>出厂名字段大小写保留。</b> 大小写不敏感的文件系统会把 <c>Web</c> 解析到出厂的
    /// <c>web</c> 目录，于是"替换"会变成"就地重写一个出厂 profile"。这条检查在**任何
    /// 目录创建之前**，所以被拒绝时磁盘上一个字节都没变。
    /// </para>
    /// <para>
    /// <b>模板查找不能走原型链。</b> 上游用 <c>Object.hasOwn</c> 挡住 <c>toString</c> /
    /// <c>constructor</c> 这类名字；本仓的 <see cref="ProfileLayout.Templates"/> 是字典，
    /// 天然不认它们——但这条"天然"必须被用例钉住，否则哪天换成"反射式查找"就悄悄变了
    /// （见 <c>it.each(['unknown','toString'])</c> 那两条）。
    /// </para>
    /// </remarks>
    public static void InitializeProfileFromDefault(
        string name,
        string fromDefaultProfile,
        string? home = null,
        TextWriter? stderr = null)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(fromDefaultProfile);

        // 名字合法性先判（上游 resolveProfileDir 在同一个函数第一行）。
        var dir = ProfileLayout.ResolveProfileDir(name, home);

        if (!ProfileLayout.Templates.TryGetValue(fromDefaultProfile, out var bundles))
        {
            // 上游把**排过序**的候选名逐个 JSON.stringify 再逗号拼起来。
            // 排序是契约的一部分：这条消息会原样打到用户终端上。
            var expected = string.Join(
                ", ",
                ProfileLayout.Templates.Keys
                    .OrderBy(static key => key, StringComparer.Ordinal)
                    .Select(static key => JsJsonText.Quote(key)));
            throw new InvalidOperationException(
                $"{BinName}: unknown default profile {JsJsonText.Quote(fromDefaultProfile)}; "
                + $"expected one of {expected}");
        }

        var shipped = ProfileLayout.Templates.Keys.FirstOrDefault(
            shippedName => string.Equals(shippedName, name, StringComparison.OrdinalIgnoreCase));
        if (shipped is not null)
        {
            throw new InvalidOperationException(
                $"{BinName}: profile {JsJsonText.Quote(name)} names shipped profile {JsJsonText.Quote(shipped)} "
                + "and cannot be a custom profile target; omit --from-default-profile to use it");
        }

        var parent = Path.GetDirectoryName(dir)
            ?? throw new InvalidOperationException($"dsh: profile directory has no parent: {dir}");
        Directory.CreateDirectory(parent);

        // 暂存目录与目标同父，于是两次改名都在同一个卷上。
        var staging = CreateStagingDirectory(parent, name);
        var previous = Path.Join(staging, "previous");
        try
        {
            var fresh = Path.Join(staging, "new", name);
            ProfileLayout.InitProfile(fresh, bundles);

            var moved = false;
            try
            {
                RenameDirectory(dir, previous);
                moved = true;
            }
            catch (Exception error) when (IsMissingSource(error))
            {
                // 目标还不存在（首次创建）：没有旧目录要搬走，继续。
            }

            try
            {
                RenameDirectory(fresh, dir);
            }
            catch (Exception error)
            {
                // 并发赢家的判据是"目标现在在不在"，不是错误码（Windows 报 EPERM）。
                if (Directory.Exists(dir))
                {
                    // 别人的替换已经落地，旧 profile 归它作废。
                    RemoveDirectory(previous);
                    throw new InvalidOperationException(
                        $"{BinName}: profile {JsJsonText.Quote(name)} was recreated concurrently at {dir}",
                        error);
                }

                if (moved)
                {
                    try
                    {
                        RenameDirectory(previous, dir);
                    }
                    catch (Exception restoreError)
                    {
                        // 旧 profile 搬不回去了：它**留在暂存里**，消息里给出那个路径，
                        // 于是用户还能自己捞回去。
                        throw new AggregateException(
                            $"{BinName}: profile replacement failed and {dir} could not be restored from {previous}",
                            error,
                            restoreError);
                    }
                }

                throw;
            }
        }
        catch
        {
            // 还在暂存里（没搬回去）的那份旧 profile 不许被顺手删掉。
            if (!Directory.Exists(previous)) RemoveDirectory(staging);
            throw;
        }

        try
        {
            RemoveDirectory(staging);
        }
        catch (Exception error)
        {
            // 替换已经完成；剩下的只是占地方。
            (stderr ?? Console.Error).Write(
                $"{BinName}: replaced profile {JsJsonText.Quote(name)} but could not remove {staging}: "
                + $"{error.GetType().Name}: {error.Message}\n");
        }
    }

    /// <summary>
    /// 装载 <paramref name="name"/> 这个 profile，并**重写**它的空根配置。
    /// </summary>
    /// <param name="name">profile 名。</param>
    /// <param name="installAnchor">拥有这个 profile 的 dsh 安装的 <c>package.json</c> 绝对路径
    /// （上游是模块级的 <c>INSTALL_ANCHOR</c>，本仓做成参数，见 <c>C192</c>）。</param>
    /// <param name="runtimeVersion">正在跑的 DSH 版本（上游 <c>getDshRuntimeVersion()</c>）。</param>
    /// <param name="userLayer"><see langword="false"/> 时跳过解析 <c>cordis.patch.yml</c>
    /// （<c>--dump-default-config</c> 那条路）。</param>
    /// <param name="fromDefaultProfile">装载之前先用这个出厂模板整份替换 profile。</param>
    /// <param name="home">harness home；为空时现取 <see cref="HomePath.ResolveDshHome"/>。</param>
    /// <param name="binName">诊断前缀；为空时用 <see cref="BinName"/>。</param>
    /// <param name="reportSink">"跳过了哪些 bundle"的去处；为空时用 <see cref="Console.Error"/>。</param>
    /// <returns>装好的 profile。</returns>
    /// <exception cref="InvalidOperationException">显式初始化点名了不认识的模板或出厂目标名。</exception>
    /// <remarks>
    /// <para>
    /// <b>根配置每次都重写。</b> 整个组合都是补丁层，而这个文件之所以必须**在盘上存在**，
    /// 只是因为 vendored Loader 需要一个真实的 include 根来把 <c>baseUrl</c> 锚在 profile 目录上
    /// （<c>--dump-config</c> 锚在同一个文件上，于是两边在同一个基上组合）。
    /// 但 Loader 的树回写（某个插件自拆除时会把当前树持久化）可能把**组合后的行**烤进这个文件，
    /// 下一次启动每个 bundle 的 insert 就会重复一遍。所以不"只在缺失时创建"，而是无条件覆盖。
    /// </para>
    /// <para>
    /// <b>顺序是契约：初始化 → 装载 → 报告 → 写根配置。</b> 报告必须在装载之后（那时才知道
    /// 跳过了谁），写根配置必须在最后（装载期间的归一化可能写清单，但不碰这个文件）。
    /// </para>
    /// </remarks>
    public static Profile PrepareProfile(
        string name,
        string installAnchor,
        string runtimeVersion,
        bool userLayer = true,
        string? fromDefaultProfile = null,
        string? home = null,
        string? binName = null,
        TextWriter? reportSink = null)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentException.ThrowIfNullOrEmpty(installAnchor);
        ArgumentException.ThrowIfNullOrEmpty(runtimeVersion);

        var prefix = binName ?? BinName;
        if (fromDefaultProfile is not null)
        {
            InitializeProfileFromDefault(name, fromDefaultProfile, home);
        }

        var profile = ProfileLoader.LoadProfile(prefix, name, installAnchor, runtimeVersion, home, userLayer);
        ProfileLoader.ReportSkippedBundles(prefix, profile, reportSink ?? Console.Error);
        File.WriteAllText(Path.Join(profile.Dir, ProfileRootFileName), ProfileRootConfig);
        return profile;
    }

    /// <summary>改名：先问接缝，接缝不管才真搬。</summary>
    /// <param name="from">源目录。</param>
    /// <param name="to">目标路径（**必须不存在**）。</param>
    private static void RenameDirectory(string from, string to)
    {
        if (ProfileBootInternals.RenameDirectory?.Invoke(from, to) == true) return;
        Directory.Move(from, to);
    }

    /// <summary>这个改名失败是不是"源不存在"（＝上游的 <c>ENOENT</c>）。</summary>
    /// <param name="error">改名抛出来的异常。</param>
    /// <returns>源不存在。</returns>
    /// <remarks>
    /// 上游判 <c>error.code === 'ENOENT'</c>；.NET 里同一种失败被拆成
    /// <see cref="DirectoryNotFoundException"/> 与 <see cref="FileNotFoundException"/> 两个类型。
    /// <b>其余一律不算</b>——把 <c>IOException</c> 也当"源不在"会让一次真的坏盘变成"目标本来就没有"，
    /// 于是旧 profile 被静默丢掉。
    /// </remarks>
    private static bool IsMissingSource(Exception error) =>
        error is DirectoryNotFoundException or FileNotFoundException;

    /// <summary>造一个 <c>.&lt;name&gt;.staging-*</c> 暂存目录（上游 <c>mkdtempSync</c>）。</summary>
    /// <param name="parent">已存在的父目录（<c>&lt;home&gt;/profiles</c>）。</param>
    /// <param name="name">profile 名（只为让目录名可读）。</param>
    /// <returns>新建的暂存目录绝对路径。</returns>
    /// <exception cref="IOException">试了很多次都没拿到一个没被占用的名字。</exception>
    /// <remarks>
    /// <b><c>Directory.CreateDirectory</c> 不是"独占创建"。</b> 上游 <c>mkdtemp</c> 撞名字会重试，
    /// 而 .NET 的这个 API 在目标已存在时**静默成功**——照字面直译就会把两个进程的暂存合到一个目录里，
    /// 并发竞争那条判据于是变成"两个进程互相删对方的 previous"。所以这里先看名字在不在，
    /// 再建；随机尾巴是 8 位十六进制，撞一次的概率已经小到不必谈，但"看一眼"这半步是契约。
    /// </remarks>
    private static string CreateStagingDirectory(string parent, string name)
    {
        for (var attempt = 0; attempt < 64; attempt++)
        {
            var candidate = Path.Join(
                parent, $".{name}.staging-{Guid.NewGuid().ToString("n")[..8]}");
            if (Directory.Exists(candidate) || File.Exists(candidate)) continue;
            Directory.CreateDirectory(candidate);
            return candidate;
        }

        throw new IOException($"could not create a staging directory for profile '{name}' under {parent}");
    }

    /// <summary>删掉一棵目录树；本来就不在算成功（上游 <c>rmSync(..., { force: true })</c>）。</summary>
    /// <param name="path">目录路径。</param>
    private static void RemoveDirectory(string path)
    {
        try
        {
            Directory.Delete(path, recursive: true);
        }
        catch (DirectoryNotFoundException)
        {
            // force: true 的唯一豁免就是 ENOENT。别的失败照抛——"删不掉"不是"删掉了"。
        }
    }
}
