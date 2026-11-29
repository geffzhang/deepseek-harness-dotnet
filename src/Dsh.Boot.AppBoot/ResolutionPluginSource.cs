namespace Dsh.Boot.AppBoot;

using Dsh.Cordis;
using Dsh.Loader;

/// <summary>
/// 从一份已解析包表打开插件源（上游 `resolution` 自带 `ModuleLoader` 的本仓等价物）。
/// </summary>
/// <remarks>
/// <para>
/// <b>它只决定"这个名字由谁解析"，不加载包里的代码。</b> C# 的插件声明是静态类型，
/// 宿主拿到的 <see cref="IPluginSource"/> 就是那张表；包表只负责确认"这个裸包名在本次 profile 里
/// 确实有归属"，避免一个没装的包被宿主的全局表悄悄解析出来。
/// </para>
/// <para>
/// <b>裸包名缺席就是失败，不退回宿主表。</b> 上游装了拦截层之后，`import('absent')` 不会
/// 悄悄落到 Node 的全局解析；本仓同形抛 <see cref="PluginNotFoundException"/>。
/// </para>
/// </remarks>
public sealed class ResolutionPluginSource(IPluginSource host, PluginPackages packages) : IPluginSource
{
    /// <summary>从包表与宿主插件表造一个源。</summary>
    public static IPluginSource Open(PluginPackages packages, IPluginSource host) =>
        new ResolutionPluginSource(host, packages);

    /// <inheritdoc />
    public ValueTask<Plugin> ResolveAsync(string name, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);

        if (PackageNames.BarePackageName(name) is not { } bare)
        {
            // 相对名 / cordis: 内置 / # 别名：仍然由宿主树自己的表解析。
            return host.ResolveAsync(name, cancellationToken);
        }

        var parent = packages.Resolution is { } resolution
            ? Path.Join(resolution.ProfileDir ?? resolution.ProfilesDir, "package.json")
            : Path.Join(Path.GetTempPath(), "package.json");
        var package = packages.PackageOf(name, parent);
        if (package is null)
        {
            throw new PluginNotFoundException(name);
        }

        // 宿主表按裸包名注册（不按子路径）；子路径属于包内部，不是另一个插件。
        try
        {
            return host.ResolveAsync(bare, cancellationToken);
        }
        catch (PluginNotFoundException) when (!string.Equals(bare, package.Name, StringComparison.Ordinal))
        {
            return host.ResolveAsync(package.Name, cancellationToken);
        }
    }
}
