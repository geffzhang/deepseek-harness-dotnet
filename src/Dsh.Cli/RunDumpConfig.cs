namespace Dsh.Cli;

using Dsh.Boot.AppBoot;
using Dsh.Config;

/// <summary>
/// <c>dsh --profile &lt;name&gt; --dump-config</c> 的执行入口（上游
/// <c>apps/cli/src/dump-config.ts</c> 的 <c>runDumpConfig</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>它不启动任何东西，也不求值 <c>!!js</c>。</b> 这条路径只做三件事：装 profile →
/// 收集带 label 的层 → 渲染成带来源注释的 YAML。它<b>刻意</b>不走
/// <see cref="ProfileBoot"/> 的完整启动流程——那条路要建运行时解析、挂载树、装 fail-loud，
/// 而 dump 的用途恰恰是「在树挂起来之前看看它会是什么样」。
/// </para>
/// <para>
/// <b>它与启动路径共用的只有 <see cref="ProfileBoot.PrepareProfile"/>，这是有意的。</b>
/// 两条路必须在<b>同一个</b> profile 目录、<b>同一份</b>根配置上组合，否则 dump 打出来的
/// 东西和真启动时装的东西不是同一个——于是 dump 就失去了它的全部意义。
/// 上游注释写得很直白：<c>// The dump anchors on the same empty root file the boot includes.</c>
/// </para>
/// <para>
/// <b>渲染的基址是 profile 目录里的根配置文件</b>（<see cref="ProfileBoot.ProfileRootFileName"/>），
/// 不是调用方的 cwd，也不是 bundle 文件。理由同上：启动时 <c>include</c> 的就是它。
/// </para>
/// <para>
/// <b>输出走 <c>TextWriter</c> 而不是直接写 <see cref="Console.Out"/>。</b>
/// 上游是 <c>process.stdout.write</c>；本仓做成参数，因为「dump 出什么」是这条路径的
/// 全部契约，而写到哪里是可测性。默认仍然是标准输出。
/// </para>
/// </remarks>
public static class RunDumpConfig
{
    /// <summary>默认的演示前缀（上游 <c>const NAME = 'dsh'</c>）。</summary>
    public const string BinName = "dsh";

    /// <summary>打印一份装配后的 profile 树，不启动。</summary>
    /// <param name="profile">profile 名。</param>
    /// <param name="defaultOnly">
    /// 只打 bundle 层：省略 profile 的用户层、home 层与 <c>--patch</c> 覆盖层，
    /// <b>也不读它们的文件</b>（上游注释：那份文件「于是永远不会被解析」）。
    /// 这是救一个坏掉的 <c>cordis.patch.yml</c> 的恢复通道。
    /// </param>
    /// <param name="patches"><c>--patch</c> 覆盖层路径，按 argv 顺序；相对路径按进程 cwd 解析。</param>
    /// <param name="fromDefaultProfile">装载之前先用这个出厂模板整份替换 profile；为空表示不动它。</param>
    /// <param name="installAnchor">拥有这个 profile 的 dsh 安装的 <c>package.json</c> 绝对路径。</param>
    /// <param name="runtimeVersion">正在跑的 DSH 版本（上游 <c>getDshRuntimeVersion()</c>）。</param>
    /// <param name="output">YAML 的去处；为空时写 <see cref="Console.Out"/>。</param>
    /// <param name="home">harness home；为空时现取。</param>
    /// <param name="binName">诊断前缀；为空时用 <see cref="BinName"/>。</param>
    /// <exception cref="InvalidOperationException">profile 装不起来，或底层配置文件读不出来。</exception>
    /// <exception cref="FormatException">某一层或根配置不是合法的补丁列表。</exception>
    /// <remarks>
    /// <para>
    /// <b><paramref name="defaultOnly"/> 同时喂给两个地方，这不是冗余。</b>
    /// 装载（<see cref="ProfileBoot.PrepareProfile"/>，<c>userLayer: !defaultOnly</c>）
    /// 决定<b>解析不解析</b> profile 的用户层；层收集
    /// （<see cref="ConfigDumpLayers.Collect"/>）决定<b>加不加</b> home 层与 argv 层。
    /// 两处都由它控制，因为「恢复通道」的语义是「三个来源全都不碰」——
    /// 只关掉一处会留下另一处去读那个坏文件。
    /// </para>
    /// <para>
    /// <b>装载用户层为 <see langword="false"/> 时，<see cref="Profile.Patches"/> 是空的，
    /// 而 <see cref="ConfigDumpLayers.Collect"/> 也正好不加 profile 那层</b>——
    /// 两个条件是同一个 <paramref name="defaultOnly"/>，所以不会出现
    /// 「层列表里有 profile 层但内容为空」这种半吊子状态。
    /// </para>
    /// </remarks>
    public static void Run(
        string profile,
        bool defaultOnly,
        IReadOnlyList<string> patches,
        string? fromDefaultProfile,
        string installAnchor,
        string runtimeVersion,
        TextWriter? output = null,
        string? home = null,
        string? binName = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(profile);
        ArgumentNullException.ThrowIfNull(patches);

        var prefix = binName ?? BinName;

        // ① 装载。⚠️ userLayer 是 `!defaultOnly`，与上游同一个表达式：
        //    `prepareProfile(profile, !defaultOnly, fromDefaultProfile)`。
        var loaded = ProfileBoot.PrepareProfile(
            profile,
            installAnchor,
            runtimeVersion,
            userLayer: !defaultOnly,
            fromDefaultProfile: fromDefaultProfile,
            home: home,
            binName: prefix);

        // ② 收集带 label 的层（顺序与 label 形状是契约，见 ConfigDumpLayers）。
        var layers = ConfigDumpLayers.Collect(loaded, defaultOnly, patches, home: home, binName: prefix);

        // ③ 渲染。基址是 profile 目录里的**根配置文件**——启动时 include 的就是它。
        var text = ConfigDump.Render(
            prefix,
            Path.Join(loaded.Dir, ProfileBoot.ProfileRootFileName),
            layers);

        (output ?? Console.Out).Write(text);
    }
}
