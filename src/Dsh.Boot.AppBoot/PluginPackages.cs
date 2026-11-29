namespace Dsh.Boot.AppBoot;

using Dsh.Config;
using Dsh.Cordis;

/// <summary>
/// 本次 profile 进程共享的包查询服务（上游
/// <c>packages/boot/app-boot/src/profile-resolution/service.ts</c> 的
/// <c>PluginPackages extends Service</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ §370 / <c>C220</c>：本仓只落「把 compose 算出的包表挂成服务」这一支。</b>
/// 上游这个服务还有 <c>packageOf</c>／<c>replace</c>／<c>refresh</c> 三个能力，
/// 它们依赖 <c>plugin.ts</c> 的运行时包加载器与 worker resolution（<c>C229</c>），
/// 本仓没有移植 ⇒ 不写空壳方法假装等价，<c>C220</c> 因此保持 <c>gap</c>。
/// 挂成服务这一半有上游的独立判据：
/// <c>profile-resolution-service.spec.ts:105</c> 的「exposes the installed one」。
/// </para>
/// <para>
/// <b><see cref="Resolution"/> 可空是上游的形状</b>：<c>PluginPackagesConfig.resolution?</c>
/// 省略时「让 Node 自己解析包」，服务本身仍然挂得上；上游同一条 spec 把
/// 「absent resolution」与「installed one」两档并排判。本仓照此不把
/// <see cref="Resolution"/> 写成必填，也不在它为空时拒绝挂载。
/// </para>
/// </remarks>
public sealed class PluginPackages
{
    /// <summary>服务名（上游 <c>super(ctx, 'pluginPackages')</c> 的字面量）。</summary>
    public const string ServiceName = "pluginPackages";

    /// <summary>挂载进来的完整包表；<see langword="null"/> 表示没装运行时解析。</summary>
    public ProfileRuntimeResolution? Resolution { get; }

    /// <summary>一条由包表定位到的包（上游 <c>PluginPackage</c>）。</summary>
    /// <param name="Name">清单里的包名；清单没写时回落到请求的裸包名。</param>
    /// <param name="Version">清单里声明的版本；没声明时为 <see langword="null"/>。</param>
    /// <param name="Dir">包目录的绝对路径。</param>
    /// <param name="ManifestPath">包清单的绝对路径。</param>
    /// <param name="Manifest">解析后的清单对象（不求值、不激活插件）。</param>
    public sealed record PluginPackage(
        string Name, string? Version, string Dir, string ManifestPath, object? Manifest);

    private readonly Dictionary<(string Dir, string Name), PluginPackage?> _packages = [];

    /// <summary>
    /// 按 specifier 定位拥有它的包，**只做定位与读清单**（`C229` 的第一片）。
    /// </summary>
    /// <param name="specifier">配置里的模块说明符（可带子路径）。</param>
    /// <param name="parentUrl">发起解析的父模块 URL 或路径。</param>
    /// <returns>包信息；非裸包名、目录里没有清单、找不到目录时均为 <see langword="null"/>。</returns>
    /// <remarks>
    /// <b>⚠️ 这一片不是 Node 模块解析器。</b> 运行时拦截与 worker resolution 仍缺，
    /// 本方法只回答"哪个已解析的包目录拥有这个名字"：先查包表
    /// （profile 范围优先于安装范围），再沿父目录向上找 <c>node_modules/&lt;name&gt;</c>。
    /// 它**不**执行包的导出、不安装拦截层，因而不能被当成 C229 已闭合。
    /// </remarks>
    public PluginPackage? PackageOf(string specifier, string parentUrl)
    {
        ArgumentException.ThrowIfNullOrEmpty(specifier);
        ArgumentException.ThrowIfNullOrEmpty(parentUrl);

        if (PackageNames.BarePackageName(specifier) is not { } name)
        {
            return null;
        }

        var dir = FromResolution(name) ?? FromParent(name, parentUrl);
        return dir is null ? null : ReadPackage(dir, name);
    }

    private string? FromResolution(string name)
    {
        string? found = null;
        foreach (var entry in Resolution?.Entries ?? [])
        {
            if (!string.Equals(entry.Name, name, StringComparison.Ordinal))
            {
                continue;
            }

            // 表里安装范围在前、profile 范围在后；后写覆盖前写，正是 profile 先行。
            found = entry.PackageDir;
        }

        return found;
    }

    private static string? FromParent(string name, string parentUrl)
    {
        var directory = ToDirectory(parentUrl);
        if (directory is null)
        {
            return null;
        }

        for (var cursor = directory; cursor is not null; cursor = Path.GetDirectoryName(cursor))
        {
            var candidate = Path.Join(cursor, "node_modules", name);
            if (File.Exists(Path.Join(candidate, "package.json")))
            {
                return candidate;
            }
        }

        return null;
    }

    private static string? ToDirectory(string parentUrl)
    {
        if (Uri.TryCreate(parentUrl, UriKind.Absolute, out var uri) && uri.IsFile)
        {
            return Path.GetDirectoryName(uri.LocalPath);
        }

        return Path.GetDirectoryName(Path.GetFullPath(parentUrl));
    }

    private PluginPackage? ReadPackage(string dir, string name)
    {
        var manifestPath = Path.Join(dir, "package.json");
        if (!File.Exists(manifestPath))
        {
            return null;
        }

        var key = (dir, name);
        if (_packages.TryGetValue(key, out var cached))
        {
            return cached;
        }

        object? manifest;
        try
        {
            manifest = JsonConfig.Load(File.ReadAllText(manifestPath));
        }
        catch (Exception error) when (error is IOException or FormatException or UnauthorizedAccessException)
        {
            // 上游 readPackage 对坏清单同样回 undefined；不把一次解析失败变成启动失败。
            _packages[key] = null;
            return null;
        }

        var fields = manifest as IReadOnlyDictionary<string, object?>;
        var package = new PluginPackage(
            fields is not null && fields.TryGetValue("name", out var declared) && declared is string text && text.Length > 0
                ? text
                : name,
            fields is not null && fields.TryGetValue("version", out var version) && version is string v ? v : null,
            dir,
            manifestPath,
            manifest);
        _packages[key] = package;
        return package;
    }

    /// <summary>按名字把自己挂进宿主上下文。</summary>
    /// <param name="ctx">宿主上下文。</param>
    /// <param name="resolution">compose 阶段算好的包表；可为 <see langword="null"/>。</param>
    /// <exception cref="ArgumentNullException"><paramref name="ctx"/> 为 <see langword="null"/>。</exception>
    public PluginPackages(Context ctx, ProfileRuntimeResolution? resolution)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        Resolution = resolution;
        ctx.Provide(ServiceName, this);
    }
}
