namespace Dsh.Cli;

using Dsh.Boot.AppBoot;
using Dsh.Config;
using Dsh.Cordis;
using Dsh.Infra.Host;
using Dsh.Loader;

/// <summary>
/// <c>dsh --dump-config-schema</c> 的执行入口（上游 `apps/cli/src/dump-config-schema.ts`）。
/// </summary>
/// <remarks>
/// <b>它与启动路径共用 profile 准备与层收集</b>，只把最后的"渲染 YAML"换成"生成 JSON Schema"。
/// 插件声明由宿主静态表提供，包表只确认裸包名在本次 profile 里有归属（见
/// <see cref="ResolutionPluginSource"/>）；表里没有的插件会变成 unknownConfig 诊断，
/// 不会被悄悄解析成别的插件。
/// </remarks>
public static class RunDumpConfigSchema
{
    /// <summary>生成一份 JSON Schema 文本。</summary>
    /// <param name="profile">profile 名。</param>
    /// <param name="patches"><c>--patch</c> 覆盖层路径，按 argv 顺序。</param>
    /// <param name="installAnchor">dsh 安装的 package.json 绝对路径。</param>
    /// <param name="runtimeVersion">正在跑的 DSH 版本。</param>
    /// <param name="home">harness home；为空时现取。</param>
    /// <param name="binName">诊断前缀。</param>
    /// <param name="hostPlugins">宿主静态插件表；为空表时未知插件名如实报 unknownConfig。</param>
    /// <returns>可直接写到 stdout 的 JSON 文本（末尾带换行）。</returns>
    public static async Task<string> GenerateAsync(
        string profile,
        IReadOnlyList<string> patches,
        string installAnchor,
        string runtimeVersion,
        string? home,
        string? binName,
        IPluginSource hostPlugins)
    {
        var prefix = binName ?? RunDumpConfig.BinName;
        var loaded = ProfileBoot.PrepareProfile(
            profile, installAnchor, runtimeVersion,
            userLayer: true, fromDefaultProfile: null, home: home, binName: prefix);
        var layers = ConfigDumpLayers.Collect(loaded, defaultOnly: false, patches, home: home, binName: prefix);

        var generator = new ConfigSchemaGenerator(
            new PhysicalFileSystem(),
            new ConfigSchemaGenerationSeams
            {
                // 包表在生成器内部算出来；每一代都现场打开一个源，不缓存旧表。
                OpenPlugins = resolution => ResolutionPluginSource.Open(
                    new PluginPackages(new Context(), resolution), hostPlugins),
            });

        var dump = await generator.GenerateAsync(
            loaded, layers.Select(layer => layer.Patches).ToArray(),
            installAnchor, runtimeVersion, home).ConfigureAwait(false);
        return JsonConfig.Dump(dump.Document) + "\n";
    }
}
