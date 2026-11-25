namespace Dsh.Loader;

using Dsh.Cordis;
using Dsh.Schema;

/// <summary>
/// 加载器服务本体（上游 <c>vendor/loader/src/index.ts</c> 的 <c>class Loader</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>它比 <see cref="EntryTree"/> 多的不是能力，是"接在框架上"。</b> 树本身只是一份可被显式调用的结构；
/// 这个类把它接到三个内部事件上，于是<b>运行中的插件自己</b>就能驱动配置树：
/// </para>
/// <list type="bullet">
/// <item><description><c>internal/plugin</c>：把配置行上的 <c>inject</c> 合并进 fiber；
/// 以及"插件把自己卸载了"这件事要落回配置里（把那行标成 <c>disabled: true</c>）；</description></item>
/// <item><description><c>internal/update</c>（全局、最前）：插件调用 <c>ctx.Update(config)</c> 改自己的配置时，
/// 把新配置<b>写回</b>树与持久层，否则改动只活在内存里；</description></item>
/// <item><description><c>internal/update</c>（全局）：记一行 reload 日志。</description></item>
/// </list>
/// <para>
/// <b>为什么不把这三条写进 <see cref="Entry"/>。</b> 它们是"树之外的观察者"干的活：上游把它们放在
/// <c>Loader</c> 这个<b>插件</b>里，于是卸载 Loader 就整体消失。放进 <see cref="Entry"/> 会让配置树
/// 和行为策略永久绑死，连"只想解析一份配置、不想回写"的宿主都做不到。
/// </para>
/// </remarks>
public class Loader : EntryTree
{
    /// <summary>注册到上下文上的服务名。</summary>
    public const string ServiceName = "loader";

    /// <summary>拦截配置里"等所有节点加载完再对外可用"的键。</summary>
    public const string AwaitKey = "await";

    private readonly Context _host;

    /// <summary>创建加载器：建树、挂服务、接内部事件。</summary>
    /// <param name="ctx">宿主上下文。</param>
    /// <param name="plugins">插件解析器（<c>cordis:</c> 这类内置插件也从这里来）。</param>
    public Loader(Context ctx, IPluginSource plugins)
        : base(ctx, plugins)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        _host = ctx;

        // 上游走的是 `Service` 基类的构造：`ctx.reflect.provide('loader', this, check)`。
        // 本仓没有 Service 基类（C036：插件入口只有一个委托形态），所以这里直接 provide。
        // 可用性判定是**真的会被用到的**：依赖者声明 `{ loader: { await: true } }` 时，
        // 只要树里还有没跑完的行，它就读不到 loader，于是它自己一直挂着——
        // 这是"先加载完配置再启动业务插件"唯一的机制。
        ctx.Provide(ServiceName, this, IsAvailable);

        Context.On(LoaderEvents.InternalPlugin, OnInternalPlugin, prepend: false, global: true);
        Context.On(LoaderEvents.InternalUpdate, OnUpdateWriteBack, prepend: true, global: true);
        Context.On(LoaderEvents.InternalUpdate, OnUpdateLog, prepend: false, global: true);
    }

    /// <summary>加载器对某个依赖者是否可用。</summary>
    /// <param name="caller">问话的那个依赖者的上下文。</param>
    /// <returns>可用则为 <see langword="true"/>。</returns>
    /// <remarks>
    /// <para>
    /// <b>默认可用。</b> 只有依赖方明确写了 <c>await: true</c> 才让它们等——
    /// 反过来（默认等）会让任何一个读 loader 的插件在加载期间变成"未就绪"，
    /// 而大多数插件只是想读一下配置，不需要等整棵树。
    /// </para>
    /// <para>
    /// <b>判定必须按"问话的人"来算，不能按树的上下文来算。</b> <c>{ loader: { await: true } }</c>
    /// 是写在<b>依赖者的 inject</b> 里的，于是那条拦截配置落在依赖者自己的作用域链上；
    /// 从树的上下文去读，永远读不到它——判据恒为真，await 语义整个失效。
    /// </para>
    /// </remarks>
    public bool IsAvailable(Context caller)
    {
        ArgumentNullException.ThrowIfNull(caller);

        var flags = ServiceConfig.Resolve(caller.InterceptMap, ServiceName);
        if (!flags.TryGetValue(AwaitKey, out var value) || !IsTruthy(value))
        {
            return true;
        }

        return GetTasks().Count == 0;
    }

    /// <summary>找出某个 fiber 属于配置里的哪一行。</summary>
    /// <param name="fiber">fiber；为空表示宿主自己的 fiber。</param>
    /// <returns>节点的完整 id；整个链都不属于任何节点时为 <see langword="null"/>。</returns>
    public string? Locate(Fiber? fiber = null)
    {
        ArgumentNullException.ThrowIfNull(fiber ?? Context.Fiber);

        var current = fiber ?? Context.Fiber;
        while (true)
        {
            if (EntryRegistry.Owning(current.Ctx) is { } entry)
            {
                return entry.Id;
            }

            // 走到根了：根 fiber 的父是自己，不判这个就成了死循环。
            var parent = current.Parent.Fiber;
            if (ReferenceEquals(parent, current))
            {
                return null;
            }

            current = parent;
        }
    }

    /// <summary>树本体是内存里的，没有持久层要写。</summary>
    /// <remarks>
    /// <b>刻意不是 <c>sealed</c>。</b> 上游的 <c>write()</c> 是抽象方法、由子类给实现；
    /// 这里默认实现成空操作，真正落盘的宿主派生这个类并重写它（文件树、数据库树）。
    /// 封死的话"加载器"就只能是内存里的玩具，而它的全部价值恰好在于把配置改动落回磁盘。
    /// </remarks>
    public override void Write()
    {
    }

    /// <summary>把配置行上的依赖声明合并进 fiber；插件自卸载时把那行标成禁用。</summary>
    /// <param name="args">事件参数，第一个是 fiber。</param>
    /// <returns>恒为 <see langword="null"/>。</returns>
    /// <remarks>
    /// <b>这个钩子同时是"创建"与"销毁"两个时刻的入口</b>：fiber 创建与销毁都会发
    /// <c>internal/plugin</c>，区别是销毁时 <see cref="Fiber.Uid"/> 已经被清成
    /// <see langword="null"/>。上游就是用这个判别在前、后两段之间分流。
    /// </remarks>
    private object? OnInternalPlugin(object?[] args)
    {
        if (args[0] is not Fiber fiber)
        {
            return null;
        }

        // 第 1 段：只处理"直接挂在某个节点上下文下"的 fiber——那才有配置行可言。
        //
        // 精确匹配而不是沿父链找：上游问的是 `fiber.parent[Entry.key]`，即"这个 fiber 是被哪一行
        // 直接带起来的"。沿父链找会把"插件的子插件"也算成那一行，于是把行的 inject 灌给它。
        var entry = EntryRegistry.Of(fiber.Parent);

        // ⚠️ **归一化发生在使用点，不在解析点**（照上游 `Inject.resolve` 的位置：
        // `vendor/loader/src/index.ts:134` 的 `Inject.resolve(fiber.entry.options.inject, fiber.inject)`）。
        // `entry.Options.Inject` 保留作者写的原形（数组或映射），到这里才转成映射灌给 fiber——
        // 因为 `--dump-config` 要把原形写回，解析点就归一化会把数组形态永久丢掉。
        if (entry is not null && entry.Options.Inject.Kind != InjectDecl.Form.Absent)
        {
            fiber.MergeInject(entry.Options.Inject.Resolve());
        }

        // 还在创建中（uid 尚未清空）：前半段到此为止。
        if (fiber.Uid is not null)
        {
            return null;
        }

        if (entry is null)
        {
            return null;
        }

        // **插件本体卸到这不算"配置驱动"**，只有插件自己调 `Dispose()` 才会走到这里——
        // 配置树驱动的重载根本不销毁 fiber（只 reload），所以这条路径不可能是重载。
        // 上游判据是 `fiber.parent.fiber?.entry === fiber.entry`，即"我的父 fiber 和我说同一行"，
        // 成立的是插件内部再挂的子插件；那种自卸载不该把整行标成禁用。
        // 本仓靠上一行的精确查询就分开了：子插件的父 ctx 不是节点的 ctx，`Of` 返回 null 已经退出。

        // 插件被从 registry 里摘掉（删除插件、HMR 取代）不算"用户要禁用这一行"。
        if (!Context.Registry.Has(fiber.Runtime!.Callback))
        {
            return null;
        }

        // 整棵树正在卸载：此时把每一行都标成 disabled 会把配置文件写烂。
        var owner = entry.Parent.Tree.Context.Fiber;
        if (owner.Uid is null || owner.State == FiberState.Unloading)
        {
            return null;
        }

        ShowLog(entry, "unload");

        // 已经禁用过了就不用再写一遍（这条挡的是"同一个 fiber 被卸载两次"）。
        if (entry.Disabled)
        {
            return null;
        }

        // **自卸载 = 用户要关掉这一行。** 插件里调 `ctx.Fiber.Dispose()` 的意图是"别再跑我"，
        // 若不落回配置，下一次加载它又回来了——用户会以为禁用没生效。
        entry.MarkDisabled();
        return null;
    }

    /// <summary>把插件改过的新配置写回树与持久层。</summary>
    /// <param name="args">事件参数：配置、<paramref name="args"/>、<c>next</c>。</param>
    /// <returns><c>next</c> 的返回值。</returns>
    /// <remarks>
    /// <b>三条跳过条件各有各的必要性</b>：没有配置行（宿主自己改配置）、<c>noSave</c>（本次变更来自配置树，
    /// 回写就成了自己写自己）、以及"这个 fiber 是插件内部再挂的子插件"（它改的是自己的配置，
    /// 不是那一行的配置）。最后一条在本仓由精确查询自然成立：子插件的父 ctx 不是节点的 ctx。
    /// </remarks>
    private object? OnUpdateWriteBack(object?[] args)
    {
        var next = (Func<object?>)args[^1]!;

        if (args[1] is true || DispatchingFiber() is not { } fiber)
        {
            return next();
        }

        var entry = EntryRegistry.Of(fiber.Parent);
        if (entry is null)
        {
            return next();
        }

        // ⚠️ §374 / `C057`：上游 `unparse = this.runtime?.Config?.['simplify']`，
        // 有 schema 就用 simplify 把规范化后的配置剥回"用户写得出来的形状"，
        // 没有才走 else 分支原样写回。
        // 按 `ConfigDiff.EqualExceptVolatile` 的既有先例只对 `SchemaNode` 生效：
        // 自定义 `IConfigSchema` 没有 simplify 面，正好等价于上游「schema 上没这个方法」。
        // 旧注释「本仓没做 simplify（B0.5 的切片）」是 §106 时点快照，按 §337 不再保留为现状描述。
        var config = args[0];
        if (fiber.Runtime?.Config is SchemaNode schema)
        {
            config = schema.Simplify(config);
        }

        entry.SetConfigFromPlugin(config);
        return next();
    }

    /// <summary>记一行 reload 日志。</summary>
    /// <param name="args">事件参数：配置、是否不回写、<c>next</c>。</param>
    /// <returns><c>next</c> 的返回值。</returns>
    private object? OnUpdateLog(object?[] args)
    {
        var next = (Func<object?>)args[^1]!;

        if (DispatchingFiber() is { } fiber
            && EntryRegistry.Of(fiber.Parent) is { } entry)
        {
            ShowLog(entry, "reload");
        }

        return next();
    }

    /// <summary>把上游的真值判定搬过来（JS 里 <c>0</c> 与 <c>""</c> 都是假）。</summary>
    /// <param name="value">值。</param>
    /// <returns>为真则为 <see langword="true"/>。</returns>
    /// <remarks>
    /// <b>不能只写 <c>is true</c>。</b> 配置从 JSON/YAML 读进来时，<c>await: 1</c> 或 <c>await: "yes"</c>
    /// 在上游都是"要等"，只认 <see langword="true"/> 会让这类配置静默失效。
    /// 反过来 <c>0</c> 与 <c>""</c> 必须算假——这条与 <see cref="EventService.IsBailed"/> 是同一条纪律。
    /// </remarks>
    private static bool IsTruthy(object? value) => value switch
    {
        null => false,
        bool flag => flag,
        int number => number != 0,
        long number => number != 0,
        double number => number != 0,
        string text => text.Length > 0,
        _ => true,
    };

    /// <summary>取"正在更新的那个 fiber"。</summary>
    /// <returns>fiber；不在分发中时为 <see langword="null"/>。</returns>
    /// <remarks>
    /// 上游这个位置是监听器的 <c>this</c>（分发时被绑成 fiber）。本仓的回调只收参数，
    /// 所以从分发上下文取——<b>拿不到就什么都不做</b>：错写一次配置比少写一次糟得多。
    /// </remarks>
    private Fiber? DispatchingFiber() => Context.Events.Dispatching?.Fiber;
}
