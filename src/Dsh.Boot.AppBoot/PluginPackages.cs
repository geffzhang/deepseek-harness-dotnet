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
    public RuntimeResolution? Resolution { get; private set; }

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

    /// <summary>
    /// 发布新一代包表（`C220` / `C229` 的纯数据半边）。
    /// </summary>
    /// <param name="successor">完整的新一代；不修改传入对象。</param>
    /// <exception cref="InvalidOperationException">新代改变了进程范围、安装映射或本地遮蔽。</exception>
    /// <remarks>
    /// <b>只换纯数据，不换模块。</b> 上游 `replace` 还会替换 Node 拦截层、重挂 worker resolution、
    /// 记录被移动目录的重定位；本片都不做。校验的是"这一代能不能在**同一进程**里安全发布"：
    /// 安装映射逐字段不变，profile 映射的目录/范围不变（版本与声明者可换），
    /// profile 映射可以被移除，新的本地遮蔽不允许。成功时清掉包清单缓存。
    /// </remarks>
    public void Replace(RuntimeResolution successor)
    {
        ArgumentNullException.ThrowIfNull(successor);
        if (Resolution is null)
        {
            throw new InvalidOperationException("plugin-packages: runtime resolution is not installed");
        }

        const string restart = "profile resolution: replacing requires a process restart";
        var current = Resolution;
        if (!string.Equals(successor.ProfilesDir, current.ProfilesDir, StringComparison.Ordinal)
            || !string.Equals(successor.ProfileDir, current.ProfileDir, StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                "profile resolution: a successor cannot change its profile scope");
        }

        var nextByName = successor.Entries.ToDictionary(entry => entry.Name, StringComparer.Ordinal);
        foreach (var old in current.Entries)
        {
            if (!nextByName.TryGetValue(old.Name, out var next))
            {
                if (old.Scope == ResolutionScope.Profile)
                {
                    continue; // profile 映射可以随插件停止而移除
                }

                throw new InvalidOperationException($"{restart}: installation entry {old.Name} was removed");
            }

            var sameDirectory = string.Equals(
                Canonical(old.PackageDir), Canonical(next.PackageDir), StringComparison.Ordinal);
            var allowed = old.Scope == ResolutionScope.Profile && next.Scope == ResolutionScope.Profile
                ? sameDirectory
                : sameDirectory
                  && old.Scope == next.Scope
                  && string.Equals(old.Declarer, next.Declarer, StringComparison.Ordinal)
                  && string.Equals(old.Version, next.Version, StringComparison.Ordinal);

            if (!allowed)
            {
                throw new InvalidOperationException($"{restart}: {old.Name}");
            }
        }

        var localNames = new HashSet<string>(successor.LocalPackageNames, StringComparer.Ordinal);
        foreach (var name in localNames)
        {
            if (!current.LocalPackageNames.Contains(name, StringComparer.Ordinal)
                && current.Entries.Any(entry => string.Equals(entry.Name, name, StringComparison.Ordinal)))
            {
                throw new InvalidOperationException(
                    $"profile resolution: overriding {name} locally requires a process restart");
            }
        }

        Resolution = current is not ProfileRuntimeResolution profile
            ? successor
            : successor is ProfileRuntimeResolution recomputable
                ? recomputable
                : new ProfileRuntimeResolution(profile.InstallAnchor, profile.RuntimeVersion, profile.Home, successor);
        _packages.Clear();
    }

    /// <summary>按同样的输入重算一代并发布（上游 <c>refresh()</c> 的纯数据半边）。</summary>
    /// <exception cref="InvalidOperationException">当前表不是可重算的 profile 表，或新代不满足 <see cref="Replace"/>。</exception>
    public void Refresh()
    {
        if (Resolution is not { } current)
        {
            throw new InvalidOperationException("plugin-packages: runtime resolution is not installed");
        }

        if (current is not ProfileRuntimeResolution profile)
        {
            throw new InvalidOperationException(
                "plugin-packages: the installed runtime resolution cannot be recomputed");
        }

        Replace(profile.ComputeLatestResolution());
    }

    private static string Canonical(string path) => Path.GetFullPath(path);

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
    public PluginPackages(Context ctx, RuntimeResolution? resolution)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        Resolution = resolution;
        ctx.Provide(ServiceName, this);
    }
}
