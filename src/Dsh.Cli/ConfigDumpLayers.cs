namespace Dsh.Cli;

using Dsh.Boot.AppBoot;
using Dsh.Config;

/// <summary>
/// 收集 <c>--dump-config</c> 要打印的补丁层（上游 <c>apps/cli/src/dump-config.ts</c> 的
/// <c>collectConfigDumpLayers</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>这一层只回答"哪些层、按什么顺序、各自叫什么"。</b> 它不合成、不渲染——
/// 那两件事分别由 <see cref="ConfigDump.Render"/>（上游 <c>renderConfigDump</c>）与
/// 上游那个 <c>renderConfigDump</c> 的调用方负责。
/// </para>
/// <para>
/// <b>层的顺序是契约，而且它不是"配置生效顺序"那么笼统的说法。</b> 上游的顺序是
/// <b>bundle 层 → profile 自己那层 → home 层 → argv 覆盖层</b>，而
/// <see cref="ConfigDump.Render"/> 按"前 k 层拍平后一次应用"计算快照，所以
/// <b>层的个数与顺序都会改变每一行的来源注释</b>——把 home 层插到 argv 层之前，
/// 输出里 <c># == …, patched by …</c> 那几行就会指向不同的层。
/// </para>
/// <para>
/// <b><see cref="ConfigDump.Layer"/> 带 label，而拍平后的补丁列表不带。</b>
/// 这是本层存在的理由：拍平会丢掉"这一行来自哪一层"，而那恰恰是 dump 要给人看的东西。
/// <see cref="ComposeProfile"/> 走的是拍平后的那条路（它要的是最终生效的补丁栈，
/// 不需要来源），所以两个函数不能互相替代。
/// </para>
/// <para>
/// <b>为什么 home 层与 argv 层不是同一件事。</b> home 层是<b>可选</b>的（文件不在就没有这一层）；
/// argv 层是<b>必需的</b>（调用方点了名，缺席就是配置错）。上游对这两者用两个不同的加载函数
/// （<c>loadOptionalPatches</c> 与 <c>loadOverlayPatches</c>），差别只在"缺席算不算错"。
/// 把它俩合成一个会丢掉这个差别：要么 argv 层缺席被静默跳过，要么 home 层缺席变成报错。
/// </para>
/// </remarks>
public static class ConfigDumpLayers
{
    /// <summary>收集 dump 要用的层，按应用顺序（后者赢）。</summary>
    /// <param name="loaded">已经装好的 profile（它的 bundle 层与用户层都已解析）。</param>
    /// <param name="defaultOnly">
    /// 只取 bundle 层：省略 profile 自己那层、home 层与 argv 覆盖层，**也不读它们的文件**。
    /// </param>
    /// <param name="patches">
    /// <c>--patch</c> 覆盖层路径，按 argv 顺序；相对路径按 <paramref name="cwd"/> 解析。
    /// </param>
    /// <param name="home">harness home；为空时现取 <see cref="HomePath.ResolveDshHome"/>。</param>
    /// <param name="binName">诊断前缀；为空时用 <see cref="ProfileBoot.BinName"/>。</param>
    /// <param name="cwd">解析相对覆盖层路径的基目录（上游的 <c>process.cwd()</c>）；为空时现取。</param>
    /// <returns>带 label 的层列表，按 bundle → profile → home → argv 的顺序。</returns>
    /// <exception cref="InvalidOperationException">argv 覆盖层读不出来（调用方点了名，缺席就是配置错）。</exception>
    /// <exception cref="FormatException">某一层不是合法的补丁列表。</exception>
    /// <remarks>
    /// <para>
    /// <b><paramref name="defaultOnly"/> 是"恢复用的诊断"，不是"少打印点东西"。</b>
    /// 上游用它来救一个坏掉的 <c>cordis.patch.yml</c>：那份文件解析不了时，
    /// 带用户层去 dump 会**在读它的时候就炸**，于是这条通道必须能在**完全不碰那两个文件**
    /// 的情况下把 bundle 层打出来。上游的注释写得很直白——"那份文件于是永远不会被解析"。
    /// 所以这里 <b>不是"读了再丢弃"，是"根本不读"</b>：差别在于坏文件会让前者抛错。
    /// </para>
    /// <para>
    /// <b>profile 自己那层的 label 是<b>路径</b>，bundle 层的 label 是<b>包名</b>。</b>
    /// 这不是随意的：dump 的输出是给人看的，bundle 层要让人认出"这是哪个包贡献的"，
    /// 而 profile/home/argv 三层要让人认出"这是我改的那个文件"——所以后两者给全路径。
    /// </para>
    /// </remarks>
    public static IReadOnlyList<ConfigDump.Layer> Collect(
        Profile loaded,
        bool defaultOnly,
        IReadOnlyList<string> patches,
        string? home = null,
        string? binName = null,
        string? cwd = null)
    {
        ArgumentNullException.ThrowIfNull(loaded);
        ArgumentNullException.ThrowIfNull(patches);

        var prefix = binName ?? ProfileBoot.BinName;
        var layers = new List<ConfigDump.Layer>();

        // bundle 层：label 是包名（上游 `layer.packageName`）。
        foreach (var layer in loaded.Layers)
        {
            layers.Add(new ConfigDump.Layer(layer.PackageName, layer.Patches));
        }

        if (defaultOnly)
        {
            // 恢复通道：**不读** profile/home/argv 三个来源的文件。
            // 读它们会让"文件坏了 ⇒ dump 也炸"这件事发生在恢复通道上，
            // 于是那条通道在它唯一该被用的时候不可用。
            return layers;
        }

        // profile 自己那层：label 是**路径**（上游 `loaded.patchPath`，不是 basename）。
        // 上游判的是 `existsSync(loaded.patchPath)`——文件在才有这一层。
        if (File.Exists(loaded.PatchPath))
        {
            layers.Add(new ConfigDump.Layer(loaded.PatchPath, loaded.Patches));
        }

        // home 层：可选。上游 `loadOptionalPatches` 在文件不在时返回 `undefined`，
        // 那一层就**不存在**（不是空层）——空层与不存在在渲染时没有区别，
        // 但在"这一层读到了什么"上有区别，所以按上游做成"不在就不加"。
        var homePatchFile = ProfileBoot.HomePatchPath(home);
        var homePatches = PatchDocument.LoadOptional(prefix, homePatchFile);
        if (homePatches is not null)
        {
            layers.Add(new ConfigDump.Layer(homePatchFile, homePatches));
        }

        // argv 层：必需，按 argv 顺序。相对路径按 cwd 解析（上游 `resolve(file)`）。
        var baseDir = cwd ?? Directory.GetCurrentDirectory();
        foreach (var file in patches)
        {
            var absolute = Path.GetFullPath(file, baseDir);
            layers.Add(new ConfigDump.Layer(absolute, PatchDocument.LoadOverlay(prefix, absolute)));
        }

        return layers;
    }
}
