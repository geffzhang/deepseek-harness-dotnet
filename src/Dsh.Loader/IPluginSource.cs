namespace Dsh.Loader;

using Dsh.Cordis;

/// <summary>
/// 按名字解析插件（上游 <c>EntryTree.import()</c> 的等价物）。
/// </summary>
/// <remarks>
/// <para>
/// <b>这是整个批次里唯一一个"必须自己设计"的接缝。</b> 上游靠动态 <c>import(specifier)</c>
/// 从文件系统加载 ES 模块，再 <c>unwrapExports</c> 处理 ESM/CJS 的 default interop。
/// C# 里两样都没有：程序集在启动时就定形了，插件入口也只有一个委托类型（<c>C036</c>）。
/// </para>
/// <para>
/// 所以上游的"模块名字符串"在这里变成一个<b>由宿主决定怎么解释的键</b>：
/// CLI 可以解释成"程序集限定类型名"，测试解释成"这张表里的一个条目"，
/// 而 <c>cordis:group</c> 这类内置插件就是表里的一条。
/// </para>
/// <para>
/// <b>故意不提供"按字符串反射加载类型"的默认实现。</b> 那会把 trim/AOT 的封闭世界假设
/// 直接打穿（<c>C022</c>）：`Assembly.GetType(name)` 在裁剪后只会返回 null，
/// 而 null 会被当成"插件不存在"——一个只在发布版出现、开发版永远复现不了的故障。
/// 需要反射加载的宿主自己写，并且自己负责 trim 标注。
/// </para>
/// </remarks>
public interface IPluginSource
{
    /// <summary>解析一个插件名。</summary>
    /// <param name="name">插件名（含义由实现方决定）。</param>
    /// <param name="cancellationToken">取消。</param>
    /// <returns>插件声明。</returns>
    /// <exception cref="PluginNotFoundException">这个名字解析不到插件。</exception>
    ValueTask<Plugin> ResolveAsync(string name, CancellationToken cancellationToken = default);
}

/// <summary>插件名解析不到时抛的异常。</summary>
/// <remarks>
/// 单独一个类型而不是 <see cref="InvalidOperationException"/>：调用方（<see cref="Entry"/>）
/// 需要把"这个名字不认识"与"插件自己加载时炸了"分开处理——
/// 前者是配置错误且会一直错，后者可能是暂时的。
/// </remarks>
public sealed class PluginNotFoundException : Exception
{
    /// <summary>创建异常。</summary>
    /// <param name="name">解析不到的名字。</param>
    public PluginNotFoundException(string name)
        : base($"cannot resolve plugin \"{name}\"")
    {
        Name = name;
    }

    /// <summary>解析不到的名字。</summary>
    public string Name { get; }
}

/// <summary>
/// 一张按名字注册的插件表：上游 <c>loader.builtins</c> 与测试用假实现的合体。
/// </summary>
/// <remarks>
/// 上游把内置插件放在 <c>builtins</c> 里、把其余的交给动态 import。本仓把两者合成一个类型，
/// 因为"插件从哪来"对 <see cref="EntryTree"/> 是同一个问题——
/// 拆成两个接口只会让树里多一个 if。
/// </remarks>
public sealed class PluginTable : IPluginSource
{
    private readonly Dictionary<string, Plugin> _plugins = new(StringComparer.Ordinal);

    /// <summary>注册或替换一个插件。</summary>
    /// <param name="name">名字。</param>
    /// <param name="plugin">插件声明。</param>
    /// <returns>本表（便于链式登记）。</returns>
    public PluginTable Register(string name, Plugin plugin)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        ArgumentNullException.ThrowIfNull(plugin);
        _plugins[name] = plugin;
        return this;
    }

    /// <summary>注册或替换一个插件回调。</summary>
    /// <param name="name">名字。</param>
    /// <param name="callback">入口。</param>
    /// <param name="inject">依赖声明。</param>
    /// <param name="config">配置校验器。</param>
    /// <returns>本表。</returns>
    public PluginTable Register(
        string name,
        PluginCallback callback,
        IReadOnlyDictionary<string, object?>? inject = null,
        Dsh.Schema.IConfigSchema? config = null) =>
        Register(name, new Plugin(callback, name, inject, config));

    /// <summary>已注册的名字。</summary>
    public IReadOnlyCollection<string> Names => _plugins.Keys;

    /// <inheritdoc />
    public ValueTask<Plugin> ResolveAsync(string name, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        cancellationToken.ThrowIfCancellationRequested();

        return _plugins.TryGetValue(name, out var plugin)
            ? ValueTask.FromResult(plugin)
            : throw new PluginNotFoundException(name);
    }
}
