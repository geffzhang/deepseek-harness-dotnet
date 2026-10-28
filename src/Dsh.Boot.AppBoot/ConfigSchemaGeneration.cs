namespace Dsh.Boot.AppBoot;

using Dsh.Config;
using Dsh.Cordis;
using Dsh.HomePaths;
using Dsh.Infra;
using Dsh.Loader;

/// <summary>
/// <see cref="ConfigSchemaGenerator"/> 的两处可换接缝（上游 <c>createRuntimeResolution</c> 与解析器工厂）。
/// </summary>
/// <remarks>
/// <para>
/// <b>为什么"算包表"要能换。</b> 上游那条用例断的是
/// <c>expect(resolve).toHaveBeenCalledExactlyOnceWith({ installAnchor, profile })</c>——
/// 它判的不是"包表算得对不对"（那是 <see cref="ProfileResolution"/> 自己的判据），
/// 而是<b>"这一次生成是不是只算了一遍、输入是不是这两个"</b>。要观察这件事就得让它可换。
/// 默认值是产品路径（真读盘），理由与 <c>RunProfileSeams</c> 一样：默认写成"什么都不做"会让产品静默空转。
/// </para>
/// <para>
/// <b><see cref="OpenPlugins"/> 没有默认值，这是 <c>C229</c>。</b> 上游的
/// <c>createRuntimeResolution()</c> 返回的对象自带 <c>ModuleLoader</c>——收集期直接拿它解析。
/// 本仓的 <see cref="RuntimeResolution"/> 是**纯数据**（包名 → 目录），
/// "按包表加载出一个 <see cref="Plugin"/>" 这件事在仓内**没有实现**（<c>C036</c>/<c>C229</c>），
/// 真实现要由嵌入宿主提供。于是它只能是必填参数：给它一个默认值就等于假装这件事已经做完了。
/// </para>
/// </remarks>
public sealed record ConfigSchemaGenerationSeams
{
    /// <summary>算一份不可变包表（上游 <c>createRuntimeResolution</c>）；省略接真实现。</summary>
    public Func<string, string, Profile, string?, ProfileRuntimeResolution> CreateRuntimeResolution { get; init; } =
        static (installAnchor, runtimeVersion, profile, home) =>
            ProfileResolution.CreateRuntimeResolution(installAnchor, runtimeVersion, profile, home);

    /// <summary>从一份包表打开插件源（上游 resolution 自带的 <c>ModuleLoader</c>）；**没有默认值**，见 <c>C229</c>。</summary>
    public required Func<ProfileRuntimeResolution, IPluginSource> OpenPlugins { get; init; }
}

/// <summary>
/// 在一份**准备好的** profile 上生成 JSON Schema（上游 <c>config-schema/index.ts</c> 的 <c>generateConfigSchema</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>它只做四件事，其余全是别人的。</b> ① 把被跳过的 bundle 变成 error 诊断；
/// ② 把调用方给的补丁层合成成一批行；③ 算一份包表（**在收集之前**）并从它打开插件源；
/// ④ 交给 <see cref="ConfigSchemaCollector"/> 去走。profile 的准备、层怎么选、进程流与退出码
/// 都属于调用方——上游的注释把这条边界写得很清楚，本仓照抄。
/// </para>
/// <para>
/// <b><paramref name="layers"/> 是参数，不是从 profile 里读的。</b> 上游最容易被"顺手优化"掉的一处：
/// <c>profile.layers</c> 只有 bundle 那几层，用户层、home 层与 <c>--patch</c> 覆盖<b>都不在里面</b>
/// （<c>profile.patches</c> 只装用户层，home 与 argv 要在调用方那边读）。所以"从 profile 拼出层"
/// 是调用方（<c>dump-config.ts</c> 的 <c>collectConfigDumpLayers</c>）的事，两个 dump 共用那一份。
/// 在这里替它读 <c>profile.layers</c> 的症状是<b>少掉用户层而不报错</b>——schema 里那些用户写的行一条都不在。
/// </para>
/// <para>
/// <b>被跳过的 bundle 是 error，而且没有 <c>path</c>。</b> 它不是某一行的毛病，所以不进条目的位置排序
/// （<c>path</c> 缺席的诊断排在最前面）；它让整份文档 <c>complete: false</c>——一个 bundle 没装上，
/// 那份 schema 就确实少了一块。**顺序也是契约**：这些诊断在合成告警之前，
/// 于是用户先看到"缺了一个包"，再看到"某条补丁没打到"。
/// </para>
/// <para>
/// <b>包表在收集之前算，而且它失败就到此为止。</b> 上游那条
/// <c>propagates resolution setup failure without starting collection</c> 断的是
/// <c>installRuntimeInterception</c> 没被调用——也就是"一个插件都还没开始加载"。本仓没有那个拦截器
/// （<c>C227</c>），等价的可观测面是 <see cref="ConfigSchemaGenerationSeams.OpenPlugins"/>：
/// 包表算不出来就**连插件源都不打开**。所以那一句不是防御性代码，它是这条判据的唯一落点。
/// </para>
/// <para>
/// <b>上游还有一句 <c>expect(dispose).toHaveBeenCalledOnce()</c>（拦截器释放），本仓不写。</b>
/// 收集期不装拦截就没有可释放的东西（<c>C227</c> ①）；写一条"没有东西要释放"的断言只会是绿装饰。
/// </para>
/// </remarks>
public sealed class ConfigSchemaGenerator
{
    private readonly IFileSystem _files;
    private readonly ConfigSchemaGenerationSeams _seams;

    /// <summary>造一个生成器。</summary>
    /// <param name="files">读 include 用的文件系统。</param>
    /// <param name="seams">两处接缝；省略时只换掉 <see cref="ConfigSchemaGenerationSeams.OpenPlugins"/> 即可。</param>
    public ConfigSchemaGenerator(IFileSystem files, ConfigSchemaGenerationSeams seams)
    {
        ArgumentNullException.ThrowIfNull(files);
        ArgumentNullException.ThrowIfNull(seams);

        _files = files;
        _seams = seams;
    }

    /// <summary>生成整份 JSON Schema。</summary>
    /// <param name="profile">已经准备好的 profile（它的目录是根 include 与插件名的基址）。</param>
    /// <param name="layers">补丁列表，按应用顺序（bundle 层 → 用户层 → home 层 → argv 覆盖）。</param>
    /// <param name="installAnchor">dsh 安装的 <c>package.json</c> 绝对路径（上游 <c>INSTALL_ANCHOR</c>，见 <c>C193</c>）。</param>
    /// <param name="runtimeVersion">正在跑的 DSH 版本（上游 <c>getDshRuntimeVersion()</c>，见 <c>C183</c>）。</param>
    /// <param name="home">harness home；为空时现取 <see cref="HomePath.ResolveDshHome"/>。</param>
    /// <param name="cancellationToken">取消。</param>
    /// <returns>文档与它的两种视图。</returns>
    /// <exception cref="ArgumentException"><paramref name="installAnchor"/> 或 <paramref name="runtimeVersion"/> 为空。</exception>
    /// <exception cref="System.IO.DirectoryNotFoundException">安装锚点的目录不存在（来自 <see cref="ProfileResolution"/>）。</exception>
    /// <exception cref="FormatException">某一份清单不是合法 JSON（来自 <see cref="ProfileResolution"/>）。</exception>
    public async Task<ConfigSchemaDump> GenerateAsync(
        Profile profile,
        IReadOnlyList<IReadOnlyList<PatchOptions>> layers,
        string installAnchor,
        string runtimeVersion,
        string? home = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(layers);
        ArgumentException.ThrowIfNullOrEmpty(installAnchor);
        ArgumentException.ThrowIfNullOrEmpty(runtimeVersion);

        var diagnostics = new List<ConfigSchemaDiagnostic>(profile.SkippedBundles.Count);
        foreach (var skipped in profile.SkippedBundles)
        {
            // 上游 `JSON.stringify(packageName)`：名字里带引号或反斜杠时，这句话必须仍然是**一句**可读的话。
            diagnostics.Add(new ConfigSchemaDiagnostic(
                ConfigSchemaDiagnosticLevel.Error,
                $"Selected profile bundle {JsJsonText.Quote(skipped.PackageName)} could not be loaded; "
                + "repair or remove its bundle selection."));
        }

        // 合成告警是 warning（不是 error）：少打一条补丁会让 schema 少一条约束，但不影响其余部分成立。
        var entries = EntryComposition.Compose(
            layers,
            message => diagnostics.Add(new ConfigSchemaDiagnostic(ConfigSchemaDiagnosticLevel.Warning, message)));

        // 顺序契约：包表先算。它抛出去就是"这次生成根本没开始"——一个插件源都不会被打开。
        var resolution = _seams.CreateRuntimeResolution(installAnchor, runtimeVersion, profile, home);
        var plugins = _seams.OpenPlugins(resolution);

        return await new ConfigSchemaCollector(_files, plugins)
            .CollectAsync(profile.Name, profile.Dir, entries, diagnostics, cancellationToken)
            .ConfigureAwait(false);
    }
}
