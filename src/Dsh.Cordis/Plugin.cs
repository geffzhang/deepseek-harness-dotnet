namespace Dsh.Cordis;

using Dsh.Schema;

/// <summary>插件入口：接收上下文与配置，返回它产生的清理条目。</summary>
/// <param name="ctx">本插件运行所在的上下文。</param>
/// <param name="config">校验并规范化后的配置。</param>
/// <returns>effect；不产生清理时返回 <see cref="Effect.None.Instance"/>。</returns>
/// <remarks>
/// <b>没有"类插件"形态。</b> 上游支持函数、类、带 <c>apply</c> 的对象三种入口，
/// 那三个形态存在是因为 JS 里"可调用对象"与"构造函数"是两套东西。
/// C# 里委托就够用了，再为类/对象各开一条路只会多出三套语义要维护。
/// </remarks>
public delegate Effect PluginCallback(Context ctx, object? config);

/// <summary>一个插件的声明。</summary>
public sealed class Plugin
{
    /// <summary>创建插件声明。</summary>
    /// <param name="callback">入口。</param>
    /// <param name="name">显示名（诊断与日志用）；为空表示匿名。</param>
    /// <param name="inject">依赖声明：服务名 → 拦截配置。</param>
    /// <param name="config">配置校验器；为空表示不校验。</param>
    public Plugin(
        PluginCallback callback,
        string? name = null,
        IReadOnlyDictionary<string, object?>? inject = null,
        IConfigSchema? config = null)
    {
        ArgumentNullException.ThrowIfNull(callback);

        Callback = callback;
        Name = name;
        Inject = inject ?? EmptyInject;
        Config = config;
    }

    /// <summary>不做任何依赖声明的空表。</summary>
    public static IReadOnlyDictionary<string, object?> EmptyInject { get; } =
        new Dictionary<string, object?>(StringComparer.Ordinal);

    /// <summary>入口。</summary>
    public PluginCallback Callback { get; }

    /// <summary>显示名。</summary>
    public string? Name { get; }

    /// <summary>依赖声明。</summary>
    public IReadOnlyDictionary<string, object?> Inject { get; }

    /// <summary>配置校验器。</summary>
    public IConfigSchema? Config { get; }
}

/// <summary>同一个插件回调的共享运行时记录。</summary>
/// <remarks>
/// 一个插件可以被 <c>ctx.Plugin()</c> 加载多次，每次产生一个 <see cref="Fiber"/>；
/// 这些 fiber 共享一份运行时记录。共享的意义在于：<b>最后一个 fiber 消失时</b>才把插件从
/// registry 里摘掉（上游 <c>if (!runtime.fibers.length) registry.delete(...)</c>）。
/// 少了这层，同一个插件挂两次再卸一次，剩下的那个就成了孤儿。
/// </remarks>
public sealed class PluginRuntime
{
    internal PluginRuntime(string? name, PluginCallback callback, IConfigSchema? config)
    {
        Name = name;
        Callback = callback;
        Config = config;
    }

    /// <summary>显示名。</summary>
    public string? Name { get; }

    /// <summary>入口（registry 的身份键）。</summary>
    public PluginCallback Callback { get; }

    /// <summary>配置校验器。</summary>
    public IConfigSchema? Config { get; }

    /// <summary>本插件所有活着的 fiber，按创建顺序。</summary>
    public DisposableList<Fiber> Fibers { get; } = new();
}
