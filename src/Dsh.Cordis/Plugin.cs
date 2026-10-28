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

/// <summary>
/// 这个插件是不是 Loader 树的载体，以及是哪一种（上游 <c>EntryGroup.key</c> 标记 ＋ <c>plugin === Group</c> 两判）。
/// </summary>
/// <remarks>
/// <para>
/// <b>为什么要一个枚举，而不是"看名字"。</b> 一行配置写着 <c>name: 'some-package'</c> 时，
/// 那是不是一个容器取决于<b>它解析出来的那个声明</b>，不取决于名字怎么写——上游那条用例
/// （<c>walks native groups but not ordinary plugin config arrays</c>）里，一个名字叫
/// <c>group-package</c> 的插件就是原样的 <c>Group</c> 类，于是它的 <c>config</c> 要被当成子行。
/// 按名字判会漏掉这种别名，而漏掉的后果是"子树里的行一条都不在 schema 里"，不报错。
/// </para>
/// <para>
/// <b><see cref="Unrecognized"/> 是"标了是真、但不是这两种"。</b> 上游那里是一条
/// <c>throw new Error('unrecognized Loader tree carrier; …')</c>：它的
/// <c>[EntryGroup.key]</c> 标记可以被任意子类继承，而只有两个原生类认得出。本仓的插件是委托
/// （<c>C036</c>），没有"继承载体基类"这条自动路径，于是这一格只能由声明方自己写。
/// <b>不写就等于 <see cref="None"/></b>，症状与上游忘了写标记一样：子树静默不收集。
/// </para>
/// </remarks>
public enum TreeCarrier
{
    /// <summary>不是载体；它的 <c>config</c> 是插件自己的配置，不是子行。</summary>
    None,

    /// <summary>组（上游 <c>cordis:group</c>）：<c>config</c> 是一批子行。</summary>
    Group,

    /// <summary>包含（上游 <c>cordis:include</c>）：<c>config</c> 是一个文件名 ＋ 可选初始行。</summary>
    Include,

    /// <summary>是载体，但不是这两种原生载体（上游那条"认不出"的分支）。</summary>
    Unrecognized,
}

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

    /// <summary>
    /// 它是 Loader 树的载体吗（上游 <c>static readonly [EntryGroup.key] = true</c>）。
    /// </summary>
    /// <remarks>
    /// <b>写在声明上，不是写在名字上。</b> 只有 <c>Group.Define()</c> 与
    /// <c>EntryFileTree.Define(…)</c> 会设前两个值；写自定义载体的人应当设
    /// <see cref="TreeCarrier.Unrecognized"/>，让"收集层认不出它的子行"这件事至少被说出来。
    /// </remarks>
    public TreeCarrier Carrier { get; init; }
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
