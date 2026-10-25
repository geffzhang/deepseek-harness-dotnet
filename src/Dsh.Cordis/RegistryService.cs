namespace Dsh.Cordis;

/// <summary>
/// 插件注册表。
/// </summary>
/// <remarks>
/// 身份键是<b>委托实例本身</b>（引用判等），与上游用回调函数对象做键一致。
/// 这意味着同一个 lambda 写两遍是两个插件——上层若要"同一个插件"，
/// 必须复用同一个 <see cref="PluginCallback"/> 实例。这不是陷阱，是语义：
/// 注册表回答的是"这个可执行体被加载了几次"，而"看起来一样的代码"不是同一个可执行体。
/// </remarks>
public sealed class RegistryService
{
    private readonly Dictionary<PluginCallback, PluginRuntime> _runtimes =
        new(ReferenceEqualityComparer.Instance);

    private int _counter;

    internal RegistryService(Context root) => Root = root;

    /// <summary>根上下文（只用于诊断；加载走调用方传进来的上下文）。</summary>
    public Context Root { get; }

    /// <summary>分配下一个 fiber 编号（每读一次递增）。</summary>
    public int Counter => ++_counter;

    /// <summary>已注册的插件运行时数量。</summary>
    public int Count => _runtimes.Count;

    /// <summary>在所属上下文中加载一个插件，并返回它的 fiber。</summary>
    /// <param name="caller">加载方上下文（新 fiber 的父级，决定作用域继承）。</param>
    /// <param name="plugin">插件声明。</param>
    /// <param name="config">原始配置。</param>
    /// <returns>新建的 fiber。</returns>
    /// <exception cref="CordisException">调用方 fiber 已销毁。</exception>
    public Fiber Plugin(Context caller, Plugin plugin, object? config = null)
    {
        ArgumentNullException.ThrowIfNull(caller);
        ArgumentNullException.ThrowIfNull(plugin);

        caller.Fiber.AssertActive();

        if (!_runtimes.TryGetValue(plugin.Callback, out var runtime))
        {
            runtime = new PluginRuntime(plugin.Name, plugin.Callback, plugin.Config);
            _runtimes[plugin.Callback] = runtime;
        }

        return new Fiber(caller, config, plugin.Inject, runtime);
    }

    /// <summary>以依赖声明的方式加载一个插件回调。</summary>
    /// <param name="caller">加载方上下文。</param>
    /// <param name="inject">依赖声明。</param>
    /// <param name="callback">入口。</param>
    /// <param name="name">显示名。</param>
    /// <returns>新建的 fiber。</returns>
    public Fiber Inject(
        Context caller,
        IReadOnlyDictionary<string, object?> inject,
        PluginCallback callback,
        string? name = null) =>
        Plugin(caller, new Plugin(callback, name, inject));

    /// <summary>查一个插件的运行时记录。</summary>
    /// <param name="callback">回调。</param>
    /// <returns>运行时记录；未注册时为 <see langword="null"/>。</returns>
    public PluginRuntime? Get(PluginCallback callback)
    {
        ArgumentNullException.ThrowIfNull(callback);
        return _runtimes.GetValueOrDefault(callback);
    }

    /// <summary>判断一个插件是否已注册。</summary>
    /// <param name="callback">回调。</param>
    /// <returns>已注册则为 <see langword="true"/>。</returns>
    /// <remarks>
    /// <b>loader 用它区分"这行配置要求卸载"与"插件自己被删掉了"。</b>
    /// 后者（删插件、HMR 取代）不该把配置行标成 <c>disabled</c>——用户没说要禁用，
    /// 只是换了个实现；写进配置文件就成了永久性的错误。
    /// </remarks>
    public bool Has(PluginCallback callback)
    {
        ArgumentNullException.ThrowIfNull(callback);
        return _runtimes.ContainsKey(callback);
    }

    /// <summary>销毁一个插件的全部 fiber 并移除它的运行时记录。</summary>
    /// <param name="callback">回调。</param>
    /// <returns>被移除的运行时记录；未注册时为 <see langword="null"/>。</returns>
    public PluginRuntime? Delete(PluginCallback callback)
    {
        ArgumentNullException.ThrowIfNull(callback);

        if (!_runtimes.Remove(callback, out var runtime))
        {
            return null;
        }

        foreach (var fiber in runtime.Fibers)
        {
            // 不等待：本方法可能在某个 fiber 自己的清理流程里被调用，同步等待就是死锁。
            _ = fiber.DisposeAsync();
        }

        return runtime;
    }

    /// <summary>全部已注册的运行时记录（按注册顺序）。</summary>
    /// <returns>运行时记录。</returns>
    public IReadOnlyList<PluginRuntime> Values() => [.. _runtimes.Values];
}
