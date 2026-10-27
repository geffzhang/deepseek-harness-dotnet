namespace Dsh.Cli;

using Dsh.Boot.AppBoot;
using Dsh.Config;
using Dsh.Loader;

/// <summary>应用自有的 profile 与它**独立的**安装回退（上游 <c>ResolvedProfileRuntime</c>）。</summary>
/// <param name="Profile">已经从应用自己的目录里装好的 profile。</param>
/// <param name="InstallAnchor">应用那份 dsh 安装的 <c>package.json</c> 绝对路径。</param>
/// <remarks>
/// <b>两个字段是一对，不能只取一个。</b> 应用自带的 profile 与它引用的安装是同一份产物，
/// 拿 A 的 profile 配 B 的安装锚点会算出"包表里每个包都指向别人的 node_modules"——而那份表
/// 照常能算出来，症状要到某个插件 import 失败时才发现。
/// </remarks>
public sealed record ResolvedProfileRuntime(Profile Profile, string InstallAnchor);

/// <summary>一个 profile 的补丁层，按应用顺序（上游 <c>ComposedProfile</c>）。</summary>
/// <param name="Profile">装好的 profile（含它自己那层用户补丁）。</param>
/// <param name="Resolution">在任何插件 import 之前算好的、不可变的包表。</param>
/// <param name="Overlays"><c>--patch</c> 覆盖层的内容，按 argv 顺序，本次调用内冻结。</param>
public sealed record ComposedProfile(
    Profile Profile,
    ProfileRuntimeResolution Resolution,
    IReadOnlyList<PatchOptions> Overlays);

/// <summary>
/// 启动前的 profile 合成（上游 <c>apps/cli/src/profile-boot.ts</c> 的 <c>composeProfile</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>它是 <c>runProfile</c> 的前半，单独落地是因为它不碰进程信号。</b> 后面那一半
/// （<c>SIGTERM</c> / <c>SIGINT</c>、清理聚合、就绪闩、代理安装）要等 <c>C208</c> 有落点；
/// 这一半只读写磁盘上的 profile 目录与 argv 里的路径，判据可以整片做实。
/// </para>
/// <para>
/// <b>两个进程全局换成参数</b>（<c>C217</c>）：上游的 <c>INSTALL_ANCHOR</c> 是模块加载时算的
/// 常量、<c>resolve(file)</c> 用的是 <c>process.cwd()</c>；本仓这两样都不可移植——前者在
/// <c>C193</c> 里已登记为 gap（没有"这份 dsh 装在哪"的运行时概念），后者在测试里是进程级状态。
/// 于是它们进参数表。<b>它们不是"设计得更好"，是同一个行为在两种语言里的最少依赖集不同</b>——
/// 判据只能打在"给了这两个值，合成结果对不对"上。
/// </para>
/// </remarks>
public static partial class ProfileBoot
{
    /// <summary>
    /// 装载 profile 并合成它生效的补丁栈：bundle 层（按 <c>dsh.profile.bundles</c> 顺序）、
    /// profile 自己的用户层、home 级用户层、<c>--patch</c> 覆盖层、遥测开关。
    /// </summary>
    /// <param name="name">要启动的 profile 名；给了 <paramref name="resolvedProfile"/> 时**不读**它。</param>
    /// <param name="patchFiles"><c>--patch</c> 覆盖层路径，按 argv 顺序；相对路径按 <paramref name="cwd"/> 解析。</param>
    /// <param name="installAnchor">dsh 安装的 <c>package.json</c> 绝对路径（上游的 <c>INSTALL_ANCHOR</c>，见 <c>C193</c>）。</param>
    /// <param name="runtimeVersion">正在跑的 DSH 版本（同 <see cref="PrepareProfile"/>，见 <c>C183</c>）。</param>
    /// <param name="resolvedProfile">应用自有的 profile 与安装；给了就绕过具名 profile 的装载。</param>
    /// <param name="fromDefaultProfile">装载之前先用这个出厂模板整份替换 profile。</param>
    /// <param name="home">harness home；为空时现取 <see cref="HomePath.ResolveDshHome"/>。</param>
    /// <param name="binName">诊断前缀；为空时用 <see cref="BinName"/>。</param>
    /// <param name="reportSink">"跳过了哪些 bundle"的去处；为空时用 <see cref="Console.Error"/>。</param>
    /// <param name="cwd">解析相对覆盖层路径的基目录（上游 <c>process.cwd()</c>）；为空时现取。</param>
    /// <returns>profile、包表与覆盖层。</returns>
    /// <exception cref="InvalidOperationException">覆盖层读不出来（调用方点了名，缺席就是配置错）。</exception>
    /// <exception cref="FormatException">覆盖层不是合法的补丁列表。</exception>
    /// <remarks>
    /// <para>
    /// <b>根配置在两条路上都要重写，而且只写在两个地方。</b> 走具名 profile 时
    /// <see cref="PrepareProfile"/> 会写；走应用自有 profile 时它压根不被调用，所以这里补一次。
    /// 漏掉这一笔不会报错——那份文件会被 Loader 的树回写烤进**组合后的行**，
    /// 下一次启动每个 bundle 的 <c>insert</c> 就重复一遍。
    /// </para>
    /// <para>
    /// <b>安装锚点的两个来源有优先级，不是"随便给一个"。</b> 给了应用自有 profile 就用**它**的锚点：
    /// 那份 profile 与那份安装是一对产物（见 <see cref="ResolvedProfileRuntime"/>）。
    /// </para>
    /// <para>
    /// <b>覆盖层的路径先归一成绝对路径，再读。</b> 上游写的是 <c>resolve(file)</c>——argv 里的
    /// <c>--patch a.yml</c> 是相对**当前工作目录**的，而报错文案里那句路径必须是调用方认得的绝对路径。
    /// ⚠️ 对应的 API 是 <see cref="Path.GetFullPath(string, string)"/>，<b>不是</b> <see cref="Path.Join(string?)"/>：
    /// 后者在第二个参数是绝对路径时会把两段拼起来
    /// （<c>E:\a</c> ＋ <c>E:\b</c> ⇒ <c>E:\a\E:\b</c>），于是一个绝对路径的 <c>--patch</c> 会读不到。
    /// </para>
    /// </remarks>
    public static ComposedProfile ComposeProfile(
        string name,
        IReadOnlyList<string> patchFiles,
        string installAnchor,
        string runtimeVersion,
        ResolvedProfileRuntime? resolvedProfile = null,
        string? fromDefaultProfile = null,
        string? home = null,
        string? binName = null,
        TextWriter? reportSink = null,
        string? cwd = null)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(patchFiles);
        ArgumentException.ThrowIfNullOrEmpty(installAnchor);
        ArgumentException.ThrowIfNullOrEmpty(runtimeVersion);

        var prefix = binName ?? BinName;
        var profile = resolvedProfile?.Profile
            ?? PrepareProfile(
                name, installAnchor, runtimeVersion, userLayer: true,
                fromDefaultProfile, home, binName, reportSink);

        if (resolvedProfile is not null)
        {
            File.WriteAllText(Path.Join(profile.Dir, ProfileRootFileName), ProfileRootConfig);
        }

        var anchor = resolvedProfile?.InstallAnchor ?? installAnchor;
        var resolution = ProfileResolution.CreateRuntimeResolution(anchor, runtimeVersion, profile, home);

        var baseDir = cwd ?? Directory.GetCurrentDirectory();
        var overlays = new List<PatchOptions>(patchFiles.Count);
        foreach (var file in patchFiles)
        {
            overlays.AddRange(
                PatchDocument.LoadOverlay(prefix, Path.GetFullPath(file, baseDir)));
        }

        return new ComposedProfile(profile, resolution, overlays.AsReadOnly());
    }
}
